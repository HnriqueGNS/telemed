using Microsoft.EntityFrameworkCore;
using telemed.Application.Agenda;
using telemed.Application.Auditing;
using telemed.Domain.Entities;
using telemed.Infrastructure.Persistence;

namespace telemed.Infrastructure.Agenda;

public sealed class ScheduleService(AppDbContext db, IAuditLog audit, TimeProvider clock) : IScheduleService
{
    public static readonly TimeSpan PatientMinNotice = TimeSpan.FromHours(2);
    public static readonly TimeSpan PatientMaxAhead = TimeSpan.FromDays(60);

    public async Task<ScheduleInfo?> GetScheduleAsync(Guid doctorId, CancellationToken ct = default)
    {
        var doctor = await db.Doctors.AsNoTracking().FirstOrDefaultAsync(d => d.Id == doctorId, ct);
        if (doctor is null) return null;

        var rules = await db.DoctorScheduleRules.AsNoTracking()
            .Where(r => r.DoctorId == doctorId)
            .ToListAsync(ct);
        return new ScheduleInfo(doctor.Id, doctor.SlotMinutes, doctor.OffersTelehealth, doctor.OffersInPerson,
            rules.OrderBy(r => r.DayOfWeek).ThenBy(r => r.StartTime).Select(r => new ScheduleRuleData(r.DayOfWeek, r.StartTime, r.EndTime)).ToList());
    }

    public async Task<ScheduleResult> UpdateScheduleAsync(Guid doctorId, ScheduleData data, CancellationToken ct = default)
    {
        var doctor = await db.Doctors.FirstOrDefaultAsync(d => d.Id == doctorId, ct);
        if (doctor is null) return ScheduleResult.NotFound;
        if (!Doctor.AllowedSlotMinutes.Contains(data.SlotMinutes)) return ScheduleResult.InvalidSlotMinutes;
        if (!data.OffersTelehealth && !data.OffersInPerson) return ScheduleResult.NoType;

        var rules = data.Rules.Select(r => r with { Start = Minute(r.Start), End = Minute(r.End) }).ToList();
        if (rules.Count > 70 || rules.Any(r => !Enum.IsDefined(r.DayOfWeek) || r.Start >= r.End))
            return ScheduleResult.InvalidRule;
        foreach (var day in rules.GroupBy(r => r.DayOfWeek))
        {
            var ordered = day.OrderBy(r => r.Start).ToList();
            if (ordered.Zip(ordered.Skip(1)).Any(p => p.Second.Start < p.First.End)) return ScheduleResult.OverlappingRules;
        }

        // A grade vale para os próximos horários; consultas já marcadas não mudam.
        doctor.SlotMinutes = data.SlotMinutes;
        doctor.OffersTelehealth = data.OffersTelehealth;
        doctor.OffersInPerson = data.OffersInPerson;
        db.DoctorScheduleRules.RemoveRange(await db.DoctorScheduleRules.Where(r => r.DoctorId == doctorId).ToListAsync(ct));
        db.DoctorScheduleRules.AddRange(rules.Select(r => new DoctorScheduleRule
        {
            DoctorId = doctorId,
            DayOfWeek = r.DayOfWeek,
            StartTime = r.Start,
            EndTime = r.End
        }));
        audit.Record(AuditActions.ScheduleUpdated, nameof(Doctor), doctorId);
        await db.SaveChangesAsync(ct);
        return ScheduleResult.Ok;
    }

    public async Task<IReadOnlyList<BlockInfo>?> ListBlocksAsync(Guid doctorId, CancellationToken ct = default)
    {
        if (!await db.Doctors.AnyAsync(d => d.Id == doctorId, ct)) return null;
        var today = ClinicTime.Today(clock.GetUtcNow().UtcDateTime);
        return await db.DoctorBlocks.AsNoTracking()
            .Where(b => b.DoctorId == doctorId && b.EndDate >= today)
            .OrderBy(b => b.StartDate)
            .Select(b => new BlockInfo(b.Id, b.StartDate, b.EndDate))
            .ToListAsync(ct);
    }

