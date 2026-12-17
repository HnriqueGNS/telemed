using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;
using telemed.Api.Configuration;
using telemed.Api.Contracts;
using telemed.Api.Services;
using telemed.Application.Documents;
using telemed.Infrastructure.Documents;
using telemed.Infrastructure.Identity;

namespace telemed.Api.Controllers;

/// <summary>Documentos da consulta (spec documentos): só o médico dela emite.</summary>
[ApiController]
[Route("api/appointments/{appointmentId:guid}/documents")]
[Authorize(Roles = Roles.Doctor, Policy = SecurityPolicies.ClinicalAccess)]
public class AppointmentDocumentsController(IMedicalDocumentService documents) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(Guid appointmentId, CancellationToken ct) =>
        DocumentErrors.ToResult(this, await documents.ListForAppointmentAsync(appointmentId, ct), l => l.Select(DocumentResponse.From).ToList());

    [HttpPost]
    public async Task<IActionResult> Create(Guid appointmentId, CreateDocumentRequest req, CancellationToken ct)
    {
        var result = await documents.CreateAsync(appointmentId, req.ToData(), ct);
        return result.Error == DocError.None
            ? StatusCode(StatusCodes.Status201Created, SignatureStartResponse.From(result.Value!))
            : DocumentErrors.ToResult(this, result, SignatureStartResponse.From);
    }
}

[ApiController]
[Route("api/documents")]
[Authorize(Roles = Roles.Doctor, Policy = SecurityPolicies.ClinicalAccess)]
public class DocumentsController(IMedicalDocumentService documents, IDocumentSigner signer, UserManager<ApplicationUser> users, AccountEmails emails, ILogger<DocumentsController> logger)
    : ControllerBase
{
    /// <summary>Nova ida ao PSC para um documento que aguarda assinatura.</summary>
    [HttpPost("{id:guid}/sign")]
    public async Task<IActionResult> Sign(Guid id, CancellationToken ct) =>
        DocumentErrors.ToResult(this, await documents.StartSignatureAsync(id, ct), SignatureStartResponse.From);

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Discard(Guid id, CancellationToken ct)
    {
        var error = await documents.DiscardAsync(id, ct);
        return error == DocError.None ? NoContent() : DocumentErrors.ToResult(this, new DocResult<object>(error), x => x);
    }

    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, CancelDocumentRequest req, CancellationToken ct) =>
        DocumentErrors.ToResult(this, await documents.CancelAsync(id, req.Reason, ct), DocumentResponse.From);

    [HttpGet("{id:guid}/pdf")]
    public async Task<IActionResult> Pdf(Guid id, CancellationToken ct) => DocumentErrors.Pdf(this, await documents.GetPdfAsync(id, ct));

    /// <summary>
    /// Volta do PSC (redirect_uri). Assina e manda o médico de volta ao prontuário, na consulta. O endereço de volta é
    /// relativo: a chamada chega pelo mesmo domínio do front (Caddy ou proxy do Vite).
    /// </summary>
    [HttpGet("signature/callback")]
    public async Task<IActionResult> Callback([FromQuery] string? code, [FromQuery] string? state, [FromQuery] string? error, CancellationToken ct)
    {
        SignatureOutcome outcome;
        try
        {
            outcome = await documents.CompleteSignatureAsync(code, state, error, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError(e, "Falha inesperada ao concluir a assinatura de um documento.");
            outcome = new SignatureOutcome(false, null, null, null, null);
        }

        if (outcome.Success && outcome.PatientUserId is { } patientUserId && await users.FindByIdAsync(patientUserId.ToString()) is { Email: not null } patient)
        {
            await emails.SendDocumentAvailableAsync(patient.Email, ct);
        }

        if (outcome.PatientId is not { } patientId) return LocalRedirect("/painel?assinatura=falhou");
        var target = QueryHelpers.AddQueryString($"/prontuario/{patientId}", new Dictionary<string, string?>
        {
            ["consulta"] = outcome.AppointmentId.ToString(),
            ["documento"] = outcome.DocumentId.ToString(),
            ["assinatura"] = outcome.Success ? "ok" : "falhou"
        });
        return LocalRedirect(target);
    }

    /// <summary>Só com o assinador de desenvolvimento: faz o papel da página do PSC e volta autorizando.</summary>
    [HttpGet("signature/dev-authorize")]
    public IActionResult DevAuthorize([FromQuery] string? state, [FromQuery(Name = "code_challenge")] string? challenge)
    {
        if (signer is not DevDocumentSigner || string.IsNullOrEmpty(state) || string.IsNullOrEmpty(challenge)) return NotFound();
        return LocalRedirect(QueryHelpers.AddQueryString("/api/documents/signature/callback", new Dictionary<string, string?>
        {
            ["code"] = DevDocumentSigner.CodePrefix + challenge,
            ["state"] = state
        }));
    }
}

