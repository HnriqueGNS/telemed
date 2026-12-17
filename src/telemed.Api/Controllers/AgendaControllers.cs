using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using telemed.Api.Contracts;
using telemed.Api.Services;
using telemed.Application.Abstractions;
using telemed.Application.Agenda;
using telemed.Application.Clinics;
using telemed.Domain.Entities;
using telemed.Infrastructure.Identity;

namespace telemed.Api.Controllers;

/// <summary>
/// Grade, bloqueios e horários livres de um médico (spec agenda). A equipe consulta; recepção e admin editam.
/// </summary>
[ApiController]
[Route("api/doctors/{doctorId:guid}")]
[Authorize(Roles = AgendaRoles.Staff, Policy = SecurityPolicies.ClinicalAccess)]
public class DoctorScheduleController(IScheduleService schedule) : ControllerBase
{
    [HttpGet("schedule")]
    public async Task<IActionResult> Get(Guid doctorId, CancellationToken ct) =>
        await schedule.GetScheduleAsync(doctorId, ct) is { } s ? Ok(ScheduleResponse.From(s)) : NotFound();

    [Authorize(Roles = AgendaRoles.Editors)]
    [HttpPut("schedule")]
    public async Task<IActionResult> Update(Guid doctorId, ScheduleRequest req, CancellationToken ct)
    {
        var rules = req.Rules.Select(r => r.ToData()).ToList();
        if (rules.Any(r => r is null))
            return BadRequest(new { error = "Use horas no formato HH:mm.", field = "rules" });

        return await schedule.UpdateScheduleAsync(doctorId, new ScheduleData(req.SlotMinutes, req.OffersTelehealth, req.OffersInPerson, rules!), ct) switch
        {
            ScheduleResult.Ok => Ok(ScheduleResponse.From((await schedule.GetScheduleAsync(doctorId, ct))!)),
            ScheduleResult.NotFound => NotFound(),
            ScheduleResult.InvalidSlotMinutes => BadRequest(new { error = "Escolha 15, 20, 30, 45 ou 60 minutos.", field = "slotMinutes" }),
            ScheduleResult.NoType => BadRequest(new { error = "Marque ao menos um tipo de consulta.", field = "types" }),
            ScheduleResult.OverlappingRules => BadRequest(new { error = "Há intervalos sobrepostos no mesmo dia.", field = "rules" }),
            _ => BadRequest(new { error = "Cada intervalo precisa terminar depois de começar.", field = "rules" })
        };
    }

    [HttpGet("blocks")]
    public async Task<IActionResult> Blocks(Guid doctorId, CancellationToken ct) =>
        await schedule.ListBlocksAsync(doctorId, ct) is { } blocks ? Ok(blocks) : NotFound();

    [Authorize(Roles = AgendaRoles.Editors)]
    [HttpPost("blocks")]
    public async Task<IActionResult> AddBlock(Guid doctorId, BlockRequest req, CancellationToken ct)
    {
        var (result, block) = await schedule.AddBlockAsync(doctorId, req.StartDate, req.EndDate, ct);
        return result switch
        {
            ScheduleResult.Ok => StatusCode(StatusCodes.Status201Created, block),
            ScheduleResult.NotFound => NotFound(),
            _ => BadRequest(new { error = "Informe um período de até um ano, que não termine no passado.", field = "endDate" })
        };
    }

    [Authorize(Roles = AgendaRoles.Editors)]
    [HttpDelete("blocks/{blockId:guid}")]
    public async Task<IActionResult> RemoveBlock(Guid doctorId, Guid blockId, CancellationToken ct) =>
        await schedule.RemoveBlockAsync(doctorId, blockId, ct) ? NoContent() : NotFound();

    /// <summary>Horários livres (UTC) para a equipe marcar: a partir de agora, sem o limite de 60 dias do paciente.</summary>
    [HttpGet("slots")]
    public Task<IActionResult> Slots(Guid doctorId, [FromQuery] DateOnly from, [FromQuery] DateOnly to, [FromQuery] string type, CancellationToken ct) =>
        AgendaRoles.SlotsAsync(this, schedule, doctorId, from, to, type, SlotWindow.Staff, ct);
}

