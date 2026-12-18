using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using telemed.Application.Abstractions;
using telemed.Application.Auditing;
using telemed.Application.Documents;
using telemed.Domain.Entities;
using telemed.Infrastructure.ClinicalRecords;
using telemed.Infrastructure.Email;
using telemed.Infrastructure.Persistence;

namespace telemed.Infrastructure.Documents;

public sealed partial class MedicalDocumentService(
    AppDbContext db,
    IAuditLog audit,
    ICurrentUser currentUser,
    TimeProvider clock,
    IDocumentSigner signer,
    IOptions<EmailOptions> emailOptions,
    ILogger<MedicalDocumentService> logger) : IMedicalDocumentService
{
    public const int MaxPrescriptionItems = 20;
    public const int MaxExams = 30;
    public const int MaxCertificateDays = 365;

    /// <summary>Até quantos dias antes da consulta o afastamento pode começar.</summary>
    public const int MaxCertificateBackdateDays = 30;

    /// <summary>Alfabeto do código de verificação: sem 0/O e 1/I, que se confundem ao digitar.</summary>
    private const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [GeneratedRegex(@"^[A-Z][0-9]{2}(\.[0-9A-Z]{1,2})?$")]
    private static partial Regex CidFormat();

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private Task<Doctor?> CurrentDoctorAsync(CancellationToken ct) =>
        currentUser.UserId is { } uid ? db.Doctors.FirstOrDefaultAsync(d => d.UserId == uid, ct) : Task.FromResult<Doctor?>(null);

    private Task<bool> HasLinkAsync(Guid doctorId, Guid patientId, CancellationToken ct) =>
        db.Appointments.AnyAsync(a => a.DoctorId == doctorId && a.PatientId == patientId && ClinicalRecordService.LinkStatuses.Contains(a.Status), ct);

    public async Task<DocResult<IReadOnlyList<DocumentInfo>>> ListForAppointmentAsync(Guid appointmentId, CancellationToken ct = default)
    {
        var doctor = await CurrentDoctorAsync(ct);
        var appointment = doctor is null ? null : await db.Appointments.AsNoTracking().FirstOrDefaultAsync(a => a.Id == appointmentId && a.DoctorId == doctor.Id, ct);
        if (appointment is null) return new(DocError.NotFound);
        var documents = await db.MedicalDocuments.AsNoTracking()
            .Where(d => d.AppointmentId == appointmentId)
            .OrderByDescending(d => d.CreatedAt)
            .ToListAsync(ct);
        return new(DocError.None, documents.Select(d => Info(d, appointment, doctor!.FullName, doctor.Id)).ToList());
    }

    public async Task<DocResult<SignatureStart>> CreateAsync(Guid appointmentId, DocumentData data, CancellationToken ct = default)
    {
        if (!signer.IsAvailable) return new(DocError.Unavailable);
        var doctor = await CurrentDoctorAsync(ct);
        var appointment = doctor is null ? null : await db.Appointments.FirstOrDefaultAsync(a => a.Id == appointmentId && a.DoctorId == doctor.Id, ct);
        if (appointment is null) return new(DocError.NotFound);
        if (!ClinicalRecordService.LinkStatuses.Contains(appointment.Status) || Now < appointment.StartsAt - ClinicalRecordService.WritableBefore)
        {
            return new(DocError.NotWritable);
        }

        var (clean, message) = Validate(data, appointment);
        if (clean is null) return new(DocError.Invalid, Message: message);

        var document = new MedicalDocument
        {
            PatientId = appointment.PatientId,
            DoctorId = doctor!.Id,
            AppointmentId = appointment.Id,
            Type = clean.Type,
            Content = JsonSerializer.Serialize(clean, Json),
            VerificationCode = NewCode(),
            CreatedAt = Now
        };
        db.MedicalDocuments.Add(document);
        audit.Record(AuditActions.DocumentCreated, nameof(MedicalDocument), document.Id, document.Type);
        var url = NewSession(document);
        await db.SaveChangesAsync(ct);
        return new(DocError.None, new SignatureStart(document.Id, url));
    }

    public async Task<DocResult<SignatureStart>> StartSignatureAsync(Guid documentId, CancellationToken ct = default)
    {
        var (document, error) = await OwnAsync(documentId, ct);
        if (document is null) return new(error);
        if (document.Status != MedicalDocumentStatuses.Pending) return new(DocError.NotPending);
        if (!signer.IsAvailable) return new(DocError.Unavailable);
        var url = NewSession(document);
        await db.SaveChangesAsync(ct);
        return new(DocError.None, new SignatureStart(document.Id, url));
    }

    public async Task<SignatureOutcome> CompleteSignatureAsync(string? code, string? state, string? error, CancellationToken ct = default)
    {
        var failed = new SignatureOutcome(false, null, null, null, null);
        if (string.IsNullOrEmpty(state) || currentUser.UserId is not { } userId) return failed;

        var stateHash = Hash(state);
        var session = await db.SignatureSessions.FirstOrDefaultAsync(s => s.StateHash == stateHash && s.UserId == userId, ct);
        if (session is null || session.UsedAt is not null || session.ExpiresAt < Now) return failed;
        session.UsedAt = Now;

        var doctor = await CurrentDoctorAsync(ct);
        var document = doctor is null ? null : await db.MedicalDocuments.FirstOrDefaultAsync(d => d.Id == session.DocumentId && d.DoctorId == doctor.Id, ct);
        if (document is null || document.Status != MedicalDocumentStatuses.Pending)
        {
            await db.SaveChangesAsync(ct);
            return failed;
        }

        var outcome = failed with { DocumentId = document.Id, PatientId = document.PatientId, AppointmentId = document.AppointmentId };
        if (!string.IsNullOrEmpty(error) || string.IsNullOrEmpty(code))
        {
            // O médico desistiu ou o PSC recusou: o documento continua aguardando assinatura.
            audit.Record(AuditActions.DocumentSignatureFailed, nameof(MedicalDocument), document.Id, document.Type);
            await db.SaveChangesAsync(ct);
            return outcome;
        }

        // Grava o uso da sessão antes de ir ao PSC: a mesma volta não é processada duas vezes.
        await db.SaveChangesAsync(ct);

        try
        {
            var signerSession = await signer.OpenAsync(code, session.CodeVerifier, ct);
            var signerName = SubjectName(signerSession.Certificate);
            var model = await ModelAsync(document, doctor!, ct);
            var pdf = await DocumentPdf.CreateSignedAsync(model, signerSession, signerName, ct);

            document.Status = MedicalDocumentStatuses.Signed;
            document.SignedAt = model.IssuedAtUtc;
            document.SignedPdf = Convert.ToBase64String(pdf);
            document.PdfSha256 = Convert.ToHexStringLower(SHA256.HashData(pdf));
            document.SignerName = signerName;
            document.TestSignature = signer.IsTest;
            audit.Record(AuditActions.DocumentSigned, nameof(MedicalDocument), document.Id, document.Type);
            await db.SaveChangesAsync(ct);

            var patientUserId = await db.Patients.Where(p => p.Id == document.PatientId).Select(p => (Guid?)p.UserId).FirstOrDefaultAsync(ct);
            return outcome with { Success = true, PatientUserId = patientUserId };
        }
        catch (SignerException e)
        {
            // Sem dado do documento no log: só o motivo técnico devolvido pelo PSC.
            logger.LogWarning("Assinatura do documento {DocumentId} falhou: {Reason}", document.Id, e.Message);
            db.ChangeTracker.Clear();
            audit.Record(AuditActions.DocumentSignatureFailed, nameof(MedicalDocument), document.Id, document.Type);
            await db.SaveChangesAsync(ct);
            return outcome;
        }
        catch (DbUpdateConcurrencyException)
        {
            return outcome;
        }
    }

    public async Task<DocError> DiscardAsync(Guid documentId, CancellationToken ct = default)
    {
        var (document, error) = await OwnAsync(documentId, ct);
        if (document is null) return error;
        if (document.Status != MedicalDocumentStatuses.Pending) return DocError.NotPending;
        db.MedicalDocuments.Remove(document);
        audit.Record(AuditActions.DocumentDiscarded, nameof(MedicalDocument), document.Id, document.Type);
        return await SaveAsync(ct);
    }

    public async Task<DocResult<DocumentInfo>> CancelAsync(Guid documentId, string reason, CancellationToken ct = default)
    {
        var (document, error) = await OwnAsync(documentId, ct);
        if (document is null) return new(error);
        if (document.Status != MedicalDocumentStatuses.Signed) return new(DocError.NotSigned);
        reason = reason.Trim();
        if (reason.Length == 0) return new(DocError.Invalid, Message: "Informe o motivo do cancelamento.");

        document.Status = MedicalDocumentStatuses.Cancelled;
        document.CancelReason = reason;
        document.CancelledAt = Now;
        audit.Record(AuditActions.DocumentCancelled, nameof(MedicalDocument), document.Id, document.Type);
        var saved = await SaveAsync(ct);
        if (saved != DocError.None) return new(saved);
        var appointment = await db.Appointments.AsNoTracking().FirstAsync(a => a.Id == document.AppointmentId, ct);
        var doctor = (await CurrentDoctorAsync(ct))!;
        return new(DocError.None, Info(document, appointment, doctor.FullName, doctor.Id));
    }

    public async Task<DocResult<IReadOnlyList<DocumentInfo>>> ListForPatientAsync(Guid patientId, CancellationToken ct = default)
    {
        var doctor = await CurrentDoctorAsync(ct);
        if (doctor is null || !await HasLinkAsync(doctor.Id, patientId, ct)) return new(DocError.NotFound);

        var rows = await (
                from d in db.MedicalDocuments.AsNoTracking()
                join a in db.Appointments on d.AppointmentId equals a.Id
                join doc in db.Doctors on d.DoctorId equals doc.Id
                where d.PatientId == patientId && d.Status != MedicalDocumentStatuses.Pending
                orderby d.SignedAt descending
                select new { Document = d, Appointment = a, DoctorName = doc.FullName })
            .ToListAsync(ct);
        return new(DocError.None, rows.Select(r => Info(r.Document, r.Appointment, r.DoctorName, doctor.Id)).ToList());
    }

    public async Task<DocResult<PdfFile>> GetPdfAsync(Guid documentId, CancellationToken ct = default)
    {
        if (currentUser.UserId is not { } userId) return new(DocError.NotFound);
        var document = await db.MedicalDocuments.AsNoTracking().FirstOrDefaultAsync(d => d.Id == documentId && d.SignedPdf != null, ct);
        if (document is null) return new(DocError.NotFound);

        var isPatient = await db.Patients.AnyAsync(p => p.Id == document.PatientId && p.UserId == userId, ct);
        if (!isPatient)
        {
            var doctor = await CurrentDoctorAsync(ct);
            if (doctor is null || !await HasLinkAsync(doctor.Id, document.PatientId, ct)) return new(DocError.NotFound);
        }

        audit.Record(AuditActions.DocumentDownloaded, nameof(MedicalDocument), document.Id, document.Type);
        await db.SaveChangesAsync(ct);
        var name = document.Type switch
        {
            MedicalDocumentTypes.Prescription => "receita",
            MedicalDocumentTypes.Certificate => "atestado",
            _ => "pedido-de-exames"
        };
        return new(DocError.None, new PdfFile(Convert.FromBase64String(document.SignedPdf!), $"{name}-{ClinicTime.ToLocal(document.SignedAt!.Value):yyyy-MM-dd}.pdf"));
    }

    public async Task<IReadOnlyList<MyDocumentInfo>> ListMineAsync(CancellationToken ct = default)
    {
        if (currentUser.UserId is not { } userId) return [];
        var patientId = await db.Patients.Where(p => p.UserId == userId).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct);
        return patientId is { } id ? await ExportAsync(id, ct) : [];
    }

    public async Task<IReadOnlyList<MyDocumentInfo>> ExportAsync(Guid patientId, CancellationToken ct = default) =>
        await (
                from d in db.MedicalDocuments.AsNoTracking()
                join a in db.Appointments on d.AppointmentId equals a.Id
                join doc in db.Doctors on d.DoctorId equals doc.Id
                where d.PatientId == patientId && d.Status != MedicalDocumentStatuses.Pending
                orderby d.SignedAt descending
                select new MyDocumentInfo(d.Id, d.Type, d.Status, doc.FullName, a.StartsAt, d.SignedAt, d.CancelledAt))
            .ToListAsync(ct);

    /// <summary>
    /// Verificação pública: ignora o filtro de clínica só para achar o código e devolve só o necessário para
    /// conferir o documento (sem paciente nem conteúdo).
    /// </summary>
    public async Task<PublicDocumentInfo?> VerifyAsync(string code, CancellationToken ct = default)
    {
        var normalized = NormalizeCode(code);
        if (normalized is null) return null;
        return await (
                from d in db.MedicalDocuments.IgnoreQueryFilters().AsNoTracking()
                join doc in db.Doctors.IgnoreQueryFilters() on d.DoctorId equals doc.Id
                join c in db.Clinics on d.ClinicId equals c.Id
                where d.VerificationCode == normalized && d.Status != MedicalDocumentStatuses.Pending && d.ClinicId == doc.ClinicId
                select new PublicDocumentInfo(d.Type, d.Status, d.SignedAt!.Value, d.CancelledAt, doc.FullName, doc.Crm, doc.CrmState, c.Name, d.PdfSha256!, d.TestSignature))
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>Aceita o código com ou sem hífens e espaços, em minúsculas ou maiúsculas.</summary>
    public static string? NormalizeCode(string? code)
    {
        if (code is null) return null;
        var clean = new string(code.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
        return clean.Length == 16 && clean.All(c => CodeAlphabet.Contains(c)) ? clean : null;
    }

    private async Task<(MedicalDocument? Document, DocError Error)> OwnAsync(Guid documentId, CancellationToken ct)
    {
        var doctor = await CurrentDoctorAsync(ct);
        var document = doctor is null ? null : await db.MedicalDocuments.FirstOrDefaultAsync(d => d.Id == documentId && d.DoctorId == doctor.Id, ct);
        return document is null ? (null, DocError.NotFound) : (document, DocError.None);
    }

    private string NewSession(MedicalDocument document)
    {
        var state = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var verifier = Pkce.NewVerifier();
        db.SignatureSessions.Add(new SignatureSession
        {
            DocumentId = document.Id,
            UserId = currentUser.UserId!.Value,
            StateHash = Hash(state),
            CodeVerifier = verifier,
            CreatedAt = Now,
            ExpiresAt = Now + SignatureSession.Lifetime
        });
        return signer.AuthorizeUrl(state, Pkce.Challenge(verifier));
    }

    private async Task<DocumentPdfModel> ModelAsync(MedicalDocument document, Doctor doctor, CancellationToken ct)
    {
        var appointment = await db.Appointments.AsNoTracking().FirstAsync(a => a.Id == document.AppointmentId, ct);
        var patient = await db.Patients.AsNoTracking().FirstAsync(p => p.Id == document.PatientId, ct);
        var clinic = await db.Clinics.AsNoTracking().FirstAsync(c => c.Id == document.ClinicId, ct);
        var baseUrl = emailOptions.Value.LinkBaseUrl?.TrimEnd('/') ?? "";
        return new DocumentPdfModel(
            document.Type,
            Content(document),
            clinic.Name,
            clinic.Cnpj,
            clinic.Address,
            patient.FullName,
            doctor.FullName,
            doctor.Crm,
            doctor.CrmState,
            doctor.Specialty,
            Now,
            appointment.StartsAt,
            appointment.EndsAt,
            document.VerificationCode,
            $"{baseUrl}/validar/{DocumentPdf.FormatCode(document.VerificationCode)}",
            signer.IsTest);
    }

    private static DocumentInfo Info(MedicalDocument d, Appointment a, string doctorName, Guid currentDoctorId) => new(
        d.Id,
        d.AppointmentId,
        a.StartsAt,
        d.Type,
        d.Status,
        doctorName,
        d.DoctorId == currentDoctorId,
        d.CreatedAt,
        d.SignedAt,
        d.CancelledAt,
        d.CancelReason,
        d.Status == MedicalDocumentStatuses.Pending ? null : DocumentPdf.FormatCode(d.VerificationCode),
        d.PdfSha256,
        d.TestSignature,
        Content(d));

    private static DocumentData Content(MedicalDocument d) => JsonSerializer.Deserialize<DocumentData>(d.Content, Json)!;

    /// <summary>Confere e limpa o conteúdo: só o bloco do tipo escolhido é guardado.</summary>
    private (DocumentData? Data, string? Message) Validate(DocumentData data, Appointment appointment)
    {
        switch (data.Type)
        {
            case MedicalDocumentTypes.Prescription:
            {
                var items = (data.Prescription?.Items ?? [])
                    .Select(i => new PrescriptionItem(Clean(i.Medication) ?? "", Clean(i.Dosage) ?? "", Clean(i.Quantity) ?? ""))
                    .Where(i => i.Medication.Length + i.Dosage.Length + i.Quantity.Length > 0)
                    .ToList();
                if (items.Count == 0) return (null, "Inclua ao menos um medicamento.");
                if (items.Count > MaxPrescriptionItems) return (null, $"A receita aceita até {MaxPrescriptionItems} itens.");
                if (items.Any(i => i.Medication.Length == 0 || i.Dosage.Length == 0 || i.Quantity.Length == 0))
                {
                    return (null, "Preencha medicamento, posologia e quantidade em todos os itens.");
                }

                if (items.Any(i => i.Medication.Length > 200 || i.Dosage.Length > 500 || i.Quantity.Length > 100))
                {
                    return (null, "Algum item passou do tamanho máximo.");
                }

                return (data with { Prescription = new PrescriptionData(items, Clean(data.Prescription!.Notes)), Certificate = null, ExamRequest = null }, null);
            }
            case MedicalDocumentTypes.Certificate:
            {
                var c = data.Certificate;
                if (c is null) return (null, "Preencha o atestado.");
                var cid = Clean(c.Cid10)?.ToUpperInvariant();
                if (cid is not null && !CidFormat().IsMatch(cid)) return (null, "CID-10 inválido. Use o formato A00 ou A00.0.");
                if (cid is not null && !c.CidAuthorized) return (null, "O CID-10 só entra no atestado com a autorização do paciente.");
                var day = ClinicTime.Today(appointment.StartsAt);
                if (c.Kind == CertificateKinds.Absence)
                {
                    if (c.Days is not (>= 1 and <= MaxCertificateDays)) return (null, $"Informe de 1 a {MaxCertificateDays} dias de afastamento.");
                    if (c.StartDate is not { } start || start < day.AddDays(-MaxCertificateBackdateDays) || start > day.AddDays(MaxCertificateBackdateDays))
                    {
                        return (null, $"O afastamento começa até {MaxCertificateBackdateDays} dias antes ou depois da consulta.");
                    }

                    return (data with { Certificate = new CertificateData(c.Kind, c.Days, start, cid, cid is not null, Clean(c.Notes)), Prescription = null, ExamRequest = null }, null);
                }

                if (c.Kind == CertificateKinds.Attendance)
                {
                    return (data with { Certificate = new CertificateData(c.Kind, null, null, cid, cid is not null, Clean(c.Notes)), Prescription = null, ExamRequest = null }, null);
                }

                return (null, "Escolha o tipo de atestado.");
            }
            case MedicalDocumentTypes.ExamRequest:
            {
                var exams = (data.ExamRequest?.Exams ?? []).Select(Clean).OfType<string>().ToList();
                if (exams.Count == 0) return (null, "Inclua ao menos um exame.");
                if (exams.Count > MaxExams) return (null, $"O pedido aceita até {MaxExams} exames.");
                if (exams.Any(e => e.Length > 200)) return (null, "Algum exame passou do tamanho máximo.");
                return (data with { ExamRequest = new ExamRequestData(exams, Clean(data.ExamRequest!.ClinicalIndication)), Prescription = null, Certificate = null }, null);
            }
            default:
                return (null, "Tipo de documento inválido.");
        }
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string NewCode()
    {
        var bytes = RandomNumberGenerator.GetBytes(10);
        var bits = 0;
        var buffer = 0;
        var code = new StringBuilder(16);
        foreach (var b in bytes)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                code.Append(CodeAlphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }

        return code.ToString();
    }

    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static string SubjectName(byte[] certificate)
    {
        using var cert = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificate(certificate);
        return cert.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.SimpleName, false);
    }

    private async Task<DocError> SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return DocError.None;
        }
        catch (DbUpdateException)
        {
            return DocError.Conflict;
        }
    }
}