    public async Task<(ScheduleResult Result, BlockInfo? Block)> AddBlockAsync(Guid doctorId, DateOnly start, DateOnly end, CancellationToken ct = default)
    {
        if (!await db.Doctors.AnyAsync(d => d.Id == doctorId, ct)) return (ScheduleResult.NotFound, null);
        var today = ClinicTime.Today(clock.GetUtcNow().UtcDateTime);
        if (end < start || end < today || end.DayNumber - start.DayNumber > 366) return (ScheduleResult.InvalidBlock, null);

        var block = new DoctorBlock { DoctorId = doctorId, StartDate = start, EndDate = end };
        db.DoctorBlocks.Add(block);
        audit.Record(AuditActions.ScheduleBlockAdded, nameof(Doctor), doctorId);
        await db.SaveChangesAsync(ct);
        return (ScheduleResult.Ok, new BlockInfo(block.Id, block.StartDate, block.EndDate));
    }

    public async Task<bool> RemoveBlockAsync(Guid doctorId, Guid blockId, CancellationToken ct = default)
    {
        var block = await db.DoctorBlocks.FirstOrDefaultAsync(b => b.Id == blockId && b.DoctorId == doctorId, ct);
        if (block is null) return false;
        db.DoctorBlocks.Remove(block);
        audit.Record(AuditActions.ScheduleBlockRemoved, nameof(Doctor), doctorId);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<IReadOnlyList<DateTime>?> FreeSlotsAsync(Guid doctorId, DateOnly from, DateOnly to, string type, SlotWindow window,
        Guid? ignoreAppointmentId = null, CancellationToken ct = default)
    {
        var doctor = await db.Doctors.AsNoTracking().FirstOrDefaultAsync(d => d.Id == doctorId, ct);
        if (doctor is null || !Offers(doctor, type) || !await IsActiveAsync(doctor, ct)) return null;

        var now = clock.GetUtcNow().UtcDateTime;
        var (earliest, latest) = window == SlotWindow.Patient
            ? (now + PatientMinNotice, now + PatientMaxAhead)
            : (now, DateTime.MaxValue);

        var rules = await db.DoctorScheduleRules.AsNoTracking().Where(r => r.DoctorId == doctorId).ToListAsync(ct);
        var blocks = await db.DoctorBlocks.AsNoTracking()
            .Where(b => b.DoctorId == doctorId && b.EndDate >= from && b.StartDate <= to)
            .ToListAsync(ct);

        // Margem de um dia nas pontas: a conversão de fuso pode mover a consulta de data.
        var rangeStart = ClinicTime.ToUtc(from.AddDays(-1), TimeOnly.MinValue);
        var rangeEnd = ClinicTime.ToUtc(to.AddDays(2), TimeOnly.MinValue);
        var busy = await db.Appointments.AsNoTracking()
            .Where(a => a.DoctorId == doctorId
                        && (a.Status == AppointmentStatuses.AwaitingConfirmation || a.Status == AppointmentStatuses.Confirmed)
                        && a.Id != ignoreAppointmentId
                        && a.StartsAt < rangeEnd && a.EndsAt > rangeStart)
            .Select(a => new { a.StartsAt, a.EndsAt })
            .ToListAsync(ct);

        var length = TimeSpan.FromMinutes(doctor.SlotMinutes);
        var slots = new List<DateTime>();
        for (var date = from; date <= to; date = date.AddDays(1))
        {
            if (blocks.Any(b => b.StartDate <= date && date <= b.EndDate)) continue;
            foreach (var rule in rules.Where(r => r.DayOfWeek == date.DayOfWeek).OrderBy(r => r.StartTime))
            {
                var endMinute = (int)rule.EndTime.ToTimeSpan().TotalMinutes;
                for (var m = (int)rule.StartTime.ToTimeSpan().TotalMinutes; m + doctor.SlotMinutes <= endMinute; m += doctor.SlotMinutes)
                {
                    var start = ClinicTime.ToUtc(date, TimeOnly.FromTimeSpan(TimeSpan.FromMinutes(m)));
                    var end = start + length;
                    if (start < earliest || start > latest) continue;
                    if (busy.Any(b => b.StartsAt < end && b.EndsAt > start)) continue;
                    slots.Add(start);
                }
            }
        }

        return slots;
    }

    internal static bool Offers(Doctor doctor, string type) =>
        type == AppointmentTypes.Telehealth ? doctor.OffersTelehealth : type == AppointmentTypes.InPerson && doctor.OffersInPerson;

    private async Task<bool> IsActiveAsync(Doctor doctor, CancellationToken ct) =>
        await db.Users.AnyAsync(u => u.Id == doctor.UserId && u.IsActive, ct);

    private static TimeOnly Minute(TimeOnly t) => new(t.Hour, t.Minute);
}
