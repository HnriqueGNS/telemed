using Microsoft.EntityFrameworkCore;
using telemed.Application.Abstractions;
using telemed.Application.Agenda;
using telemed.Application.Auditing;
using telemed.Application.Consents;
using telemed.Application.Payments;
using telemed.Domain.Entities;
using telemed.Infrastructure.Persistence;

namespace telemed.Infrastructure.Agenda;

public sealed class AppointmentService(
    AppDbContext db,
    IScheduleService schedule,
    IConsentService consents,
    IPaymentService payments,
    IAuditLog audit,
    ICurrentUser currentUser,
    TimeProvider clock) : IAppointmentService
{
    public const int PatientMaxUpcoming = 3;
    public static readonly TimeSpan PatientChangeNotice = TimeSpan.FromHours(24);

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    // ----- Equipe -----

    public async Task<IReadOnlyList<AppointmentInfo>> ListAsync(DateOnly from, DateOnly to, Guid? doctorId, Guid? onlyDoctorUserId, CancellationToken ct = default)
    {
        var start = ClinicTime.ToUtc(from, TimeOnly.MinValue);
        var end = ClinicTime.ToUtc(to.AddDays(1), TimeOnly.MinValue);
        var query = Scoped(onlyDoctorUserId).Where(a => a.StartsAt >= start && a.StartsAt < end);
        if (doctorId is { } d) query = query.Where(a => a.DoctorId == d);
        return await ProjectAsync(query.OrderBy(a => a.StartsAt), ct);
    }

    public async Task<AppointmentInfo?> GetAsync(Guid id, Guid? onlyDoctorUserId, CancellationToken ct = default) =>
        (await ProjectAsync(Scoped(onlyDoctorUserId).Where(a => a.Id == id), ct)).FirstOrDefault();

    public async Task<AppointmentOutcome> BookByStaffAsync(BookData data, CancellationToken ct = default)
    {
        var patient = data.PatientId is { } pid ? await db.Patients.AsNoTracking().FirstOrDefaultAsync(p => p.Id == pid, ct) : null;
        if (patient is null || !await AccountUsableAsync(patient.UserId, ct)) return new(AppointmentError.PatientNotFound);
        return await BookAsync(patient, data, SlotWindow.Staff, AppointmentStatuses.AwaitingConfirmation, ct);
    }

    public async Task<AppointmentOutcome> RescheduleByStaffAsync(Guid id, DateTime startsAt, CancellationToken ct = default)
    {
        var appt = await db.Appointments.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (appt is null) return new(AppointmentError.NotFound);
        if (!appt.IsActive) return new(AppointmentError.NotActive);
        return await MoveAsync(appt, startsAt, SlotWindow.Staff, AppointmentStatuses.AwaitingConfirmation, "equipe", ct);
    }

    public async Task<AppointmentOutcome> CancelByStaffAsync(Guid id, string reason, CancellationToken ct = default)
    {
        var appt = await db.Appointments.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (appt is null) return new(AppointmentError.NotFound);
        return await CancelAsync(appt, reason, "equipe", ct);
    }

    public async Task<AppointmentOutcome> SetOutcomeAsync(Guid id, string status, Guid? onlyDoctorUserId, CancellationToken ct = default)
    {
        var appt = await Scoped(onlyDoctorUserId, tracking: true).FirstOrDefaultAsync(a => a.Id == id, ct);
        if (appt is null) return new(AppointmentError.NotFound);
        if (status is not (AppointmentStatuses.Completed or AppointmentStatuses.NoShow)) return new(AppointmentError.InvalidOutcome);
        if (!appt.IsActive) return new(AppointmentError.NotActive);
        if (Now < appt.StartsAt) return new(AppointmentError.TooEarly);

        appt.Status = status;
        appt.UpdatedAt = Now;
        audit.Record(AuditActions.AppointmentOutcome, nameof(Appointment), appt.Id, status);
        return await SaveAsync(appt, ct);
    }

    public async Task<AgendaSummary> SummaryAsync(Guid? onlyDoctorUserId, CancellationToken ct = default)
    {
        var now = Now;
        var tomorrow = ClinicTime.Today(now).AddDays(1);
        var tomorrowStart = ClinicTime.ToUtc(tomorrow, TimeOnly.MinValue);
        var tomorrowEnd = ClinicTime.ToUtc(tomorrow.AddDays(1), TimeOnly.MinValue);
        var active = Scoped(onlyDoctorUserId)
            .Where(a => a.Status == AppointmentStatuses.AwaitingConfirmation || a.Status == AppointmentStatuses.Confirmed);

        var awaiting = await active.CountAsync(a => a.Status == AppointmentStatuses.AwaitingConfirmation
                                                    && a.StartsAt >= tomorrowStart && a.StartsAt < tomorrowEnd, ct);
        var missing = await active.CountAsync(a => a.StartsAt <= now, ct);

        // Pacientes com consulta futura marcada cujo último aceite dos termos foi revogado.
        var upcoming = await (from a in active.Where(a => a.StartsAt > now)
                              join p in db.Patients on a.PatientId equals p.Id
                              group a by new { p.Id, p.UserId, p.FullName } into g
                              select new { g.Key.Id, g.Key.UserId, g.Key.FullName, Count = g.Count() })
            .ToListAsync(ct);
        var userIds = upcoming.Select(u => u.UserId).ToList();
        var lastConsents = (await db.Consents
                .Where(c => userIds.Contains(c.UserId) && c.Type == ConsentTypes.Terms)
                .Select(c => new { c.UserId, c.GrantedAt, c.RevokedAt })
                .ToListAsync(ct))
            .GroupBy(c => c.UserId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(c => c.GrantedAt).First());
        var revoked = upcoming
            .Where(u => lastConsents.TryGetValue(u.UserId, out var c) && c.RevokedAt is not null)
            .Select(u => new RevokedPatient(u.Id, u.FullName, u.Count, lastConsents[u.UserId].RevokedAt!.Value))
            .OrderBy(r => r.FullName)
            .ToList();

        return new AgendaSummary(awaiting, missing, revoked);
    }

    // ----- Paciente -----

    public async Task<IReadOnlyList<DoctorOption>> ListBookableDoctorsAsync(CancellationToken ct = default) =>
        await db.Doctors.AsNoTracking()
            .Where(d => db.Users.Any(u => u.Id == d.UserId && u.IsActive)
                        && db.DoctorScheduleRules.Any(r => r.DoctorId == d.Id))
            .OrderBy(d => d.FullName)
            .Select(d => new DoctorOption(d.Id, d.FullName, d.Specialty, d.OffersTelehealth, d.OffersInPerson, d.SlotMinutes,
                d.TelehealthPriceCents, d.InPersonPriceCents))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<AppointmentInfo>?> ListMineAsync(CancellationToken ct = default)
    {
        var patient = await MyPatientAsync(ct);
        if (patient is null) return null;
        return await ProjectAsync(db.Appointments.AsNoTracking().Where(a => a.PatientId == patient.Id).OrderBy(a => a.StartsAt), ct);
    }

    public async Task<AppointmentOutcome> BookByPatientAsync(BookData data, CancellationToken ct = default)
    {
        var patient = await MyPatientAsync(ct);
        if (patient is null) return new(AppointmentError.PatientNotFound);
        if (!await consents.HasActiveConsentAsync(patient.UserId, ct)) return new(AppointmentError.ConsentRequired);

        var now = Now;
        var upcoming = await db.Appointments.CountAsync(a => a.PatientId == patient.Id && a.StartsAt > now
            && (a.Status == AppointmentStatuses.AwaitingConfirmation || a.Status == AppointmentStatuses.Confirmed), ct);
        if (upcoming >= PatientMaxUpcoming) return new(AppointmentError.TooManyUpcoming);

        return await BookAsync(patient, data, SlotWindow.Patient, AppointmentStatuses.Confirmed, ct);
    }

    public async Task<AppointmentOutcome> ConfirmByPatientAsync(Guid id, CancellationToken ct = default)
    {
        var appt = await MyAppointmentAsync(id, ct);
        if (appt is null) return new(AppointmentError.NotFound);
        if (appt.Status != AppointmentStatuses.AwaitingConfirmation || appt.StartsAt <= Now) return new(AppointmentError.NotActive);

        appt.Status = AppointmentStatuses.Confirmed;
        appt.UpdatedAt = Now;
        audit.Record(AuditActions.AppointmentConfirmed, nameof(Appointment), appt.Id);
        return await SaveAsync(appt, ct);
    }

    public async Task<AppointmentOutcome> RescheduleByPatientAsync(Guid id, DateTime startsAt, CancellationToken ct = default)
    {
        var appt = await MyAppointmentAsync(id, ct);
        if (appt is null) return new(AppointmentError.NotFound);
        if (!appt.IsActive) return new(AppointmentError.NotActive);
        if (appt.StartsAt - Now < PatientChangeNotice) return new(AppointmentError.TooLate);

        var patient = await db.Patients.AsNoTracking().FirstAsync(p => p.Id == appt.PatientId, ct);
        if (!await consents.HasActiveConsentAsync(patient.UserId, ct)) return new(AppointmentError.ConsentRequired);
        return await MoveAsync(appt, startsAt, SlotWindow.Patient, AppointmentStatuses.Confirmed, "paciente", ct);
    }

    public async Task<AppointmentOutcome> CancelByPatientAsync(Guid id, string reason, CancellationToken ct = default)
    {
        var appt = await MyAppointmentAsync(id, ct);
        if (appt is null) return new(AppointmentError.NotFound);
        if (appt.IsActive && appt.StartsAt - Now < PatientChangeNotice) return new(AppointmentError.TooLate);
        return await CancelAsync(appt, reason, "paciente", ct);
    }

    // ----- Regras comuns -----

    private async Task<AppointmentOutcome> BookAsync(Patient patient, BookData data, SlotWindow window, string status, CancellationToken ct)
    {
        if (!AppointmentTypes.All.Contains(data.Type)) return new(AppointmentError.InvalidType);
        if (!AppointmentReasons.All.Contains(data.Reason)) return new(AppointmentError.InvalidReason);

        var doctor = await db.Doctors.AsNoTracking().FirstOrDefaultAsync(d => d.Id == data.DoctorId, ct);
        if (doctor is null) return new(AppointmentError.DoctorNotFound);

        var startsAt = Utc(data.StartsAt);
        var check = await CheckSlotAsync(doctor, patient.Id, startsAt, data.Type, window, null, ct);
        if (check != AppointmentError.None) return new(check);

        var appt = new Appointment
        {
            PatientId = patient.Id,
            DoctorId = doctor.Id,
            StartsAt = startsAt,
            EndsAt = startsAt.AddMinutes(doctor.SlotMinutes),
            Type = data.Type,
            Reason = data.Reason,
            Status = status,
            CreatedByUserId = currentUser.UserId!.Value,
            CreatedAt = Now,
            UpdatedAt = Now
        };
        db.Appointments.Add(appt);
        payments.AddForNewAppointment(appt, doctor);
        audit.Record(AuditActions.AppointmentCreated, nameof(Appointment), appt.Id, window == SlotWindow.Patient ? "paciente" : "equipe");
        return await SaveAsync(appt, ct);
    }

    private async Task<AppointmentOutcome> MoveAsync(Appointment appt, DateTime startsAt, SlotWindow window, string status, string by, CancellationToken ct)
    {
        var doctor = await db.Doctors.AsNoTracking().FirstAsync(d => d.Id == appt.DoctorId, ct);
        var start = Utc(startsAt);
        var check = await CheckSlotAsync(doctor, appt.PatientId, start, appt.Type, window, appt.Id, ct);
        if (check != AppointmentError.None) return new(check);

        appt.StartsAt = start;
        appt.EndsAt = start.AddMinutes(doctor.SlotMinutes);
        appt.Status = status;
        appt.UpdatedAt = Now;
        appt.ReminderSentAt = null;
        audit.Record(AuditActions.AppointmentRescheduled, nameof(Appointment), appt.Id, by);
        return await SaveAsync(appt, ct);
    }

    private async Task<AppointmentOutcome> CancelAsync(Appointment appt, string reason, string by, CancellationToken ct)
    {
        if (!CancelReasons.All.Contains(reason)) return new(AppointmentError.InvalidCancelReason);
        if (!appt.IsActive) return new(AppointmentError.NotActive);

        appt.Status = AppointmentStatuses.Cancelled;
        appt.CancelReason = reason;
        appt.CancelledAt = Now;
        appt.UpdatedAt = Now;
        audit.Record(AuditActions.AppointmentCancelled, nameof(Appointment), appt.Id, by);
        var outcome = await SaveAsync(appt, ct);
        if (outcome.Error != AppointmentError.None) return outcome;

        // Cobrança: a pagar vira cancelada; paga online é estornada (spec pagamentos, decisão 6).
        await payments.OnAppointmentCancelledAsync(appt.Id, ct);
        return new(AppointmentError.None, (await ProjectAsync(db.Appointments.AsNoTracking().Where(a => a.Id == appt.Id), ct)).Single());
    }

    /// <summary>O horário precisa estar entre os livres do médico (grade, bloqueios, janela) e o paciente, livre.</summary>
    private async Task<AppointmentError> CheckSlotAsync(Doctor doctor, Guid patientId, DateTime startsAt, string type, SlotWindow window,
        Guid? ignoreAppointmentId, CancellationToken ct)
    {
        var now = Now;
        if (window == SlotWindow.Patient && (startsAt < now + ScheduleService.PatientMinNotice || startsAt > now + ScheduleService.PatientMaxAhead))
            return AppointmentError.OutsideWindow;
        if (startsAt <= now) return AppointmentError.OutsideWindow;

        var date = ClinicTime.Today(startsAt);
        var free = await schedule.FreeSlotsAsync(doctor.Id, date, date, type, window, ignoreAppointmentId, ct);
        if (free is null) return ScheduleService.Offers(doctor, type) ? AppointmentError.DoctorNotFound : AppointmentError.InvalidType;
        if (!free.Contains(startsAt)) return AppointmentError.SlotUnavailable;

        var endsAt = startsAt.AddMinutes(doctor.SlotMinutes);
        var patientBusy = await db.Appointments.AnyAsync(a => a.PatientId == patientId && a.Id != ignoreAppointmentId
            && (a.Status == AppointmentStatuses.AwaitingConfirmation || a.Status == AppointmentStatuses.Confirmed)
            && a.StartsAt < endsAt && a.EndsAt > startsAt, ct);
        return patientBusy ? AppointmentError.PatientBusy : AppointmentError.None;
    }

    private async Task<AppointmentOutcome> SaveAsync(Appointment appt, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return new(AppointmentError.Conflict);
        }
        catch (DbUpdateException)
        {
            // Dois pedidos ao mesmo tempo para o mesmo horário: os índices únicos seguram o segundo.
            return new(AppointmentError.SlotUnavailable);
        }

        return new(AppointmentError.None, (await ProjectAsync(db.Appointments.AsNoTracking().Where(a => a.Id == appt.Id), ct)).Single());
    }

    private IQueryable<Appointment> Scoped(Guid? onlyDoctorUserId, bool tracking = false)
    {
        var query = tracking ? db.Appointments : db.Appointments.AsNoTracking();
        return onlyDoctorUserId is { } uid
            ? query.Where(a => db.Doctors.Any(d => d.Id == a.DoctorId && d.UserId == uid))
            : query;
    }

    private async Task<Patient?> MyPatientAsync(CancellationToken ct) =>
        currentUser.UserId is { } uid ? await db.Patients.AsNoTracking().FirstOrDefaultAsync(p => p.UserId == uid, ct) : null;

    private async Task<Appointment?> MyAppointmentAsync(Guid id, CancellationToken ct)
    {
        var patient = await MyPatientAsync(ct);
        return patient is null ? null : await db.Appointments.FirstOrDefaultAsync(a => a.Id == id && a.PatientId == patient.Id, ct);
    }

    /// <summary>Conta do paciente ativa (não excluída a pedido do titular).</summary>
    private Task<bool> AccountUsableAsync(Guid userId, CancellationToken ct) => db.Users.AnyAsync(u => u.Id == userId && u.IsActive, ct);

    private static DateTime Utc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };

    private async Task<IReadOnlyList<AppointmentInfo>> ProjectAsync(IQueryable<Appointment> query, CancellationToken ct) =>
        (await (from a in query
               join p in db.Patients on a.PatientId equals p.Id
               join d in db.Doctors on a.DoctorId equals d.Id
               from pay in db.Payments.Where(x => x.AppointmentId == a.Id).DefaultIfEmpty()
               select new AppointmentInfo(a.Id, p.Id, p.UserId, p.FullName, d.Id, d.UserId, d.FullName, d.Specialty,
                   a.StartsAt, a.EndsAt, a.Type, a.Reason, a.Status, a.CancelReason, a.CreatedAt,
                   pay != null ? pay.Status : null, pay != null ? (int?)pay.AmountCents : null))
            .ToListAsync(ct)).OrderBy(a => a.StartsAt).ToList();
}
