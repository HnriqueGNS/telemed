using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using telemed.Api.Contracts;
using telemed.Application.Abstractions;
using telemed.Application.Auditing;
using telemed.Application.Consents;
using telemed.Infrastructure.Identity;

namespace telemed.Api.Controllers;

/// <summary>Administração da clínica do admin logado: termos e trilha de auditoria.</summary>
[ApiController]
[Route("api/admin")]
[Authorize(Roles = Roles.Admin, Policy = SecurityPolicies.ClinicalAccess)]
public class AdminController(IConsentService consents, IAuditLog audit, ICurrentUser currentUser) : ControllerBase
{
    [HttpGet("terms")]
    public async Task<IActionResult> ListTerms(CancellationToken ct) =>
        Ok((await consents.ListTermsAsync(ct)).Select(TermsResponse.From));

    /// <summary>Publica uma nova versão, que passa a valer na hora. Pacientes com versão anterior ficam "outdated".</summary>
    [HttpPost("terms")]
    public async Task<IActionResult> PublishTerms(PublishTermsRequest req, CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId) return Unauthorized();

        var changes = (req.Changes ?? []).Where(c => !string.IsNullOrWhiteSpace(c)).ToList();
        if (changes.Any(c => c.Length > 300 || c.Contains('\n')))
        {
            return BadRequest(new { error = "Cada item do resumo deve ter uma linha e até 300 caracteres." });
        }

        if (await consents.PublishTermsAsync(req.Version, req.Content, changes, userId, ct) == PublishResult.VersionExists)
        {
            return Conflict(new { error = "Esta versão já foi publicada." });
        }

        return StatusCode(StatusCodes.Status201Created, new { version = req.Version.Trim() });
    }

    [HttpGet("audit")]
    public async Task<IActionResult> Audit([FromQuery] int limit = 50, CancellationToken ct = default) =>
        Ok((await audit.ListAsync(limit, ct)).Select(AuditEntryResponse.From));
}
