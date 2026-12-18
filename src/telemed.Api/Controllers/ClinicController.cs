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

    /// <summary>Regras de pagamento e credenciais do Mercado Pago (spec pagamentos). As credenciais nunca voltam.</summary>
    [Authorize(Roles = Roles.Admin)]
    [HttpGet("payment-settings")]
    public async Task<IActionResult> GetPaymentSettings(CancellationToken ct) =>
        await clinics.GetPaymentSettingsAsync(ct) is { } s ? Ok(PaymentSettingsResponse.From(s)) : NotFound();

    [Authorize(Roles = Roles.Admin)]
    [HttpPut("payment-settings")]
    public async Task<IActionResult> UpdatePaymentSettings(UpdatePaymentSettingsRequest req, CancellationToken ct) =>
        await clinics.UpdatePaymentSettingsAsync(
                new PaymentSettingsData(req.RequireTelehealthPrepayment, req.AccessToken, req.WebhookSecret, req.RemoveCredentials), ct) switch
            {
                UpdatePaymentSettingsResult.Updated => Ok(PaymentSettingsResponse.From((await clinics.GetPaymentSettingsAsync(ct))!)),
                UpdatePaymentSettingsResult.NotFound => NotFound(),
                UpdatePaymentSettingsResult.Invalid => BadRequest(new { error = "Informe o access token e a chave secreta do webhook juntos, sem espaços." }),
                UpdatePaymentSettingsResult.InvalidToken => BadRequest(new { error = "O Mercado Pago recusou este access token. Confira se copiou o de produção da conta da clínica.", field = "accessToken" }),
                UpdatePaymentSettingsResult.GatewayUnavailable => StatusCode(StatusCodes.Status503ServiceUnavailable,
                    new { error = "O pagamento online não está configurado neste servidor. Fale com quem opera o Telemed." }),
                _ => StatusCode(StatusCodes.Status502BadGateway, new { error = "Não foi possível falar com o Mercado Pago agora. Tente de novo em instantes." })
            };
}