/// <summary>Consultas da clínica para a equipe. O médico só vê e só registra o desfecho das dele.</summary>
[ApiController]
[Route("api/appointments")]
[Authorize(Roles = AgendaRoles.Staff, Policy = SecurityPolicies.ClinicalAccess)]
public class AppointmentsController(IAppointmentService appointments, ICurrentUser currentUser, UserManager<ApplicationUser> users, AccountEmails emails)
    : ControllerBase
{
    private Guid? OnlyDoctor => User.IsInRole(Roles.Reception) || User.IsInRole(Roles.Admin) ? null : currentUser.UserId;

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] DateOnly from, [FromQuery] DateOnly to, [FromQuery] Guid? doctorId, CancellationToken ct)
    {
        if (to < from || to.DayNumber - from.DayNumber > 62)
            return BadRequest(new { error = "Consulte no máximo 62 dias por vez." });
        return Ok((await appointments.ListAsync(from, to, doctorId, OnlyDoctor, ct)).Select(AppointmentResponse.From));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct) =>
        await appointments.GetAsync(id, OnlyDoctor, ct) is { } a ? Ok(AppointmentResponse.From(a)) : NotFound();

    /// <summary>Pendências da agenda para o Painel. O médico vê só as das consultas dele.</summary>
    [HttpGet("summary")]
    public async Task<IActionResult> Summary(CancellationToken ct) => Ok(await appointments.SummaryAsync(OnlyDoctor, ct));

    /// <summary>Marcada pela clínica: nasce aguardando a confirmação do paciente, que recebe um e-mail.</summary>
    [Authorize(Roles = AgendaRoles.Editors)]
    [HttpPost]
    public async Task<IActionResult> Book(BookAppointmentRequest req, CancellationToken ct)
    {
        var result = await appointments.BookByStaffAsync(new BookData(req.PatientId, req.DoctorId, req.StartsAt.UtcDateTime, req.Type, req.Reason), ct);
        if (!result.Ok) return AgendaErrors.ToResult(this, result.Error);
        await NotifyAsync(result.Appointment!, ct: ct);
        return StatusCode(StatusCodes.Status201Created, AppointmentResponse.From(result.Appointment!));
    }

    [Authorize(Roles = AgendaRoles.Editors)]
    [HttpPost("{id:guid}/reschedule")]
    public async Task<IActionResult> Reschedule(Guid id, RescheduleRequest req, CancellationToken ct)
    {
        var result = await appointments.RescheduleByStaffAsync(id, req.StartsAt.UtcDateTime, ct);
        if (!result.Ok) return AgendaErrors.ToResult(this, result.Error);
        await NotifyAsync(result.Appointment!, ct: ct);
        return Ok(AppointmentResponse.From(result.Appointment!));
    }

    [Authorize(Roles = AgendaRoles.Editors)]
    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, CancelRequest req, CancellationToken ct)
    {
        var result = await appointments.CancelByStaffAsync(id, req.Reason, ct);
        if (!result.Ok) return AgendaErrors.ToResult(this, result.Error);
        await NotifyAsync(result.Appointment!, cancelled: true, ct);
        return Ok(AppointmentResponse.From(result.Appointment!));
    }

    /// <summary>Realizada (completed) ou faltou (no_show), a partir do início da consulta.</summary>
    [HttpPost("{id:guid}/outcome")]
    public async Task<IActionResult> Outcome(Guid id, OutcomeRequest req, CancellationToken ct)
    {
        var result = await appointments.SetOutcomeAsync(id, req.Status, OnlyDoctor, ct);
        return result.Ok ? Ok(AppointmentResponse.From(result.Appointment!)) : AgendaErrors.ToResult(this, result.Error);
    }

    /// <summary>Só para contas em uso (e-mail confirmado e senha criada); quem ainda tem convite pendente vê ao entrar.</summary>
    private async Task NotifyAsync(AppointmentInfo a, bool cancelled = false, CancellationToken ct = default)
    {
        // Consulta que já passou não gera aviso.
        if (a.StartsAt <= DateTime.UtcNow) return;
        var user = await users.FindByIdAsync(a.PatientUserId.ToString());
        if (user is not { IsActive: true, EmailConfirmed: true, PasswordHash: not null }) return;
        if (cancelled) await emails.SendAppointmentCancelledAsync(user, a.StartsAt, a.Type, ct);
        else await emails.SendAppointmentScheduledAsync(user, a.StartsAt, a.Type, ct);
    }
}

