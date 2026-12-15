using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using telemed.Api.Contracts;
using telemed.Api.Services;
using telemed.Application.Abstractions;
using telemed.Application.Privacy;
using telemed.Domain.Entities;
using telemed.Infrastructure.Identity;

namespace telemed.Api.Controllers;

/// <summary>Pedidos do titular feitos pelo próprio paciente (Privacidade e termos, "Seus direitos").</summary>
[ApiController]
[Route("api/privacy/requests")]
[Authorize(Roles = Roles.Patient)]
public class PrivacyController(IDataSubjectRequestService requests, ICurrentUser currentUser) : ControllerBase
{
    private static readonly JsonSerializerOptions ExportJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId) return Unauthorized();
        return Ok((await requests.ListMineAsync(userId, ct)).Select(DataRequestResponse.From));
    }

    [HttpPost]
    public async Task<IActionResult> Create(CreateDataRequest req, CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId) return Unauthorized();

        var outcome = await requests.CreateAsync(userId, req.Type, ct);
        return outcome.Result switch
        {
            CreateRequestResult.Created => StatusCode(StatusCodes.Status201Created, DataRequestResponse.From(outcome.Request!)),
            CreateRequestResult.AlreadyOpen => Conflict(new { error = "Você já tem um pedido deste tipo em análise." }),
            CreateRequestResult.InactiveAccount => Unauthorized(),
            _ => BadRequest(new { error = "Tipo de pedido inválido." })
        };
    }

    /// <summary>Cópia dos dados em JSON. Gerada na hora, sem cache, e registrada na auditoria.</summary>
    [HttpGet("{id:guid}/export")]
    public async Task<IActionResult> Export(Guid id, CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId) return Unauthorized();

        var outcome = await requests.ExportAsync(userId, id, ct);
        switch (outcome.Result)
        {
            case ExportResult.NotFound:
                return NotFound();
            case ExportResult.NotReady:
                return Conflict(new { error = "A cópia ainda não foi liberada pela clínica." });
            case ExportResult.Expired:
                return StatusCode(StatusCodes.Status410Gone, new { error = "O prazo para baixar esta cópia acabou. Faça um novo pedido." });
        }

        Response.Headers.CacheControl = "no-store";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(outcome.Data, ExportJson);
        return File(bytes, "application/json", $"meus-dados-telemed-{DateTime.UtcNow:yyyy-MM-dd}.json");
    }
}

/// <summary>Pedidos do titular da clínica do admin logado (decisão 7: o admin responde em até 15 dias).</summary>
[ApiController]
[Route("api/admin/privacy-requests")]
[Authorize(Roles = Roles.Admin, Policy = SecurityPolicies.ClinicalAccess)]
public class AdminPrivacyController(IDataSubjectRequestService requests, AccountEmails emails, ICurrentUser currentUser) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? status, CancellationToken ct)
    {
        if (status is not (null or DataSubjectRequestStatuses.Open or DataSubjectRequestStatuses.Completed or DataSubjectRequestStatuses.Refused))
        {
            return BadRequest(new { error = "Use open, completed ou refused." });
        }

        return Ok((await requests.ListForClinicAsync(status, ct)).Select(AdminDataRequestResponse.From));
    }

    /// <summary>Atende: libera a cópia por 7 dias ou anonimiza a conta, conforme o tipo.</summary>
    [HttpPost("{id:guid}/complete")]
    public async Task<IActionResult> Complete(Guid id, CancellationToken ct)
    {
        if (currentUser.UserId is not { } adminId) return Unauthorized();
        return await AnswerAsync(await requests.CompleteAsync(id, adminId, ct), ct);
    }

    [HttpPost("{id:guid}/refuse")]
    public async Task<IActionResult> Refuse(Guid id, RefuseDataRequest req, CancellationToken ct)
    {
        if (currentUser.UserId is not { } adminId) return Unauthorized();
        return await AnswerAsync(await requests.RefuseAsync(id, adminId, req.Reason, ct), ct);
    }

    private async Task<IActionResult> AnswerAsync(ResolveOutcome outcome, CancellationToken ct)
    {
        switch (outcome.Result)
        {
            case ResolveResult.NotFound:
                return NotFound();
            case ResolveResult.NotOpen:
                return Conflict(new { error = "Este pedido já foi respondido." });
            case ResolveResult.CopyStillOpen:
                return Conflict(new { error = "Atenda antes o pedido de cópia: depois da exclusão a pessoa não consegue mais baixar o arquivo." });
        }

        // Depois de gravar: uma falha no envio não desfaz a resposta.
        if (outcome.NotifyEmail is not null)
        {
            await emails.SendDataRequestAnsweredAsync(outcome.NotifyEmail, outcome.Type!, outcome.Status!, ct);
        }

        return Ok(new { status = outcome.Status });
    }
}
