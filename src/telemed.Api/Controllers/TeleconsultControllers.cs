using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using telemed.Api.Contracts;
using telemed.Application.Teleconsult;
using telemed.Infrastructure.Identity;

namespace telemed.Api.Controllers;

/// <summary>Sala da teleconsulta para o médico da consulta (spec teleconsulta). Recepção e admin não entram.</summary>
[ApiController]
[Route("api/appointments/{id:guid}/room")]
[Authorize(Roles = Roles.Doctor, Policy = SecurityPolicies.ClinicalAccess)]
public class DoctorRoomController(ITeleconsultService teleconsult) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct) => TeleconsultErrors.ToResult(this, await teleconsult.GetForDoctorAsync(id, ct));

    [HttpPost("start")]
    public async Task<IActionResult> Start(Guid id, CancellationToken ct) => TeleconsultErrors.ToResult(this, await teleconsult.StartAsync(id, ct));

    [HttpPost("end")]
    public async Task<IActionResult> End(Guid id, EndRoomRequest req, CancellationToken ct) =>
        TeleconsultErrors.ToResult(this, await teleconsult.EndAsync(id, req.Status, ct));
}

/// <summary>Sala de espera do paciente: chamada a cada poucos segundos enquanto ele espera o médico iniciar.</summary>
[ApiController]
[Route("api/my/appointments/{id:guid}/room")]
[Authorize(Roles = Roles.Patient)]
public class PatientRoomController(ITeleconsultService teleconsult) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Wait(Guid id, CancellationToken ct) => TeleconsultErrors.ToResult(this, await teleconsult.PatientWaitAsync(id, ct));
}

internal static class TeleconsultErrors
{
    public static IActionResult ToResult(ControllerBase c, RoomResult r) => r.Error switch
    {
        RoomError.None => c.Ok(RoomResponse.From(r.Room!)),
        RoomError.NotFound => c.NotFound(),
        RoomError.NotTelehealth => c.Conflict(new { error = "Esta consulta é presencial." }),
        RoomError.NotActive => c.Conflict(new { error = "Esta consulta não está mais ativa." }),
        RoomError.OutsideWindow => c.Conflict(new
        {
            error = "A sala abre 15 minutos antes do horário e fecha 30 minutos depois do fim previsto.",
            opensAt = r.Room is null ? (DateTime?)null : AgendaJson.Utc(r.Room.OpensAt),
            closesAt = r.Room is null ? (DateTime?)null : AgendaJson.Utc(r.Room.ClosesAt)
        }),
        RoomError.ConsentRequired => c.StatusCode(StatusCodes.Status403Forbidden,
            new { error = "Aceite a versão vigente dos termos para entrar na teleconsulta.", consentRequired = true }),
        RoomError.NotStarted => c.Conflict(new { error = "A chamada não foi iniciada. Se o paciente não entrou, registre a falta." }),
        RoomError.TooEarly => c.Conflict(new { error = "A falta só pode ser registrada depois do horário da consulta." }),
        RoomError.InvalidOutcome => c.BadRequest(new { error = "Informe realizada ou faltou.", field = "status" }),
        RoomError.Unavailable => c.StatusCode(StatusCodes.Status503ServiceUnavailable,
            new { error = "A teleconsulta está indisponível no momento. Tente de novo em instantes ou fale com a clínica." }),
        RoomError.PaymentRequired => c.StatusCode(StatusCodes.Status402PaymentRequired,
            new { error = "A clínica pede o pagamento antes da teleconsulta. Pague para entrar na sala.", paymentRequired = true }),
        _ => c.Conflict(new { error = "A consulta foi alterada ao mesmo tempo. Tente de novo." })
    };
}
