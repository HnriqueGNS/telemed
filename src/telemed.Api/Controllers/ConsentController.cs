using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using telemed.Api.Contracts;
using telemed.Application.Abstractions;
using telemed.Application.Consents;
using telemed.Infrastructure.Identity;

namespace telemed.Api.Controllers;

/// <summary>Consentimento do próprio paciente (Privacidade e termos).</summary>
[ApiController]
[Route("api/consent")]
[Authorize(Roles = Roles.Patient)]
public class ConsentController(IConsentService consents, ICurrentUser currentUser) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId) return Unauthorized();
        return Ok(ConsentStatusResponse.From(await consents.GetStatusAsync(userId, ct)));
    }

    [HttpPost("accept")]
    public async Task<IActionResult> Accept(AcceptConsentRequest req, CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId) return Unauthorized();

        var result = await consents.AcceptAsync(userId, req.Version, ct);
        if (result == AcceptResult.NoTerms)
        {
            return Conflict(new { error = "A clínica ainda não publicou os termos." });
        }

        var status = await consents.GetStatusAsync(userId, ct);
        if (result == AcceptResult.VersionMismatch)
        {
            return Conflict(new
            {
                error = "Os termos foram atualizados. Leia e aceite a versão atual.",
                currentVersion = status.CurrentTerms?.Version
            });
        }

        return Ok(ConsentStatusResponse.From(status));
    }

    [HttpPost("revoke")]
    public async Task<IActionResult> Revoke(CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId) return Unauthorized();

        if (await consents.RevokeAsync(userId, ct) == RevokeResult.NothingToRevoke)
        {
            return Conflict(new { error = "Não há consentimento ativo para revogar." });
        }

        return Ok(ConsentStatusResponse.From(await consents.GetStatusAsync(userId, ct)));
    }
}

/// <summary>Termos vigentes de uma clínica, para a tela de cadastro pelo convite (sem login).</summary>
[ApiController]
[Route("api/clinics/{clinicId:guid}/terms")]
[AllowAnonymous]
public class ClinicTermsController(IConsentService consents) : ControllerBase
{
    [HttpGet("current")]
    public async Task<IActionResult> Current(Guid clinicId, CancellationToken ct)
    {
        var terms = await consents.GetCurrentTermsAsync(clinicId, ct);
        return terms is null ? NotFound() : Ok(TermsResponse.From(terms));
    }
}
