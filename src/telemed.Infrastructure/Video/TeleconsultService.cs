using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using telemed.Application.Abstractions;
using telemed.Application.Auditing;
using telemed.Application.Consents;
using telemed.Application.Payments;
using telemed.Application.Teleconsult;
using telemed.Domain.Entities;
using telemed.Infrastructure.Persistence;

namespace telemed.Infrastructure.Video;

public sealed class TeleconsultService(
    AppDbContext db,
    IVideoRooms rooms,
    IConsentService consents,
    IPaymentService payments,
    IAuditLog audit,
    ICurrentUser currentUser,
    TimeProvider clock,
    ILogger<TeleconsultService> logger) : ITeleconsultService
{
    /// <summary>A sala de espera abre 15 min antes (decisão 5 de telas-do-paciente).</summary>
    public static readonly TimeSpan OpensBefore = TimeSpan.FromMinutes(15);

    /// <summary>Aceita entrada até 30 min depois do fim previsto (decisão 4 da spec teleconsulta).</summary>
    public static readonly TimeSpan ClosesAfter = TimeSpan.FromMinutes(30);

    /// <summary>A tela do paciente avisa a cada 5 s; sem aviso há 20 s, ele saiu da espera.</summary>
    public static readonly TimeSpan WaitingFresh = TimeSpan.FromSeconds(20);

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private sealed record Row(Appointment A, Guid PatientUserId, string PatientName, Guid DoctorUserId, string DoctorName);

    // ----- Médico -----

    public async Task<RoomResult> GetForDoctorAsync(Guid appointmentId, CancellationToken ct = default)
    {
        var row = await DoctorRowAsync(appointmentId, ct);
        if (row is null) return new(RoomError.NotFound);
        if (row.A.Type != AppointmentTypes.Telehealth) return new(RoomError.NotTelehealth);
        return new(RoomError.None, Info(row, null));
    }

    public async Task<RoomResult> StartAsync(Guid appointmentId, CancellationToken ct = default)
    {
        var row = await DoctorRowAsync(appointmentId, ct, tracking: true);
        if (row is null) return new(RoomError.NotFound);
        var a = row.A;
        if (a.Type != AppointmentTypes.Telehealth) return new(RoomError.NotTelehealth);
        if (!a.IsActive || a.CallEndedAt is not null) return new(RoomError.NotActive);
        if (!InWindow(a)) return new(RoomError.OutsideWindow, Info(row, null));
        if (!rooms.Configured) return new(RoomError.Unavailable);

        // Criar de novo é inofensivo e recupera a sala se o servidor de vídeo reiniciou.
        try
        {
            await rooms.CreateRoomAsync(RoomName(a), ct);
        }
        catch (HttpRequestException e)
        {
            logger.LogError(e, "Falha ao criar a sala de vídeo da consulta {AppointmentId}", a.Id);
            return new(RoomError.Unavailable);
        }

        if (a.CallStartedAt is null)
        {
            a.CallStartedAt = Now;
            a.UpdatedAt = Now;
            audit.Record(AuditActions.TeleconsultStarted, nameof(Appointment), a.Id);
            if (!await SaveAsync(ct)) return new(RoomError.Conflict);
        }

        return new(RoomError.None, Info(row, rooms.JoinToken(RoomName(a), row.DoctorUserId, row.DoctorName)));
    }

    public async Task<RoomResult> EndAsync(Guid appointmentId, string status, CancellationToken ct = default)
    {
        var row = await DoctorRowAsync(appointmentId, ct, tracking: true);
        if (row is null) return new(RoomError.NotFound);
        var a = row.A;
        if (a.Type != AppointmentTypes.Telehealth) return new(RoomError.NotTelehealth);
        if (status is not (AppointmentStatuses.Completed or AppointmentStatuses.NoShow)) return new(RoomError.InvalidOutcome);
        if (!a.IsActive) return new(RoomError.NotActive);
        if (status == AppointmentStatuses.Completed && a.CallStartedAt is null) return new(RoomError.NotStarted);
        if (status == AppointmentStatuses.NoShow && Now < a.StartsAt) return new(RoomError.TooEarly);

        a.Status = status;
        a.CallEndedAt = Now;
        a.UpdatedAt = Now;
        audit.Record(AuditActions.TeleconsultEnded, nameof(Appointment), a.Id, status);
        audit.Record(AuditActions.AppointmentOutcome, nameof(Appointment), a.Id, status);
        if (!await SaveAsync(ct)) return new(RoomError.Conflict);

        if (a.CallStartedAt is not null && rooms.Configured)
        {
            try
            {
                await rooms.DeleteRoomAsync(RoomName(a), ct);
            }
            catch (HttpRequestException e)
            {
                // O desfecho já está gravado; a sala vazia some sozinha pelo empty_timeout.
                logger.LogWarning(e, "Falha ao apagar a sala de vídeo da consulta {AppointmentId}", a.Id);
            }
        }

        return new(RoomError.None, Info(row, null));
    }

    // ----- Paciente -----

    public async Task<RoomResult> PatientWaitAsync(Guid appointmentId, CancellationToken ct = default)
    {
        if (currentUser.UserId is not { } uid) return new(RoomError.NotFound);
        var row = await RowAsync(appointmentId, uid, null, tracking: true, ct);
        if (row is null) return new(RoomError.NotFound);
        var a = row.A;
        if (a.Type != AppointmentTypes.Telehealth) return new(RoomError.NotTelehealth);
        if (a.CallEndedAt is not null && !a.IsActive) return new(RoomError.None, Info(row, null));
        if (!a.IsActive) return new(RoomError.NotActive);
        if (!await consents.HasActiveConsentAsync(uid, ct)) return new(RoomError.ConsentRequired);
        if (await payments.BlocksTeleconsultAsync(a.Id, ct)) return new(RoomError.PaymentRequired, Info(row, null));
        if (!InWindow(a)) return new(RoomError.OutsideWindow, Info(row, null));
        if (!rooms.Configured) return new(RoomError.Unavailable);

        // Entrar na espera confirma a presença de quem ainda não tinha confirmado.
        if (a.Status == AppointmentStatuses.AwaitingConfirmation)
        {
            a.Status = AppointmentStatuses.Confirmed;
            audit.Record(AuditActions.AppointmentConfirmed, nameof(Appointment), a.Id);
        }

        a.PatientWaitingAt = Now;
        if (!await SaveAsync(ct)) return new(RoomError.Conflict);

        string? token = null;
        if (a.CallStartedAt is not null)
        {
            token = rooms.JoinToken(RoomName(a), uid, row.PatientName);
            audit.Record(AuditActions.TeleconsultJoined, nameof(Appointment), a.Id);
            await db.SaveChangesAsync(ct);
        }

        return new(RoomError.None, Info(row, token));
    }

    // ----- Apoio -----

    private static string RoomName(Appointment a) => a.Id.ToString();

    private bool InWindow(Appointment a) => Now >= a.StartsAt - OpensBefore && Now <= a.EndsAt + ClosesAfter;

    private RoomInfo Info(Row row, string? token)
    {
        var a = row.A;
        var state = !a.IsActive || a.CallEndedAt is not null ? RoomStates.Ended
            : a.CallStartedAt is not null && Now <= a.EndsAt + ClosesAfter ? RoomStates.InCall
            : Now < a.StartsAt - OpensBefore ? RoomStates.NotOpen
            : Now > a.EndsAt + ClosesAfter ? RoomStates.Closed
            : RoomStates.Waiting;
        var waiting = a.PatientWaitingAt is { } w && Now - w <= WaitingFresh;
        return new RoomInfo(a.Id, state, a.StartsAt - OpensBefore, a.EndsAt + ClosesAfter, a.StartsAt,
            row.PatientName, row.DoctorName, waiting, token, a.Status, a.PatientId);
    }

    /// <summary>Consulta com os nomes e as contas do paciente e do médico; filtros aplicados antes da projeção.</summary>
    private Task<Row?> RowAsync(Guid id, Guid? patientUserId, Guid? doctorUserId, bool tracking, CancellationToken ct)
    {
        var appointments = tracking ? db.Appointments : db.Appointments.AsNoTracking();
        var query = from a in appointments
                    join p in db.Patients on a.PatientId equals p.Id
                    join d in db.Doctors on a.DoctorId equals d.Id
                    where a.Id == id
                    select new { a, p, d };
        if (patientUserId is { } pu) query = query.Where(x => x.p.UserId == pu);
        if (doctorUserId is { } du) query = query.Where(x => x.d.UserId == du);
        return query.Select(x => new Row(x.a, x.p.UserId, x.p.FullName, x.d.UserId, x.d.FullName)).FirstOrDefaultAsync(ct);
    }

    /// <summary>Só o médico da consulta: para os outros, a consulta não existe.</summary>
    private Task<Row?> DoctorRowAsync(Guid id, CancellationToken ct, bool tracking = false) =>
        currentUser.UserId is { } uid ? RowAsync(id, null, uid, tracking, ct) : Task.FromResult<Row?>(null);

    private async Task<bool> SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
    }
}
