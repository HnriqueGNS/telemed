namespace telemed.Application.Payments;

/// <summary>
/// Gateway de pagamento online (spec pagamentos). O checkout acontece na página do gateway: o Telemed nunca recebe
/// dado de cartão. A situação de um pagamento é sempre lida na API do gateway, nunca no aviso nem no navegador.
/// </summary>
public interface IPaymentGateway
{
    /// <summary>Nome gravado na cobrança ("mercadopago" ou "dev").</summary>
    string Name { get; }

    /// <summary>Falso quando Payments:Provider não está configurado: só a baixa manual funciona.</summary>
    bool IsAvailable { get; }

    bool IsTest { get; }

    /// <summary>A clínica pode receber online (o gateway de teste aceita qualquer clínica).</summary>
    bool CanCharge(GatewayAccount account);

    /// <summary>Cria o checkout e devolve o endereço para onde o paciente vai.</summary>
    Task<string> CreateCheckoutAsync(GatewayAccount account, CheckoutRequest request, CancellationToken ct = default);

    /// <summary>Pagamento pelo id do gateway; null se não existe.</summary>
    Task<GatewayPayment?> GetPaymentAsync(GatewayAccount account, string paymentId, CancellationToken ct = default);

    /// <summary>Pagamentos com a referência externa, do mais novo para o mais antigo.</summary>
    Task<IReadOnlyList<GatewayPayment>> FindByReferenceAsync(GatewayAccount account, string externalReference, CancellationToken ct = default);

    /// <summary>Estorno total. Mesma chave de idempotência, mesmo estorno.</summary>
    Task RefundAsync(GatewayAccount account, string paymentId, string idempotencyKey, CancellationToken ct = default);

    /// <summary>Confere a assinatura do aviso com a chave da clínica.</summary>
    bool VerifyNotification(GatewayAccount account, GatewayNotification notification);

    /// <summary>Testa o access token antes de gravar.</summary>
    Task<bool> ValidateAccessTokenAsync(string accessToken, CancellationToken ct = default);
}

/// <summary>Credenciais da conta da clínica, já decifradas. Nunca vão para log nem resposta.</summary>
public sealed record GatewayAccount(Guid ClinicId, string? AccessToken, string? WebhookSecret)
{
    public override string ToString() => $"GatewayAccount({ClinicId})";
}

/// <param name="Title">Só "Consulta" e o nome da clínica: nada de saúde vai para o gateway.</param>
public sealed record CheckoutRequest(
    string ExternalReference,
    string Title,
    int AmountCents,
    string SuccessUrl,
    string PendingUrl,
    string FailureUrl,
    string NotificationUrl);

/// <param name="Status">Situação no gateway: approved, pending, in_process, rejected, cancelled, refunded, charged_back…</param>
public sealed record GatewayPayment(string Id, string Status, string? ExternalReference, int AmountCents, string Currency);

/// <summary>Aviso recebido: o id e o tipo vêm da URL; a assinatura e o id da requisição, dos cabeçalhos.</summary>
public sealed record GatewayNotification(string? DataId, string? Type, string? Signature, string? RequestId);

public sealed class PaymentGatewayException(string message, Exception? inner = null) : Exception(message, inner);

public static class GatewayStatuses
{
    public const string Approved = "approved";
    public const string Refunded = "refunded";
    public const string ChargedBack = "charged_back";
}
