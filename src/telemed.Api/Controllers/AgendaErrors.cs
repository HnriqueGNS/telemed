using Microsoft.AspNetCore.Mvc;
using telemed.Application.Agenda;

namespace telemed.Api.Controllers;

/// <summary>Mensagens das recusas de agendamento, iguais para a equipe e o paciente.</summary>
internal static class AgendaErrors
{
    public static IActionResult ToResult(ControllerBase c, AppointmentError error) => error switch
    {
        AppointmentError.NotFound => c.NotFound(),
        AppointmentError.PatientNotFound => c.BadRequest(new { error = "Paciente não encontrado ou com a conta encerrada.", field = "patientId" }),
        AppointmentError.DoctorNotFound => c.BadRequest(new { error = "Médico não encontrado ou sem atendimento.", field = "doctorId" }),
        AppointmentError.InvalidType => c.BadRequest(new { error = "Este médico não atende esse tipo de consulta.", field = "type" }),
        AppointmentError.InvalidReason => c.BadRequest(new { error = "Escolha o motivo da consulta.", field = "reason" }),
        AppointmentError.InvalidCancelReason => c.BadRequest(new { error = "Escolha o motivo do cancelamento.", field = "reason" }),
        AppointmentError.SlotUnavailable => c.Conflict(new { error = "Este horário não está mais livre. Escolha outro.", field = "startsAt" }),
        AppointmentError.PatientBusy => c.Conflict(new { error = "O paciente já tem uma consulta nesse horário.", field = "startsAt" }),
        AppointmentError.OutsideWindow => c.BadRequest(new { error = "Escolha um horário entre 2 horas e 60 dias a partir de agora.", field = "startsAt" }),
        AppointmentError.TooManyUpcoming => c.Conflict(new { error = "Você já tem 3 consultas marcadas. Cancele uma ou fale com a recepção." }),
        AppointmentError.ConsentRequired => c.StatusCode(StatusCodes.Status403Forbidden, new { error = "Aceite a versão vigente dos termos para agendar.", consentRequired = true }),
        AppointmentError.TooLate => c.Conflict(new { error = "Faltam menos de 24 horas para a consulta. Fale com a recepção." }),
        AppointmentError.NotActive => c.Conflict(new { error = "Esta consulta não pode mais ser alterada." }),
        AppointmentError.TooEarly => c.Conflict(new { error = "O desfecho só pode ser registrado depois do início da consulta." }),
        AppointmentError.InvalidOutcome => c.BadRequest(new { error = "Informe realizada ou faltou.", field = "status" }),
        _ => c.Conflict(new { error = "A consulta foi alterada por outra pessoa. Atualize a página." })
    };
}
