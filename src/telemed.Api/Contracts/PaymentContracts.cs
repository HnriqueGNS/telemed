using System.ComponentModel.DataAnnotations;
using telemed.Application.Clinics;
using telemed.Application.Payments;

namespace telemed.Api.Contracts;

public record ManualPaymentRequest([Required, StringLength(10)] string Method);

public record DiscountRequest(int AmountCents, [Required, StringLength(300)] string Reason);

public record WaiveRequest([Required, StringLength(300)] string Reason);

/// <summary>Cobrança da consulta. Reason só para a recepção e o admin.</summary>
public record PaymentResponse(
    Guid Id,
    Guid AppointmentId,
    int AmountCents,
    int OriginalAmountCents,
    string Status,
    string? Method,
    string? Reason,
    bool CanPayOnline,
    bool RefundFailed,
    bool TestGateway,
    DateTime CreatedAt,
    DateTime? PaidAt,
    DateTime? RefundedAt)
{
    public static PaymentResponse From(PaymentInfo p) => new(p.Id, p.AppointmentId, p.AmountCents, p.OriginalAmountCents, p.Status, p.Method,
        p.Reason, p.CanPayOnline, p.RefundFailed, p.TestGateway, AgendaJson.Utc(p.CreatedAt), Utc(p.PaidAt), Utc(p.RefundedAt));

    private static DateTime? Utc(DateTime? value) => value is { } v ? AgendaJson.Utc(v) : null;
}

public record CheckoutResponse(string CheckoutUrl);

/// <summary>
/// Regras de pagamento da clínica. AccessToken e WebhookSecret juntos trocam as credenciais; vazios mantêm as atuais.
/// </summary>
public record UpdatePaymentSettingsRequest(
    bool RequireTelehealthPrepayment,
    [StringLength(300)] string? AccessToken,
    [StringLength(300)] string? WebhookSecret,
    bool RemoveCredentials);

public record PaymentSettingsResponse(bool RequireTelehealthPrepayment, bool HasCredentials, bool OnlineAvailable, bool TestGateway, string WebhookUrl)
{
    public static PaymentSettingsResponse From(PaymentSettings s) =>
        new(s.RequireTelehealthPrepayment, s.HasCredentials, s.OnlineAvailable, s.TestGateway, s.WebhookUrl);
}
