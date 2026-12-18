using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using telemed.Application.Payments;
using telemed.Infrastructure.Payments;

namespace telemed.Infrastructure.Tests;

/// <summary>Cliente do Mercado Pago: assinatura dos avisos e erros sem o corpo da resposta.</summary>
public sealed class MercadoPagoGatewayTests
{
    private static readonly GatewayAccount Conta = new(Guid.NewGuid(), "TEST-token-de-teste", "segredo-de-teste");

    private sealed class Falso(HttpStatusCode status, string corpo) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(corpo) });
    }

    private static MercadoPagoGateway Gateway(HttpStatusCode status = HttpStatusCode.OK, string corpo = "{}") =>
        new(new HttpClient(new Falso(status, corpo)), Options.Create(new PaymentOptions { MercadoPago = new MercadoPagoOptions { BaseUrl = "https://mp.exemplo.test" } }));

    private static string Assinatura(string manifesto, string segredo = "segredo-de-teste") =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(segredo), Encoding.UTF8.GetBytes(manifesto)));

    [Fact]
    public void Confere_a_assinatura_do_aviso()
    {
        var gateway = Gateway();
        var v1 = Assinatura("id:abc123;request-id:req-1;ts:1700000000;");

        // O id alfanumérico entra em minúsculas no manifesto.
        Assert.True(gateway.VerifyNotification(Conta, new GatewayNotification("ABC123", "payment", $"ts=1700000000,v1={v1}", "req-1")));
        Assert.False(gateway.VerifyNotification(Conta, new GatewayNotification("abc124", "payment", $"ts=1700000000,v1={v1}", "req-1")));
        Assert.False(gateway.VerifyNotification(Conta, new GatewayNotification("abc123", "payment", $"ts=1700000001,v1={v1}", "req-1")));
        Assert.False(gateway.VerifyNotification(Conta, new GatewayNotification("abc123", "payment", $"v1={v1}", "req-1")));
        Assert.False(gateway.VerifyNotification(Conta, new GatewayNotification("abc123", "payment", "ts=1700000000,v1=zz", "req-1")));
        Assert.False(gateway.VerifyNotification(Conta, new GatewayNotification("abc123", "payment", null, "req-1")));
        Assert.False(gateway.VerifyNotification(Conta with { WebhookSecret = null }, new GatewayNotification("abc123", "payment", $"ts=1700000000,v1={v1}", "req-1")));

        // Sem x-request-id, a parte sai do manifesto.
        var semRequest = Assinatura("id:42;ts:1700000000;");
        Assert.True(gateway.VerifyNotification(Conta, new GatewayNotification("42", "payment", $"ts=1700000000, v1={semRequest}", null)));
    }

    [Fact]
    public async Task Erro_do_gateway_nao_carrega_o_corpo_da_resposta()
    {
        var gateway = Gateway(HttpStatusCode.BadRequest, "{\"payer\":{\"email\":\"pagador@exemplo.test\"}}");
        var erro = await Assert.ThrowsAsync<PaymentGatewayException>(() => gateway.GetPaymentAsync(Conta, "123"));
        Assert.DoesNotContain("pagador", erro.Message);
        Assert.Contains("400", erro.Message);

        // Id fora do formato nem vai ao gateway.
        Assert.Null(await gateway.GetPaymentAsync(Conta, "../users/me"));
        Assert.False(await Gateway(HttpStatusCode.Unauthorized).ValidateAccessTokenAsync("TEST-token-invalido"));
        Assert.False(gateway.CanCharge(Conta with { AccessToken = null }));
    }
}
