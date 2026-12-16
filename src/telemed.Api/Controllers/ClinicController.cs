using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using telemed.Api.Contracts;
using telemed.Application.Clinics;
using telemed.Infrastructure.Identity;

namespace telemed.Api.Controllers;

/// <summary>Dados da clínica da sessão (Etapa 3). A equipe consulta; só o admin altera.</summary>
[ApiController]
[Route("api/clinic")]
[Authorize(Roles = Roles.Reception + "," + Roles.Admin + "," + Roles.Doctor, Policy = SecurityPolicies.ClinicalAccess)]
public class ClinicController(IClinicService clinics) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var clinic = await clinics.GetAsync(ct);
        return clinic is null ? NotFound() : Ok(ClinicResponse.From(clinic));
    }

    [Authorize(Roles = Roles.Admin)]
    [HttpPut]
    public async Task<IActionResult> Update(UpdateClinicRequest req, CancellationToken ct) =>
        await clinics.UpdateAsync(new ClinicData(req.Name, req.Cnpj, req.Address), ct) switch
        {
            UpdateClinicResult.Updated => Ok(ClinicResponse.From((await clinics.GetAsync(ct))!)),
            UpdateClinicResult.NotFound => NotFound(),
            UpdateClinicResult.InvalidName => BadRequest(new { error = "Informe o nome da clínica.", field = "name" }),
            UpdateClinicResult.InvalidCnpj => BadRequest(new { error = "CNPJ inválido.", field = "cnpj" }),
            _ => BadRequest(new { error = "Endereço muito curto.", field = "address" })
        };
}