/// <summary>Consultas do próprio paciente (spec telas-do-paciente, decisões 1, 2 e 4).</summary>
[ApiController]
[Route("api/my")]
[Authorize(Roles = Roles.Patient)]
public class MyAppointmentsController(IAppointmentService appointments, IScheduleService schedule, IClinicService clinics) : ControllerBase
{
    /// <summary>Nome e endereço da clínica, para a consulta presencial.</summary>
    [HttpGet("clinic")]
    public async Task<IActionResult> Clinic(CancellationToken ct) =>
        await clinics.GetAsync(ct) is { } c ? Ok(new { name = c.Name, address = c.Address }) : NotFound();

    [HttpGet("doctors")]
    public async Task<IActionResult> Doctors(CancellationToken ct) => Ok(await appointments.ListBookableDoctorsAsync(ct));

    [HttpGet("doctors/{doctorId:guid}/slots")]
    public Task<IActionResult> Slots(Guid doctorId, [FromQuery] DateOnly from, [FromQuery] DateOnly to, [FromQuery] string type, CancellationToken ct) =>
        AgendaRoles.SlotsAsync(this, schedule, doctorId, from, to, type, SlotWindow.Patient, ct);

    [HttpGet("appointments")]
    public async Task<IActionResult> List(CancellationToken ct) =>
        await appointments.ListMineAsync(ct) is { } list ? Ok(list.Select(MyAppointmentResponse.From)) : NotFound();

    [HttpPost("appointments")]
    public async Task<IActionResult> Book(BookAppointmentRequest req, CancellationToken ct)
    {
        var result = await appointments.BookByPatientAsync(new BookData(null, req.DoctorId, req.StartsAt.UtcDateTime, req.Type, req.Reason), ct);
        return result.Ok ? StatusCode(StatusCodes.Status201Created, MyAppointmentResponse.From(result.Appointment!)) : AgendaErrors.ToResult(this, result.Error);
    }

    [HttpPost("appointments/{id:guid}/confirm")]
    public async Task<IActionResult> Confirm(Guid id, CancellationToken ct) => Mine(await appointments.ConfirmByPatientAsync(id, ct));

    [HttpPost("appointments/{id:guid}/reschedule")]
    public async Task<IActionResult> Reschedule(Guid id, RescheduleRequest req, CancellationToken ct) =>
        Mine(await appointments.RescheduleByPatientAsync(id, req.StartsAt.UtcDateTime, ct));

    [HttpPost("appointments/{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, CancelRequest req, CancellationToken ct) =>
        Mine(await appointments.CancelByPatientAsync(id, req.Reason, ct));

    private IActionResult Mine(AppointmentOutcome result) =>
        result.Ok ? Ok(MyAppointmentResponse.From(result.Appointment!)) : AgendaErrors.ToResult(this, result.Error);
}

internal static class AgendaRoles
{
    public const string Staff = Roles.Reception + "," + Roles.Admin + "," + Roles.Doctor;
    public const string Editors = Roles.Reception + "," + Roles.Admin;

    public static async Task<IActionResult> SlotsAsync(ControllerBase c, IScheduleService schedule, Guid doctorId, DateOnly from, DateOnly to,
        string type, SlotWindow window, CancellationToken ct)
    {
        if (to < from || to.DayNumber - from.DayNumber > 62)
            return c.BadRequest(new { error = "Consulte no máximo 62 dias por vez." });
        if (!AppointmentTypes.All.Contains(type))
            return c.BadRequest(new { error = "Tipo de consulta inválido.", field = "type" });

        var slots = await schedule.FreeSlotsAsync(doctorId, from, to, type, window, ct: ct);
        return slots is null ? c.NotFound() : c.Ok(slots.Select(AgendaJson.Utc));
    }
}
