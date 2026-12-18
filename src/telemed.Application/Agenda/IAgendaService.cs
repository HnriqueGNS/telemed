namespace telemed.Application.Agenda;

/// <summary>Grade, bloqueios e horários livres dos médicos (spec agenda). Tudo na clínica do usuário logado.</summary>
public interface IScheduleService
{
    Task<ScheduleInfo?> GetScheduleAsync(Guid doctorId, CancellationToken ct = default);
    Task<ScheduleResult> UpdateScheduleAsync(Guid doctorId, ScheduleData data, CancellationToken ct = default);
    Task<IReadOnlyList<BlockInfo>?> ListBlocksAsync(Guid doctorId, CancellationToken ct = default);
    Task<(ScheduleResult Result, BlockInfo? Block)> AddBlockAsync(Guid doctorId, DateOnly start, DateOnly end, CancellationToken ct = default);
    Task<bool> RemoveBlockAsync(Guid doctorId, Guid blockId, CancellationToken ct = default);

    /// <summary>Horários livres (UTC) entre as datas locais from e to. null se o médico não existe ou não atende o tipo.</summary>
    Task<IReadOnlyList<DateTime>?> FreeSlotsAsync(Guid doctorId, DateOnly from, DateOnly to, string type, SlotWindow window,
        Guid? ignoreAppointmentId = null, CancellationToken ct = default);
}

/// <summary>Janela permitida: a equipe marca a partir de agora; o paciente, de 2 h a 60 dias.</summary>
public enum SlotWindow { Staff, Patient }

public sealed record ScheduleRuleData(DayOfWeek DayOfWeek, TimeOnly Start, TimeOnly End);

public sealed record ScheduleData(int SlotMinutes, bool OffersTelehealth, bool OffersInPerson, IReadOnlyList<ScheduleRuleData> Rules);

public sealed record ScheduleInfo(Guid DoctorId, int SlotMinutes, bool OffersTelehealth, bool OffersInPerson, IReadOnlyList<ScheduleRuleData> Rules);

public sealed record BlockInfo(Guid Id, DateOnly StartDate, DateOnly EndDate);

public enum ScheduleResult { Ok, NotFound, InvalidSlotMinutes, NoType, InvalidRule, OverlappingRules, InvalidBlock }

/// <summary>Consultas: equipe (marca, remarca, cancela, desfecho) e paciente (as próprias).</summary>
public interface IAppointmentService
{
    /// <param name="onlyDoctorUserId">Perfil só de médico: limita às consultas dele.</param>
    Task<IReadOnlyList<AppointmentInfo>> ListAsync(DateOnly from, DateOnly to, Guid? doctorId, Guid? onlyDoctorUserId, CancellationToken ct = default);
    Task<AppointmentInfo?> GetAsync(Guid id, Guid? onlyDoctorUserId, CancellationToken ct = default);
    Task<AppointmentOutcome> BookByStaffAsync(BookData data, CancellationToken ct = default);
    Task<AppointmentOutcome> RescheduleByStaffAsync(Guid id, DateTime startsAt, CancellationToken ct = default);
    Task<AppointmentOutcome> CancelByStaffAsync(Guid id, string reason, CancellationToken ct = default);
    Task<AppointmentOutcome> SetOutcomeAsync(Guid id, string status, Guid? onlyDoctorUserId, CancellationToken ct = default);

    /// <summary>Pendências do Painel (spec telas-do-paciente, decisão 3): no escopo do médico, quando onlyDoctorUserId vem.</summary>
    Task<AgendaSummary> SummaryAsync(Guid? onlyDoctorUserId, CancellationToken ct = default);

    Task<IReadOnlyList<DoctorOption>> ListBookableDoctorsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<AppointmentInfo>?> ListMineAsync(CancellationToken ct = default);
    Task<AppointmentOutcome> BookByPatientAsync(BookData data, CancellationToken ct = default);
    Task<AppointmentOutcome> ConfirmByPatientAsync(Guid id, CancellationToken ct = default);
    Task<AppointmentOutcome> RescheduleByPatientAsync(Guid id, DateTime startsAt, CancellationToken ct = default);
    Task<AppointmentOutcome> CancelByPatientAsync(Guid id, string reason, CancellationToken ct = default);
}

/// <param name="PatientId">Só na marcação pela equipe; o paciente marca para si.</param>
public sealed record BookData(Guid? PatientId, Guid DoctorId, DateTime StartsAt, string Type, string Reason);

public sealed record AppointmentInfo(
    Guid Id,
    Guid PatientId,
    Guid PatientUserId,
    string PatientName,
    Guid DoctorId,
    Guid DoctorUserId,
    string DoctorName,
    string DoctorSpecialty,
    DateTime StartsAt,
    DateTime EndsAt,
    string Type,
    string Reason,
    string Status,
    string? CancelReason,
    DateTime CreatedAt,
    string? PaymentStatus = null,
    int? PaymentAmountCents = null);

/// <param name="AwaitingTomorrow">Consultas de amanhã (Brasília) aguardando a confirmação do paciente.</param>
/// <param name="MissingOutcome">Consultas que já começaram e seguem sem realizada ou faltou.</param>
/// <param name="RevokedWithUpcoming">Pacientes que revogaram o consentimento e têm consultas marcadas.</param>
public sealed record AgendaSummary(int AwaitingTomorrow, int MissingOutcome, IReadOnlyList<RevokedPatient> RevokedWithUpcoming);

public sealed record RevokedPatient(Guid PatientId, string FullName, int Upcoming, DateTime RevokedAt);

/// <param name="TelehealthPriceCents">Valor da teleconsulta (spec pagamentos); sem valor, não é cobrada.</param>
public sealed record DoctorOption(Guid Id, string FullName, string Specialty, bool OffersTelehealth, bool OffersInPerson, int SlotMinutes,
    int? TelehealthPriceCents = null, int? InPersonPriceCents = null);

public enum AppointmentError
{
    None,
    NotFound,
    PatientNotFound,
    DoctorNotFound,
    InvalidType,
    InvalidReason,
    InvalidCancelReason,
    SlotUnavailable,
    PatientBusy,
    OutsideWindow,
    TooManyUpcoming,
    ConsentRequired,
    TooLate,
    NotActive,
    TooEarly,
    InvalidOutcome,
    Conflict
}

public sealed record AppointmentOutcome(AppointmentError Error, AppointmentInfo? Appointment = null)
{
    public bool Ok => Error == AppointmentError.None;
}
