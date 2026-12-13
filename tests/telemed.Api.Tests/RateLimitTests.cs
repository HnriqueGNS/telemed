using System.Net;
using System.Net.Http.Json;

namespace telemed.Api.Tests;

public sealed class RateLimitTests
{
    private static Task<HttpResponseMessage> LoginAsync(HttpClient client, string? ipEncaminhado = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new { email = "ninguem@exemplo.test", password = "Errada@123456" })
        };
        if (ipEncaminhado is not null)
        {
            request.Headers.Add("X-Forwarded-For", ipEncaminhado);
        }
        return client.SendAsync(request);
    }

    [Fact]
    public async Task Login_e_limitado_mas_me_nao()
    {
        using var factory = new TelemedApiFactory(new() { ["RateLimiting:Auth:PermitLimit"] = "2" });
        var client = factory.CreateApiClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(client)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(client)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await LoginAsync(client)).StatusCode);

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);
        }
    }

    [Fact]
    public async Task Atras_de_proxy_confiavel_o_limite_e_por_IP_do_cliente()
    {
        using var factory = new TelemedApiFactory(new()
        {
            ["RateLimiting:Auth:PermitLimit"] = "2",
            ["ForwardedHeaders:KnownProxies:0"] = "10.0.0.1"
        }) { RemoteIp = IPAddress.Parse("10.0.0.1") };
        var client = factory.CreateApiClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(client, "203.0.113.1")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(client, "203.0.113.1")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await LoginAsync(client, "203.0.113.1")).StatusCode);

        // Outro cliente atrás do mesmo proxy não é bloqueado.
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(client, "203.0.113.2")).StatusCode);
    }

    [Fact]
    public async Task X_Forwarded_For_de_origem_nao_confiavel_e_ignorado()
    {
        using var factory = new TelemedApiFactory(new() { ["RateLimiting:Auth:PermitLimit"] = "2" })
        {
            RemoteIp = IPAddress.Parse("10.0.0.9")
        };
        var client = factory.CreateApiClient();

        // Quem não é proxy confiável não escapa do limite trocando o cabeçalho.
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(client, "198.51.100.1")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(client, "198.51.100.2")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await LoginAsync(client, "198.51.100.3")).StatusCode);
    }
}