/// <summary>Documentos assinados do paciente, no prontuário: médicos com vínculo.</summary>
[ApiController]
[Route("api/patients/{patientId:guid}/documents")]
[Authorize(Roles = Roles.Doctor, Policy = SecurityPolicies.ClinicalAccess)]
public class PatientDocumentsController(IMedicalDocumentService documents) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(Guid patientId, CancellationToken ct) =>
        DocumentErrors.ToResult(this, await documents.ListForPatientAsync(patientId, ct), l => l.Select(DocumentResponse.From).ToList());
}

/// <summary>Os documentos do próprio paciente.</summary>
[ApiController]
[Route("api/my/documents")]
[Authorize(Roles = Roles.Patient)]
public class MyDocumentsController(IMedicalDocumentService documents) : ControllerBase
{
    [HttpGet]
    public async Task<IEnumerable<MyDocumentResponse>> List(CancellationToken ct) => (await documents.ListMineAsync(ct)).Select(MyDocumentResponse.From);

    [HttpGet("{id:guid}/pdf")]
    public async Task<IActionResult> Pdf(Guid id, CancellationToken ct) => DocumentErrors.Pdf(this, await documents.GetPdfAsync(id, ct));
}

/// <summary>Verificação pública pelo código impresso no documento: sem paciente nem conteúdo.</summary>
[ApiController]
[Route("api/public/documents")]
[AllowAnonymous]
[EnableRateLimiting(RateLimitPolicies.PublicVerification)]
public class PublicDocumentsController(IMedicalDocumentService documents) : ControllerBase
{
    [HttpGet("{code}")]
    public async Task<IActionResult> Verify(string code, CancellationToken ct)
    {
        var result = await documents.VerifyAsync(code, ct);
        Response.Headers.CacheControl = "no-store";
        return result is null ? NotFound(new { error = "Nenhum documento assinado com este código." }) : Ok(PublicDocumentResponse.From(result));
    }
}

internal static class DocumentErrors
{
    public static IActionResult ToResult<T, TResponse>(ControllerBase c, DocResult<T> result, Func<T, TResponse> map) => result.Error switch
    {
        DocError.None => c.Ok(map(result.Value!)),
        DocError.NotFound => c.NotFound(),
        DocError.Invalid => c.BadRequest(new { error = result.Message }),
        DocError.NotWritable => c.Conflict(new { error = "Documentos só nas consultas ativas ou realizadas, a partir de 15 minutos antes do início." }),
        DocError.NotPending => c.Conflict(new { error = "Este documento já foi assinado." }),
        DocError.NotSigned => c.Conflict(new { error = "Só documentos assinados podem ser cancelados." }),
        DocError.Conflict => c.Conflict(new { error = "O documento foi alterado ao mesmo tempo em outro lugar. Recarregue e tente de novo." }),
        DocError.Unavailable => c.StatusCode(StatusCodes.Status503ServiceUnavailable,
            new { error = "A assinatura digital ainda não foi configurada. Fale com o administrador da clínica." }),
        _ => c.StatusCode(StatusCodes.Status500InternalServerError)
    };

    /// <summary>PDF sem cache e baixado como anexo (o nome do arquivo não tem dado do paciente).</summary>
    public static IActionResult Pdf(ControllerBase c, DocResult<PdfFile> result)
    {
        if (result.Error != DocError.None) return c.NotFound();
        c.Response.Headers.CacheControl = "no-store";
        return c.File(result.Value!.Bytes, "application/pdf", result.Value.FileName);
    }
}
