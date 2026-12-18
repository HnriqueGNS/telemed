namespace telemed.Application.Auditing;

/// <summary>
/// Trilha de auditoria. Record só inclui o registro no contexto: ele é gravado no mesmo SaveChanges
/// da operação auditada, então os dois entram ou falham juntos.
/// </summary>
public interface IAuditLog
{
    /// <param name="data">Complemento curto e não sensível (ex.: "v1.0"). Nunca dado de saúde, CPF ou texto livre.</param>
    /// <param name="actorUserId">Quem fez a ação; sem valor, usa o usuário logado.</param>
    void Record(string action, string? targetType = null, Guid? targetId = null, string? data = null, Guid? actorUserId = null);

    /// <summary>Registros mais recentes da clínica atual.</summary>
    Task<IReadOnlyList<AuditEntryInfo>> ListAsync(int limit, CancellationToken ct = default);
}

public sealed record AuditEntryInfo(
    Guid Id,
    DateTime OccurredAt,
    string Action,
    Guid? ActorUserId,
    string? TargetType,
    Guid? TargetId,
    string? Data,
    string? IpAddress);

/// <summary>Ações auditadas. Os valores são gravados no banco: não renomeie.</summary>
public static class AuditActions
{
    public const string ConsentAccepted = "consent.accepted";
    public const string ConsentRevoked = "consent.revoked";
    public const string TermsPublished = "terms.published";
    public const string EmailConfirmed = "auth.email_confirmed";
    public const string PasswordResetRequested = "auth.password_reset_requested";
    public const string PasswordReset = "auth.password_reset";
    public const string DataRequestCreated = "privacy.request_created";
    public const string DataRequestCompleted = "privacy.request_completed";
    public const string DataRequestRefused = "privacy.request_refused";
    public const string DataExportDownloaded = "privacy.export_downloaded";
    public const string AccountAnonymized = "privacy.account_anonymized";
    public const string PatientCreated = "patient.created";
    /// <summary>Data: os campos corrigidos ("nome", "nascimento", "telefone", "email"), nunca os valores.</summary>
    public const string PatientUpdated = "patient.updated";
    /// <summary>Correção do CPF, sem o número no registro.</summary>
    public const string PatientCpfCorrected = "patient.cpf_corrected";
    public const string PatientCpfViewed = "patient.cpf_viewed";
    public const string InviteSent = "auth.invite_sent";
    public const string InviteAccepted = "auth.invite_accepted";
    public const string DoctorCreated = "doctor.created";
    /// <summary>Data: os campos corrigidos ("nome", "crm", "especialidade", "email"), nunca os valores.</summary>
    public const string DoctorUpdated = "doctor.updated";
    public const string DoctorDeactivated = "doctor.deactivated";
    public const string DoctorReactivated = "doctor.reactivated";
    /// <summary>Data: os campos alterados ("nome", "cnpj", "endereco"), nunca os valores.</summary>
    /// <summary>Clínica criada pelo comando do operador (sem usuário logado).</summary>
    public const string ClinicCreated = "clinic.created";
    public const string ClinicUpdated = "clinic.updated";
    public const string ScheduleUpdated = "schedule.updated";
    public const string ScheduleBlockAdded = "schedule.block_added";
    public const string ScheduleBlockRemoved = "schedule.block_removed";
    public const string AppointmentCreated = "appointment.created";
    public const string AppointmentRescheduled = "appointment.rescheduled";
    public const string AppointmentConfirmed = "appointment.confirmed";
    public const string AppointmentCancelled = "appointment.cancelled";
    /// <summary>Realizada ou faltou; o complemento diz qual.</summary>
    public const string AppointmentOutcome = "appointment.outcome";
    public const string AppointmentReminderSent = "appointment.reminder_sent";
    public const string TeleconsultStarted = "teleconsult.started";
    public const string TeleconsultJoined = "teleconsult.joined";
    public const string TeleconsultEnded = "teleconsult.ended";
    /// <summary>Prontuário (spec prontuario): nunca com conteúdo clínico nos dados.</summary>
    public const string RecordViewed = "record.viewed";
    public const string RecordSummaryUpdated = "record.summary_updated";
    public const string RecordNoteSaved = "record.note_saved";
    public const string RecordNoteFinalized = "record.note_finalized";
    public const string RecordAddendumAdded = "record.addendum_added";
    public const string DocumentCreated = "document.created";
    public const string DocumentSigned = "document.signed";
    public const string DocumentSignatureFailed = "document.signature_failed";
    public const string DocumentDiscarded = "document.discarded";
    public const string DocumentCancelled = "document.cancelled";
    public const string DocumentDownloaded = "document.downloaded";
    /// <summary>Pagamentos (spec pagamentos). Data: "online" ou a forma do balcão; nunca valores de motivo.</summary>
    public const string PaymentPaid = "payment.paid";
    public const string PaymentDiscounted = "payment.discounted";
    public const string PaymentWaived = "payment.waived";
    public const string PaymentRefundRequested = "payment.refund_requested";
    public const string PaymentRefundFailed = "payment.refund_failed";
    /// <summary>Data: "online" ou "manual".</summary>
    public const string PaymentRefunded = "payment.refunded";
    /// <summary>Data: os campos alterados ("regra", "credenciais"), nunca os valores.</summary>
    public const string ClinicPaymentSettings = "clinic.payment_settings";
    public const string DoctorPrices = "doctor.prices";
}
