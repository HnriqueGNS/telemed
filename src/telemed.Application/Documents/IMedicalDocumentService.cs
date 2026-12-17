namespace telemed.Application.Documents;

/// <summary>Receitas, atestados e pedidos de exames com assinatura ICP-Brasil em nuvem (spec documentos).</summary>
public interface IMedicalDocumentService
{
    /// <summary>Documentos da consulta para o médico dela, inclusive os que aguardam assinatura.</summary>
    Task<DocResult<IReadOnlyList<DocumentInfo>>> ListForAppointmentAsync(Guid appointmentId, CancellationToken ct = default);

    /// <summary>Cria o documento (aguardando assinatura) e devolve a URL do PSC.</summary>
    Task<DocResult<SignatureStart>> CreateAsync(Guid appointmentId, DocumentData data, CancellationToken ct = default);

    /// <summary>Nova ida ao PSC para um documento que aguarda assinatura.</summary>
    Task<DocResult<SignatureStart>> StartSignatureAsync(Guid documentId, CancellationToken ct = default);

    /// <summary>Volta do PSC: troca o código, gera e assina o PDF.</summary>
    Task<SignatureOutcome> CompleteSignatureAsync(string? code, string? state, string? error, CancellationToken ct = default);

    Task<DocError> DiscardAsync(Guid documentId, CancellationToken ct = default);
    Task<DocResult<DocumentInfo>> CancelAsync(Guid documentId, string reason, CancellationToken ct = default);

    /// <summary>Documentos assinados ou cancelados do paciente, para médicos com vínculo.</summary>
    Task<DocResult<IReadOnlyList<DocumentInfo>>> ListForPatientAsync(Guid patientId, CancellationToken ct = default);

    /// <summary>PDF assinado, para médico com vínculo ou para o próprio paciente.</summary>
    Task<DocResult<PdfFile>> GetPdfAsync(Guid documentId, CancellationToken ct = default);

    Task<IReadOnlyList<MyDocumentInfo>> ListMineAsync(CancellationToken ct = default);

    /// <summary>Verificação pública pelo código. Nulo se não existe ou ainda não foi assinado.</summary>
    Task<PublicDocumentInfo?> VerifyAsync(string code, CancellationToken ct = default);

    /// <summary>Lista para a cópia dos dados do titular (sem os que aguardam assinatura).</summary>
    Task<IReadOnlyList<MyDocumentInfo>> ExportAsync(Guid patientId, CancellationToken ct = default);
}

public enum DocError
{
    None,
    NotFound,
    Invalid,
    NotWritable,
    NotPending,
    NotSigned,
    Conflict,
    Unavailable
}

public sealed record DocResult<T>(DocError Error, T? Value = default, string? Message = null);

public sealed record PrescriptionItem(string Medication, string Dosage, string Quantity);
public sealed record PrescriptionData(IReadOnlyList<PrescriptionItem> Items, string? Notes);

/// <summary>
/// Atestado de afastamento (Days a partir de StartDate) ou de comparecimento (horário da consulta).
/// O CID-10 só entra com a autorização do paciente (CidAuthorized).
/// </summary>
public sealed record CertificateData(string Kind, int? Days, DateOnly? StartDate, string? Cid10, bool CidAuthorized, string? Notes);

public sealed record ExamRequestData(IReadOnlyList<string> Exams, string? ClinicalIndication);

public sealed record DocumentData(string Type, PrescriptionData? Prescription, CertificateData? Certificate, ExamRequestData? ExamRequest);

public static class CertificateKinds
{
    public const string Absence = "absence";
    public const string Attendance = "attendance";
}

public sealed record DocumentInfo(
    Guid Id,
    Guid AppointmentId,
    DateTime AppointmentStartsAt,
    string Type,
    string Status,
    string DoctorName,
    bool Mine,
    DateTime CreatedAt,
    DateTime? SignedAt,
    DateTime? CancelledAt,
    string? CancelReason,
    string? VerificationCode,
    string? PdfSha256,
    bool TestSignature,
    DocumentData Content);

public sealed record MyDocumentInfo(Guid Id, string Type, string Status, string DoctorName, DateTime AppointmentStartsAt, DateTime? SignedAt, DateTime? CancelledAt);

public sealed record PublicDocumentInfo(
    string Type,
    string Status,
    DateTime SignedAt,
    DateTime? CancelledAt,
    string DoctorName,
    string Crm,
    string CrmState,
    string ClinicName,
    string PdfSha256,
    bool TestSignature);

public sealed record SignatureStart(Guid DocumentId, string AuthorizeUrl);

/// <summary>Resultado da volta do PSC, para o controller redirecionar e avisar o paciente.</summary>
public sealed record SignatureOutcome(bool Success, Guid? DocumentId, Guid? PatientId, Guid? AppointmentId, Guid? PatientUserId);

public sealed record PdfFile(byte[] Bytes, string FileName);
