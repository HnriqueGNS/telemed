using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using telemed.Application.Payments;

namespace telemed.Infrastructure.Payments;

/// <summary>
/// Mercado Pago Checkout Pro, com a conta de cada clínica (spec pagamentos, decisões 4 e 7). Erros viram
/// PaymentGatewayException sem o corpo da resposta, que pode trazer dados do pagador.
/// Precisa ser homologado com uma conta real (spec pagamentos, pendências).
/// </summary>
public sealed partial class MercadoPagoGateway(HttpClient http, IOptions<PaymentOptions> options) : IPaymentGateway
{
    public const string ProviderName = "mercadopago";

    private string BaseUrl => options.Value.MercadoPago.BaseUrl.TrimEnd('/');

    public string Name => ProviderName;
    public bool IsAvailable => true;
    public bool IsTest => false;

    public bool CanCharge(GatewayAccount account) =>
        !string.IsNullOrWhiteSpace(account.AccessToken) && !string.IsNullOrWhiteSpace(account.WebhookSecret);

    public async Task<string> CreateCheckoutAsync(GatewayAccount account, CheckoutRequest request, CancellationToken ct = default)
    {
        var body = new
        {
            items = new[]
            {
                new
                {
                    id = "consulta",
                    title = request.Title,
                    quantity = 1,
                    currency_id = "BRL",
                    unit_price = request.AmountCents / 100m
                }
            },
            external_reference = request.ExternalReference,
            notification_url = request.NotificationUrl,
            back_urls = new { success = request.SuccessUrl, pending = request.PendingUrl, failure = request.FailureUrl },
            auto_return = "approved"
        };
        using var doc = await SendAsync(account, HttpMethod.Post, "/checkout/preferences", JsonContent.Create(body), null, ct);
        return doc?.RootElement.TryGetProperty("init_point", out var url) == true && url.GetString() is { Length: > 0 } link
            ? link
            : throw new PaymentGatewayException("O Mercado Pago não devolveu o endereço do checkout.");
    }

    public async Task<GatewayPayment?> GetPaymentAsync(GatewayAccount account, string paymentId, CancellationToken ct = default)
    {
        if (!IdPattern().IsMatch(paymentId)) return null;
        using var doc = await SendAsync(account, HttpMethod.Get, $"/v1/payments/{paymentId}", null, null, ct);
        return doc is null ? null : Parse(doc.RootElement);
    }

    public async Task<IReadOnlyList<GatewayPayment>> FindByReferenceAsync(GatewayAccount account, string externalReference, CancellationToken ct = default)
    {
        var path = $"/v1/payments/search?sort=date_created&criteria=desc&external_reference={Uri.EscapeDataString(externalReference)}";
        using var doc = await SendAsync(account, HttpMethod.Get, path, null, null, ct);
        if (doc is null || !doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array) return [];
        return results.EnumerateArray().Select(Parse).OfType<GatewayPayment>().ToList();
    }

    public async Task RefundAsync(GatewayAccount account, string paymentId, string idempotencyKey, CancellationToken ct = default)
    {
        if (!IdPattern().IsMatch(paymentId)) throw new PaymentGatewayException("Pagamento inválido para o estorno.");
        using var _ = await SendAsync(account, HttpMethod.Post, $"/v1/payments/{paymentId}/refunds", JsonContent.Create(new { }), idempotencyKey, ct)
                      ?? throw new PaymentGatewayException("O Mercado Pago não achou o pagamento para o estorno.");
    }

    /// <summary>
    /// x-signature "ts=…,v1=…": HMAC-SHA256 (chave secreta da clínica) de "id:{data.id};request-id:{x-request-id};ts:{ts};",
    /// sem as partes que não vieram. O id alfanumérico vai em minúsculas.
    /// </summary>
    public bool VerifyNotification(GatewayAccount account, GatewayNotification notification)
    {
        if (string.IsNullOrWhiteSpace(account.WebhookSecret) || string.IsNullOrWhiteSpace(notification.Signature)) return false;

        string? ts = null, v1 = null;
        foreach (var part in notification.Signature.Split(','))
        {
            var kv = part.Split('=', 2, StringSplitOptions.TrimEntries);
            if (kv.Length != 2) continue;
            if (kv[0] == "ts") ts = kv[1];
            else if (kv[0] == "v1") v1 = kv[1];
        }

        if (ts is null || v1 is null || v1.Length != 64) return false;

        var manifest = new StringBuilder();
        if (!string.IsNullOrEmpty(notification.DataId)) manifest.Append("id:").Append(notification.DataId.ToLowerInvariant()).Append(';');
        if (!string.IsNullOrEmpty(notification.RequestId)) manifest.Append("request-id:").Append(notification.RequestId).Append(';');
        manifest.Append("ts:").Append(ts).Append(';');

        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(account.WebhookSecret), Encoding.UTF8.GetBytes(manifest.ToString()));
        byte[] received;
        try
        {
            received = Convert.FromHexString(v1);
        }
        catch (FormatException)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(expected, received);
    }

    public async Task<bool> ValidateAccessTokenAsync(string accessToken, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/users/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await SendRawAsync(request, ct);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.BadRequest) return false;
        if (!response.IsSuccessStatusCode) throw new PaymentGatewayException($"O Mercado Pago respondeu {(int)response.StatusCode}.");
        return true;
    }

    private async Task<JsonDocument?> SendAsync(GatewayAccount account, HttpMethod method, string path, HttpContent? content, string? idempotencyKey,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(account.AccessToken)) throw new PaymentGatewayException("A clínica não configurou o Mercado Pago.");

        using var request = new HttpRequestMessage(method, BaseUrl + path) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", account.AccessToken);
        if (idempotencyKey is not null) request.Headers.Add("X-Idempotency-Key", idempotencyKey);

        using var response = await SendRawAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (!response.IsSuccessStatusCode) throw new PaymentGatewayException($"O Mercado Pago respondeu {(int)response.StatusCode}.");

        try
        {
            return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        }
        catch (JsonException e)
        {
            throw new PaymentGatewayException("Resposta inválida do Mercado Pago.", e);
        }
    }

    private async Task<HttpResponseMessage> SendRawAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            return await http.SendAsync(request, ct);
        }
        catch (HttpRequestException e)
        {
            throw new PaymentGatewayException("Sem resposta do Mercado Pago.", e);
        }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new PaymentGatewayException("O Mercado Pago demorou para responder.", e);
        }
    }

    private static GatewayPayment? Parse(JsonElement p)
    {
        if (!p.TryGetProperty("id", out var idElement) || !p.TryGetProperty("status", out var status)) return null;
        var id = idElement.ValueKind == JsonValueKind.Number ? idElement.GetRawText() : idElement.GetString();
        if (string.IsNullOrEmpty(id)) return null;

        var amount = p.TryGetProperty("transaction_amount", out var a) && a.ValueKind == JsonValueKind.Number ? a.GetDecimal() : 0m;
        var reference = p.TryGetProperty("external_reference", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
        var currency = p.TryGetProperty("currency_id", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
        return new GatewayPayment(id, status.GetString() ?? "", reference, (int)Math.Round(amount * 100m, MidpointRounding.AwayFromZero),
            currency ?? "");
    }

    [GeneratedRegex("^[0-9A-Za-z-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();
}
