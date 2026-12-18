using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using telemed.Api.Contracts;
using telemed.Application.Abstractions;
using telemed.Application.Payments;
using telemed.Infrastructure.Identity;
using telemed.Infrastructure.Payments;

namespace telemed.Api.Controllers;

/// <summary>Cobrança da consulta para a equipe (spec pagamentos). O médico só vê as dele, sem ações.</summary>
[ApiController]
[Route("api/appointments/{appointmentId:guid}/payment")]
[Authorize(Roles = AgendaRoles.Staff, Policy = SecurityPolicies.ClinicalAccess)]
public class AppointmentPaymentController(IPaymentService payments, ICurrentUser currentUser) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(Guid appointmentId, CancellationToken ct)
    {
        var onlyDoctor = User.IsInRole(Roles.Reception) || User.IsInRole(Roles.Admin) ? null : currentUser.UserId;
        var payment = await payments.GetForAppointmentAsync(appointmentId, onlyDoctor, ct);
        return payment is null ? NoContent() : Ok(PaymentResponse.From(payment));
    }
}

/// <summary>Baixa manual, desconto, isenção e devolução: recepção e admin.</summary>
[ApiController]
[Route("api/payments")]
[Authorize(Roles = AgendaRoles.Editors, Policy = SecurityPolicies.ClinicalAccess)]
public class PaymentsController(IPaymentService payments) : ControllerBase
{
    [HttpPost("{id:guid}/manual")]
    public async Task<IActionResult> Manual(Guid id, ManualPaymentRequest req, CancellationToken ct) =>
        PaymentErrors.ToResult(this, await payments.RegisterManualAsync(id, req.Method, ct), "Escolha a forma do pagamento.");

    [HttpPost("{id:guid}/discount")]
    public async Task<IActionResult> Discount(Guid id, DiscountRequest req, CancellationToken ct) =>
        PaymentErrors.ToResult(this, await payments.DiscountAsync(id, req.AmountCents, req.Reason, ct),
            "Informe um valor menor que o atual e de pelo menos R$ 1,00, e o motivo.");

    [HttpPost("{id:guid}/waive")]
    public async Task<IActionResult> Waive(Guid id, WaiveRequest req, CancellationToken ct) =>
        PaymentErrors.ToResult(this, await payments.WaiveAsync(id, req.Reason, ct), "Informe o motivo da isenção.");

    [HttpPost("{id:guid}/refund")]
    public async Task<IActionResult> Refund(Guid id, CancellationToken ct) =>
        PaymentErrors.ToResult(this, await payments.RefundAsync(id, ct), "");
}

/// <summary>Cobrança da própria consulta, para o paciente.</summary>
[ApiController]
[Route("api/my/appointments/{appointmentId:guid}/payment")]
[Authorize(Roles = Roles.Patient)]
public class MyPaymentController(IPaymentService payments) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(Guid appointmentId, CancellationToken ct)
    {
        var payment = await payments.GetMineAsync(appointmentId, ct);
        return payment is null ? NoContent() : Ok(PaymentResponse.From(payment));
    }

    [HttpPost("checkout")]
    public async Task<IActionResult> Checkout(Guid appointmentId, CancellationToken ct)
    {
        var result = await payments.CheckoutAsync(appointmentId, ct);
        return result.Error switch
        {
            PaymentError.None => Ok(new CheckoutResponse(result.CheckoutUrl!)),
            PaymentError.NotFound => NotFound(),
            PaymentError.NotAllowed => Conflict(new { error = "Esta consulta não tem valor a pagar." }),
            PaymentError.Unavailable => Conflict(new { error = "A clínica não recebe pagamentos online. Pague na recepção." }),
            _ => StatusCode(StatusCodes.Status502BadGateway,
                new { error = "Não foi possível abrir o pagamento agora. Tente de novo em instantes." })
        };
    }
}

/// <summary>Avisos do gateway e o checkout de teste.</summary>
[ApiController]
[Route("api/payments")]
public class PaymentGatewayController(IPaymentService payments, IPaymentGateway gateway, ILogger<PaymentGatewayController> logger) : ControllerBase
{
    /// <summary>
    /// Aviso do Mercado Pago para a conta da clínica. A assinatura é conferida com a chave da clínica e a situação
    /// é lida na API do Mercado Pago. Falha do gateway responde 500, para o Mercado Pago tentar de novo.
    /// </summary>
    [AllowAnonymous]
    [HttpPost("webhooks/mercadopago/{clinicId:guid}")]
    public async Task<IActionResult> MercadoPago(Guid clinicId, [FromQuery(Name = "data.id")] string? dataId, [FromQuery] string? type,
        CancellationToken ct)
    {
        var notification = new GatewayNotification(dataId, type, Request.Headers["x-signature"].FirstOrDefault(),
            Request.Headers["x-request-id"].FirstOrDefault());
        try
        {
            return await payments.HandleNotificationAsync(clinicId, notification, ct) ? Ok() : Unauthorized();
        }
        catch (PaymentGatewayException e)
        {
            logger.LogWarning("Aviso do gateway para a clínica {ClinicId} falhou: {Reason}", clinicId, e.Message);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>Só com o gateway de teste: aprova o checkout e volta para a tela do paciente.</summary>
    [Authorize(Roles = Roles.Patient)]
    [HttpGet("dev-checkout")]
    public async Task<IActionResult> DevCheckout([FromQuery] Guid checkout, CancellationToken ct)
    {
        if (gateway is not DevPaymentGateway dev || dev.Complete(checkout) is not { } done || !Guid.TryParse(done.Reference, out var paymentId))
        {
            return NotFound();
        }

        await payments.SyncAsync(paymentId, ct);
        return LocalRedirect(Url.IsLocalUrl(done.Back) ? done.Back : "/consultas");
    }
}

internal static class PaymentErrors
{
    public static IActionResult ToResult(ControllerBase c, PaymentResult r, string invalidMessage) => r.Error switch
    {
        PaymentError.None => c.Ok(PaymentResponse.From(r.Payment!)),
        PaymentError.NotFound => c.NotFound(),
        PaymentError.Invalid => c.BadRequest(new { error = invalidMessage }),
        PaymentError.NotAllowed => c.Conflict(new { error = "A cobrança não está mais nesta situação. Atualize a tela." }),
        PaymentError.GatewayFailed => c.StatusCode(StatusCodes.Status502BadGateway,
            new { error = "O Mercado Pago não confirmou o estorno. Tente de novo em instantes ou faça pelo painel do Mercado Pago." }),
        _ => c.Conflict(new { error = "A cobrança foi alterada ao mesmo tempo. Atualize a tela e tente de novo." })
    };
}
