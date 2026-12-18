using System.Collections.Concurrent;
using telemed.Application.Payments;

namespace telemed.Infrastructure.Payments;

/// <summary>
/// Gateway de teste (só Development e Testing): o checkout é uma rota do próprio Telemed que aprova na hora.
/// Os pagamentos ficam em memória, com a mesma forma dos do Mercado Pago, para o resto do fluxo ser o mesmo.
/// </summary>
public sealed class DevPaymentGateway : IPaymentGateway
{
    public const string ProviderName = "dev";

    private readonly ConcurrentDictionary<string, GatewayPayment> _payments = new();
    private readonly ConcurrentDictionary<Guid, CheckoutRequest> _checkouts = new();
    private long _next = 1000;

    public string Name => ProviderName;
    public bool IsAvailable => true;
    public bool IsTest => true;
    public bool CanCharge(GatewayAccount account) => true;

    public Task<string> CreateCheckoutAsync(GatewayAccount account, CheckoutRequest request, CancellationToken ct = default)
    {
        var id = Guid.NewGuid();
        _checkouts[id] = request;
        return Task.FromResult($"/api/payments/dev-checkout?checkout={id}");
    }

    /// <summary>
    /// O "pagamento" do checkout de teste: aprova com o valor pedido e devolve a referência e o caminho de volta
    /// (sem a origem, para o redirecionamento ficar no próprio site). Null se o checkout não existe.
    /// </summary>
    public (string Reference, string Back)? Complete(Guid checkoutId)
    {
        if (!_checkouts.TryRemove(checkoutId, out var request)) return null;
        var payment = new GatewayPayment(Interlocked.Increment(ref _next).ToString(), GatewayStatuses.Approved, request.ExternalReference,
            request.AmountCents, "BRL");
        _payments[payment.Id] = payment;
        var back = Uri.TryCreate(request.SuccessUrl, UriKind.Absolute, out var uri) ? uri.PathAndQuery : "/consultas";
        return (request.ExternalReference, back);
    }

    public Task<GatewayPayment?> GetPaymentAsync(GatewayAccount account, string paymentId, CancellationToken ct = default) =>
        Task.FromResult(_payments.GetValueOrDefault(paymentId));

    public Task<IReadOnlyList<GatewayPayment>> FindByReferenceAsync(GatewayAccount account, string externalReference, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<GatewayPayment>>(_payments.Values
            .Where(p => p.ExternalReference == externalReference)
            .OrderByDescending(p => long.Parse(p.Id))
            .ToList());

    public Task RefundAsync(GatewayAccount account, string paymentId, string idempotencyKey, CancellationToken ct = default)
    {
        if (!_payments.TryGetValue(paymentId, out var payment)) throw new PaymentGatewayException("Pagamento de teste não encontrado.");
        _payments[paymentId] = payment with { Status = GatewayStatuses.Refunded };
        return Task.CompletedTask;
    }

    public bool VerifyNotification(GatewayAccount account, GatewayNotification notification) => false;

    public Task<bool> ValidateAccessTokenAsync(string accessToken, CancellationToken ct = default) => Task.FromResult(true);
}
