using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using telemed.Application.Payments;

namespace telemed.Infrastructure.Payments;

public static class PaymentServiceCollectionExtensions
{
    /// <summary>
    /// Escolhe o gateway por Payments:Provider. Sem provedor: em Development e nos testes, o de teste; fora deles,
    /// o pagamento online fica indisponível e só a baixa manual funciona.
    /// </summary>
    public static IServiceCollection AddTelemedPayments(this IServiceCollection services, IConfiguration config, IHostEnvironment env)
    {
        services.Configure<PaymentOptions>(config.GetSection(PaymentOptions.Section));
        services.AddHttpClient<MercadoPagoGateway>(c => c.Timeout = TimeSpan.FromSeconds(20));
        services.AddSingleton<DevPaymentGateway>();
        services.AddScoped<IPaymentGateway>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<PaymentOptions>>().Value;
            var devAllowed = env.IsDevelopment() || env.IsEnvironment("Testing");
            var provider = string.IsNullOrWhiteSpace(options.Provider) && devAllowed ? PaymentOptions.DevProvider : options.Provider;
            return provider switch
            {
                PaymentOptions.DevProvider when devAllowed => sp.GetRequiredService<DevPaymentGateway>(),
                PaymentOptions.DevProvider => throw new InvalidOperationException("Payments:Provider \"Dev\" só é aceito em Development."),
                PaymentOptions.MercadoPagoProvider => ValidUrl(options.MercadoPago.BaseUrl, devAllowed)
                    ? sp.GetRequiredService<MercadoPagoGateway>()
                    : throw new InvalidOperationException("Payments:MercadoPago:BaseUrl precisa ser uma URL https."),
                null or "" => new UnavailableGateway(),
                _ => throw new InvalidOperationException($"Provedor de pagamento desconhecido: {provider}.")
            };
        });
        services.AddScoped<IPaymentService, PaymentService>();
        return services;
    }

    private static bool ValidUrl(string? value, bool allowHttp) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || (allowHttp && uri.Scheme == Uri.UriSchemeHttp));

    /// <summary>Sem gateway: só a baixa manual.</summary>
    private sealed class UnavailableGateway : IPaymentGateway
    {
        private static PaymentGatewayException Off() => new("Pagamento online não configurado.");

        public string Name => "none";
        public bool IsAvailable => false;
        public bool IsTest => false;
        public bool CanCharge(GatewayAccount account) => false;
        public Task<string> CreateCheckoutAsync(GatewayAccount account, CheckoutRequest request, CancellationToken ct = default) => throw Off();
        public Task<GatewayPayment?> GetPaymentAsync(GatewayAccount account, string paymentId, CancellationToken ct = default) => throw Off();
        public Task<IReadOnlyList<GatewayPayment>> FindByReferenceAsync(GatewayAccount account, string externalReference, CancellationToken ct = default) =>
            throw Off();
        public Task RefundAsync(GatewayAccount account, string paymentId, string idempotencyKey, CancellationToken ct = default) => throw Off();
        public bool VerifyNotification(GatewayAccount account, GatewayNotification notification) => false;
        public Task<bool> ValidateAccessTokenAsync(string accessToken, CancellationToken ct = default) => throw Off();
    }
}
