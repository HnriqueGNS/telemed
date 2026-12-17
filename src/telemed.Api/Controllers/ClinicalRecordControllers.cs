using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using telemed.Api.Contracts;
using telemed.Application.ClinicalRecords;
using telemed.Infrastructure.Identity;

namespace telemed.Api.Controllers;

/// <summary>Prontuário do paciente (spec prontuario): só médicos com vínculo; recepção e admin não leem nada clínico.</summary>
[ApiController]
[Route("api/patients/{patientId:guid}/record")]
[Authorize(Roles = Roles.Doctor, Policy = SecurityPolicies.ClinicalAccess)]
public class ClinicalRecordController(IClinicalRecordService records) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(Guid patientId, CancellationToken ct) =>
        RecordErrors.ToResult(this, await records.GetRecordAsync(patientId, ct), RecordResponse.From);

    [HttpPut("summary")]
    public async Task<IActionResult> Summary(Guid patientId, SaveSummaryRequest req, CancellationToken ct) =>
        RecordErrors.ToResult(this, await records.SaveSummaryAsync(patientId, new SummaryData(req.Allergies, req.Medications, req.Problems, req.History), ct),
            SummaryResponse.From);
}

/// <summary>Evolução da consulta, escrita pelo médico dela.</summary>
[ApiController]
[Route("api/appointments/{appointmentId:guid}/note")]
[Authorize(Roles = Roles.Doctor, Policy = SecurityPolicies.ClinicalAccess)]
public class ClinicalNoteController(IClinicalRecordService records) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(Guid appointmentId, CancellationToken ct)
    {
        var result = await records.GetNoteAsync(appointmentId, ct);
        if (result.Ok && result.Value is null) return NoContent();
        return RecordErrors.ToResult(this, result, n => NoteResponse.From(n!));
    }

    [HttpPut]
    public async Task<IActionResult> Save(Guid appointmentId, SaveNoteRequest req, CancellationToken ct) =>
        RecordErrors.ToResult(this, await records.SaveNoteAsync(appointmentId, new NoteData(req.Subjective, req.Objective, req.Assessment, req.Plan, req.Cid10), ct),
            NoteResponse.From);

    [HttpPost("finalize")]
    public async Task<IActionResult> Finalize(Guid appointmentId, CancellationToken ct) =>
        RecordErrors.ToResult(this, await records.FinalizeNoteAsync(appointmentId, ct), NoteResponse.From);
}

[ApiController]
[Route("api/clinical-notes/{noteId:guid}/addenda")]
[Authorize(Roles = Roles.Doctor, Policy = SecurityPolicies.ClinicalAccess)]
public class ClinicalAddendumController(IClinicalRecordService records) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Add(Guid noteId, AddAddendumRequest req, CancellationToken ct)
    {
        var result = await records.AddAddendumAsync(noteId, req.Text, ct);
        return result.Ok ? StatusCode(StatusCodes.Status201Created, AddendumResponse.From(result.Value)) : RecordErrors.ToResult(this, result, AddendumResponse.From);
    }
}

internal static class RecordErrors
{
    public static IActionResult ToResult<T, TResponse>(ControllerBase c, RecordResult<T> result, Func<T, TResponse> map) => result.Error switch
    {
        RecordError.None => c.Ok(map(result.Value)),
        RecordError.NotFound => c.NotFound(),
        RecordError.Finalized => c.Conflict(new { error = "Esta evolução já foi finalizada. Para corrigir, inclua um adendo." }),
        RecordError.NotWritable => c.Conflict(new { error = "A evolução só pode ser escrita a partir de 15 minutos antes da consulta, e não em consulta cancelada ou com falta." }),
        RecordError.Empty => c.BadRequest(new { error = "Preencha ao menos um campo antes de concluir." }),
        RecordError.InvalidCid => c.BadRequest(new { error = "CID-10 inválido. Use o formato A00, A00.0 ou A00.00." }),
        RecordError.NotFinalized => c.Conflict(new { error = "Adendos só podem ser incluídos em evoluções finalizadas." }),
        RecordError.Conflict => c.Conflict(new { error = "Esta evolução foi alterada em outra janela. Recarregue e tente de novo." }),
        _ => c.StatusCode(StatusCodes.Status500InternalServerError),
    };
}
