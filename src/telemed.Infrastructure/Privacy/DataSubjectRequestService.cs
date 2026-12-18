using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using telemed.Application.Abstractions;
using telemed.Application.Auditing;
using telemed.Application.ClinicalRecords;
using telemed.Application.Documents;
using telemed.Application.Privacy;
using telemed.Domain.Entities;
using telemed.Infrastructure.Identity;
using telemed.Infrastructure.Persistence;

namespace telemed.Infrastructure.Privacy;

public sealed class DataSubjectRequestService(
    AppDbContext db,
    UserManager<ApplicationUser> users,
    IAuditLog audit,
    ICurrentUser currentUser,
    IClinicalRecordService records,
    IMedicalDocumentService documents) : IDataSubjectRequestService
{
    /// <summary>Nome mostrado no lugar do da conta depois da exclusão.</summary>
    public const string AnonymizedName = "Conta excluída";

    private static readonly Dictionary<string, string> PaymentLabels = new()
    {
        [PaymentStatuses.Pending] = "A pagar",
        [PaymentStatuses.Paid] = "Paga",
        [PaymentStatuses.Waived] = "Isenta",
        [PaymentStatuses.Cancelled] = "Cancelada",
        [PaymentStatuses.RefundPending] = "A devolver",
        [PaymentStatuses.Refunded] = "Devolvida"
    };

    private static readonly Dictionary<string, string> MethodLabels = new()
    {
        [PaymentMethods.Online] = "Online",
        [PaymentMethods.Cash] = "Dinheiro",
        [PaymentMethods.Card] = "Cartão",
        [PaymentMethods.Pix] = "Pix",
        [PaymentMethods.Other] = "Outra"
    };

    private static readonly Dictionary<string, string> ActionLabels = new()
    {
        [AuditActions.ConsentAccepted] = "Aceite dos termos",
        [AuditActions.ConsentRevoked] = "Revogação do consentimento",
        [AuditActions.EmailConfirmed] = "Confirmação do e-mail",
        [AuditActions.PasswordResetRequested] = "Pedido de nova senha",
        [AuditActions.PasswordReset] = "Troca de senha",
        [AuditActions.DataRequestCreated] = "Pedido sobre os seus dados",
        [AuditActions.DataExportDownloaded] = "Download da cópia dos dados",
        [AuditActions.PatientCreated] = "Cadastro da ficha",
        [AuditActions.PatientUpdated] = "Correção da ficha pela clínica",
        [AuditActions.PatientCpfCorrected] = "Correção do CPF pela clínica",
        [AuditActions.PatientCpfViewed] = "Visualização do CPF pela equipe da clínica",
        [AuditActions.InviteSent] = "Envio do convite de acesso",
        [AuditActions.InviteAccepted] = "Criação do acesso pelo convite",
        [AuditActions.RecordViewed] = "Leitura do prontuário por um médico da clínica",
        [AuditActions.RecordSummaryUpdated] = "Atualização do resumo do prontuário"
    };

    public async Task<IReadOnlyList<DataSubjectRequestInfo>> ListMineAsync(Guid userId, CancellationToken ct = default)
    {
        var rows = await db.DataSubjectRequests
            .Where(r => r.UserId == userId)
            .OrderByDescending(r => r.RequestedAt)
            .ToListAsync(ct);
        return rows.Select(Map).ToList();
    }

    public async Task<CreateRequestOutcome> CreateAsync(Guid userId, string type, CancellationToken ct = default)
    {
        type = type?.Trim() ?? "";
        if (!DataSubjectRequestTypes.IsValid(type))
        {
            return new(CreateRequestResult.InvalidType);
        }

        // Conta excluída com a sessão ainda aberta (o cookie só é revalidado a cada minuto).
        if (await FindClinicUserAsync(userId, ct) is not { IsActive: true })
        {
            return new(CreateRequestResult.InactiveAccount);
        }

        if (await HasOpenAsync(userId, type, ct))
        {
            return new(CreateRequestResult.AlreadyOpen);
        }

        var now = DateTime.UtcNow;
        var request = new DataSubjectRequest
        {
            UserId = userId,
            Type = type,
            RequestedAt = now,
            DueAt = now.AddDays(DataSubjectRequest.DeadlineDays)
        };
        db.DataSubjectRequests.Add(request);
        audit.Record(AuditActions.DataRequestCreated, nameof(DataSubjectRequest), request.Id, type, userId);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Dois pedidos iguais ao mesmo tempo: o índice único de pedidos abertos barra o segundo.
            db.ChangeTracker.Clear();
            if (await HasOpenAsync(userId, type, ct))
            {
                return new(CreateRequestResult.AlreadyOpen);
            }

            throw;
        }

        return new(CreateRequestResult.Created, Map(request));
    }

    public async Task<IReadOnlyList<DataSubjectRequestAdminInfo>> ListForClinicAsync(string? status, CancellationToken ct = default)
    {
        var query = db.DataSubjectRequests.AsQueryable();
        if (!string.IsNullOrWhiteSpace(status))
        {
            query = query.Where(r => r.Status == status);
        }

        // Abertos primeiro, pelo prazo mais próximo.
        var rows = await query
            .OrderBy(r => r.Status == DataSubjectRequestStatuses.Open ? 0 : 1)
            .ThenBy(r => r.DueAt)
            .Take(500)
            .ToListAsync(ct);

        var userIds = rows.Select(r => r.UserId).Distinct().ToList();
        var clinicId = currentUser.ClinicId;
        // Contas não têm filtro global: a clínica entra aqui de forma explícita.
        var people = await db.Users
            .Where(u => userIds.Contains(u.Id) && u.ClinicId == clinicId)
            .Select(u => new { u.Id, u.FullName, u.Email })
            .ToDictionaryAsync(u => u.Id, ct);
        var patients = await db.Patients
            .Where(p => userIds.Contains(p.UserId))
            .Select(p => new { p.UserId, p.FullName })
            .ToDictionaryAsync(p => p.UserId, ct);

        return rows.Select(r =>
        {
            people.TryGetValue(r.UserId, out var person);
            patients.TryGetValue(r.UserId, out var patient);
            return new DataSubjectRequestAdminInfo(
                r.Id, r.Type, r.Status, r.RequestedAt, r.DueAt, r.ResolvedAt, r.UserId,
                patient?.FullName ?? person?.FullName ?? AnonymizedName,
                person?.Email);
        }).ToList();
    }

    public async Task<ResolveOutcome> CompleteAsync(Guid requestId, Guid adminUserId, CancellationToken ct = default)
    {
        var request = await db.DataSubjectRequests.FirstOrDefaultAsync(r => r.Id == requestId, ct);
        if (request is null)
        {
            return new(ResolveResult.NotFound);
        }

        if (request.Status != DataSubjectRequestStatuses.Open)
        {
            return new(ResolveResult.NotOpen);
        }

        var user = await FindClinicUserAsync(request.UserId, ct);
        var notifyEmail = user is { IsActive: true } ? user.Email : null;
        var now = DateTime.UtcNow;

        if (request.Type == DataSubjectRequestTypes.Deletion)
        {
            // Com a conta anonimizada, a pessoa não consegue mais baixar a cópia: atenda a cópia antes.
            if (await HasOpenAsync(request.UserId, DataSubjectRequestTypes.Copy, ct))
            {
                return new(ResolveResult.CopyStillOpen);
            }

            // Resposta e anonimização entram juntas. A resposta vai primeiro: se outro admin já respondeu,
            // nada é anonimizado.
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            if (!await ResolveAsync(request, DataSubjectRequestStatuses.Completed, adminUserId, now, ct))
            {
                return new(ResolveResult.NotOpen);
            }

            if (user is not null && !await AnonymizeAsync(user, adminUserId, ct))
            {
                throw new InvalidOperationException("Não foi possível anonimizar a conta.");
            }

            await tx.CommitAsync(ct);
        }
        else
        {
            request.ExportAvailableUntil = now.AddDays(DataSubjectRequest.ExportAvailableDays);
            if (!await ResolveAsync(request, DataSubjectRequestStatuses.Completed, adminUserId, now, ct))
            {
                return new(ResolveResult.NotOpen);
            }
        }

        return new(ResolveResult.Done, request.Type, request.Status, notifyEmail);
    }

    public async Task<ResolveOutcome> RefuseAsync(Guid requestId, Guid adminUserId, string reason, CancellationToken ct = default)
    {
        var request = await db.DataSubjectRequests.FirstOrDefaultAsync(r => r.Id == requestId, ct);
        if (request is null)
        {
            return new(ResolveResult.NotFound);
        }

        if (request.Status != DataSubjectRequestStatuses.Open)
        {
            return new(ResolveResult.NotOpen);
        }

        request.RefusalReason = reason.Trim();
        if (!await ResolveAsync(request, DataSubjectRequestStatuses.Refused, adminUserId, DateTime.UtcNow, ct))
        {
            return new(ResolveResult.NotOpen);
        }

        var user = await FindClinicUserAsync(request.UserId, ct);
        return new(ResolveResult.Done, request.Type, request.Status, user is { IsActive: true } ? user.Email : null);
    }

    public async Task<ExportOutcome> ExportAsync(Guid userId, Guid requestId, CancellationToken ct = default)
    {
        var request = await db.DataSubjectRequests
            .FirstOrDefaultAsync(r => r.Id == requestId && r.UserId == userId && r.Type == DataSubjectRequestTypes.Copy, ct);
        if (request is null)
        {
            return new(ExportResult.NotFound);
        }

        if (request.Status != DataSubjectRequestStatuses.Completed || request.ExportAvailableUntil is null)
        {
            return new(ExportResult.NotReady);
        }

        if (request.ExportAvailableUntil < DateTime.UtcNow)
        {
            return new(ExportResult.Expired);
        }

        var user = await FindClinicUserAsync(userId, ct);
        if (user is not { IsActive: true })
        {
            return new(ExportResult.NotFound);
        }

        var clinic = await db.Clinics.Where(c => c.Id == user.ClinicId).Select(c => c.Name).FirstAsync(ct);
        var patient = await db.Patients.FirstOrDefaultAsync(p => p.UserId == userId, ct);
        var consents = await db.Consents
            .Where(c => c.UserId == userId)
            .OrderByDescending(c => c.GrantedAt)
            .Select(c => new ExportConsentimento(c.Version, c.GrantedAt, c.IpAddress, c.RevokedAt, c.RevokedIpAddress))
            .ToListAsync(ct);
        var requests = await db.DataSubjectRequests
            .Where(r => r.UserId == userId)
            .OrderByDescending(r => r.RequestedAt)
            .Select(r => new ExportPedido(
                r.Type == DataSubjectRequestTypes.Copy ? "Cópia dos dados" : "Exclusão da conta",
                r.Status == DataSubjectRequestStatuses.Open ? "Em análise"
                    : r.Status == DataSubjectRequestStatuses.Completed ? "Atendido" : "Recusado",
                r.RequestedAt,
                r.ResolvedAt))
            .ToListAsync(ct);
        // Inclui as ações da equipe sobre a ficha (cadastro, correções, visualização do CPF), sem o IP de quem fez.
        var patientId = patient?.Id;
        var logs = await db.AuditEntries
            .Where(a => a.ActorUserId == userId || a.TargetId == userId || (patientId != null && a.TargetId == patientId))
            .OrderByDescending(a => a.OccurredAt)
            .Take(1000)
            .Select(a => new { a.OccurredAt, a.Action, IpAddress = a.ActorUserId == userId ? a.IpAddress : null })
            .ToListAsync(ct);

        // Prontuário: resumo atual e evoluções finalizadas com adendos (spec prontuario, decisão 4).
        var prontuario = patient is null ? null : Prontuario(await records.ExportAsync(patient.Id, ct));

        // Documentos assinados (spec documentos); os que aguardam assinatura ficam fora.
        var documentos = patient is null ? [] : (await documents.ExportAsync(patient.Id, ct))
            .Select(d => new ExportDocumento(
                d.Type switch
                {
                    MedicalDocumentTypes.Prescription => "Receita",
                    MedicalDocumentTypes.Certificate => "Atestado",
                    _ => "Pedido de exames"
                },
                d.Status == MedicalDocumentStatuses.Cancelled ? "Cancelado" : "Assinado",
                d.DoctorName,
                d.AppointmentStartsAt,
                d.SignedAt,
                d.CancelledAt))
            .ToList();

        // Cobranças das consultas (spec pagamentos).
        var pagamentos = patient is null ? [] : (await (from p in db.Payments.AsNoTracking()
                                                       join a in db.Appointments on p.AppointmentId equals a.Id
                                                       where p.PatientId == patient.Id
                                                       orderby a.StartsAt
                                                       select new { a.StartsAt, p.AmountCents, p.Status, p.Method, p.PaidAt, p.RefundedAt })
                .ToListAsync(ct))
            .Select(p => new ExportPagamento(p.StartsAt, p.AmountCents / 100m, PaymentLabels.GetValueOrDefault(p.Status, p.Status),
                p.Method is null ? null : MethodLabels.GetValueOrDefault(p.Method, p.Method), p.PaidAt, p.RefundedAt))
            .ToList();

        var data = new PersonalDataExport(
            DateTime.UtcNow,
            clinic,
            new ExportConta(user.FullName, user.Email, user.EmailConfirmed, user.PhoneNumber, user.TwoFactorEnabled),
            patient is null ? null : new ExportCadastro(patient.FullName, patient.Cpf, patient.BirthDate, patient.Phone, patient.CreatedAt),
            consents,
            requests,
            logs.Select(l => new ExportRegistro(l.OccurredAt, ActionLabels.GetValueOrDefault(l.Action, l.Action), l.IpAddress)).ToList(),
            prontuario,
            documentos,
            pagamentos,
            "Dados guardados pelo Telemed para esta clínica na data da geração. Para corrigir nome, CPF ou data de nascimento, fale com a recepção da clínica.");

        audit.Record(AuditActions.DataExportDownloaded, nameof(DataSubjectRequest), request.Id, null, userId);
        await db.SaveChangesAsync(ct);
        return new(ExportResult.Ok, data);
    }

    private Task<bool> HasOpenAsync(Guid userId, string type, CancellationToken ct) =>
        db.DataSubjectRequests.AnyAsync(r => r.UserId == userId && r.Type == type && r.Status == DataSubjectRequestStatuses.Open, ct);

    /// <summary>Conta do paciente, só se for da clínica do contexto.</summary>
    private Task<ApplicationUser?> FindClinicUserAsync(Guid userId, CancellationToken ct)
    {
        var clinicId = currentUser.ClinicId;
        return db.Users.FirstOrDefaultAsync(u => u.Id == userId && u.ClinicId == clinicId, ct);
    }

    /// <summary>Grava a resposta. Status é token de concorrência: se outro admin respondeu antes, nada muda.</summary>
    private async Task<bool> ResolveAsync(DataSubjectRequest request, string status, Guid adminUserId, DateTime now, CancellationToken ct)
    {
        request.Status = status;
        request.ResolvedAt = now;
        request.ResolvedByUserId = adminUserId;
        audit.Record(
            status == DataSubjectRequestStatuses.Completed ? AuditActions.DataRequestCompleted : AuditActions.DataRequestRefused,
            nameof(DataSubjectRequest), request.Id, request.Type, adminUserId);

        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    /// <summary>
    /// Exclusão (decisão 7): saem e-mail, senha, 2FA, códigos de recuperação, logins externos, telefone e sessões.
    /// Ficam a ficha (nome, CPF e nascimento, que identificam o prontuário), os aceites e a auditoria.
    /// Roda na transação de quem chama, depois da resposta do pedido.
    /// </summary>
    private async Task<bool> AnonymizeAsync(ApplicationUser user, Guid adminUserId, CancellationToken ct)
    {
        db.UserTokens.RemoveRange(await db.UserTokens.Where(t => t.UserId == user.Id).ToListAsync(ct));
        db.UserLogins.RemoveRange(await db.UserLogins.Where(l => l.UserId == user.Id).ToListAsync(ct));
        db.UserClaims.RemoveRange(await db.UserClaims.Where(c => c.UserId == user.Id).ToListAsync(ct));

        var patient = await db.Patients.FirstOrDefaultAsync(p => p.UserId == user.Id, ct);
        if (patient is not null)
        {
            patient.Phone = null;
        }

        var placeholder = $"excluido.{user.Id:N}@anonimizado.invalid";
        user.UserName = placeholder;
        user.Email = placeholder;
        user.EmailConfirmed = false;
        user.FullName = AnonymizedName;
        user.PhoneNumber = null;
        user.PhoneNumberConfirmed = false;
        user.PasswordHash = null;
        user.TwoFactorEnabled = false;
        user.IsActive = false;
        user.LockoutEnabled = true;
        user.LockoutEnd = DateTimeOffset.MaxValue;
        // Novo security stamp: as sessões abertas caem na próxima validação do cookie.
        user.SecurityStamp = Guid.NewGuid().ToString();

        audit.Record(AuditActions.AccountAnonymized, "User", user.Id, null, adminUserId);

        // UpdateAsync normaliza e-mail e usuário, valida e grava tudo o que está pendente no contexto.
        var result = await users.UpdateAsync(user);
        return result.Succeeded;
    }

    private static DataSubjectRequestInfo Map(DataSubjectRequest r) =>
        new(r.Id, r.Type, r.Status, r.RequestedAt, r.DueAt, r.ResolvedAt, r.RefusalReason, r.ExportAvailableUntil);

    private static ExportProntuario Prontuario(PatientRecordExport r) => new(
        r.Summary is null ? null : new ExportResumoClinico(r.Summary.Allergies, r.Summary.Medications, r.Summary.Problems, r.Summary.History, r.Summary.DoctorName, r.Summary.UpdatedAt),
        r.Notes.Select(n => new ExportEvolucao(
            n.AppointmentStartsAt,
            n.AppointmentType == AppointmentTypes.Telehealth ? "Teleconsulta" : "Presencial",
            n.DoctorName,
            n.Subjective,
            n.Objective,
            n.Assessment,
            n.Plan,
            n.Cid10,
            n.FinalizedAt,
            n.Addenda.Select(a => new ExportAdendo(a.CreatedAt, a.DoctorName, a.Text)).ToList())).ToList());
}
