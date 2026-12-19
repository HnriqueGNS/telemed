using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using telemed.Infrastructure.Persistence;

namespace telemed.Api.Tests;

public sealed class ApiSecurityTests : IDisposable
{
    private readonly TelemedApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Health_confere_o_banco_e_responde_ok()
    {
        var resposta = await _factory.CreateApiClient().GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Equal("ok", (await TestData.JsonAsync(resposta)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Health_responde_503_sem_banco()
    {
        var client = _factory.CreateApiClient(); // sobe a API com o banco funcionando

        // Depois de subir, o banco some: a conexão passa a apontar para um arquivo que não existe.
        _factory.Connection.Close();
        _factory.Connection.ConnectionString =
            $"Data Source={Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.db")};Mode=ReadOnly";

        var resposta = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, resposta.StatusCode);
        Assert.Equal("unhealthy", (await TestData.JsonAsync(resposta)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Me_sem_sessao_responde_401_sem_redirecionar()
    {
        var resposta = await _factory.CreateApiClient().GetAsync("/api/auth/me");

        Assert.Equal(HttpStatusCode.Unauthorized, resposta.StatusCode);
        Assert.Null(resposta.Headers.Location);
    }

    [Fact]
    public async Task Respostas_trazem_cabecalhos_de_seguranca_e_HSTS()
    {
        var resposta = await _factory.CreateApiClient().GetAsync("/health");
        var h = resposta.Headers;

        Assert.Equal("nosniff", h.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", h.GetValues("X-Frame-Options").Single());
        Assert.Equal("no-referrer", h.GetValues("Referrer-Policy").Single());
        Assert.Contains("frame-ancestors 'none'", h.GetValues("Content-Security-Policy").Single());
        Assert.True(h.CacheControl?.NoStore);
        Assert.Contains("max-age=", h.GetValues("Strict-Transport-Security").Single());
    }

    [Fact]
    public async Task Http_e_redirecionado_para_https()
    {
        var resposta = await _factory.CreateApiClient("http://api.telemed.test").GetAsync("/health");

        Assert.Equal(HttpStatusCode.TemporaryRedirect, resposta.StatusCode);
        Assert.Equal("https", resposta.Headers.Location?.Scheme);
    }

    [Fact]
    public async Task Cors_libera_somente_a_origem_configurada()
    {
        var client = _factory.CreateApiClient();

        var liberada = new HttpRequestMessage(HttpMethod.Get, "/health");
        liberada.Headers.Add("Origin", TelemedApiFactory.FrontOrigin);
        var respostaLiberada = await client.SendAsync(liberada);

        var outra = new HttpRequestMessage(HttpMethod.Get, "/health");
        outra.Headers.Add("Origin", "https://outro-site.test");
        var respostaOutra = await client.SendAsync(outra);

        Assert.Equal(TelemedApiFactory.FrontOrigin, respostaLiberada.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Equal("true", respostaLiberada.Headers.GetValues("Access-Control-Allow-Credentials").Single());
        Assert.False(respostaOutra.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task Chaves_de_sessao_ficam_no_banco_cifradas()
    {
        var protector = _factory.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("teste");
        Assert.Equal("segredo", protector.Unprotect(protector.Protect("segredo")));

        using var scope = _factory.Services.CreateScope();
        var chaves = await scope.ServiceProvider.GetRequiredService<AppDbContext>().DataProtectionKeys.ToListAsync();

        Assert.NotEmpty(chaves);
        Assert.All(chaves, k =>
        {
            Assert.Contains("FieldEncryptorXmlDecryptor", k.Xml);
            Assert.Contains("enc:v1:", k.Xml);
            Assert.DoesNotContain("<masterKey", k.Xml); // a chave-mestra em texto puro não vai para o banco
        });
    }

    [Fact]
    public async Task Sessao_vale_em_outra_instancia_da_api_com_o_mesmo_banco()
    {
        var client = _factory.CreateApiClient();
        var email = await TestData.CadastrarAsync(_factory, client);
        var login = await client.PostAsJsonAsync("/api/auth/login", new { email, password = TestData.Senha });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var cookie = login.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("telemed.auth=")).Split(';')[0];

        // Simula o reinício do container ou uma segunda réplica: outro host, mesmo banco.
        using var outraInstancia = new TelemedApiFactory(sharedConnection: _factory.Connection);
        var outroClient = outraInstancia.CreateApiClient(handleCookies: false);
        var me = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        me.Headers.Add("Cookie", cookie);

        var resposta = await outroClient.SendAsync(me);

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Equal(email, (await TestData.JsonAsync(resposta)).GetProperty("email").GetString());
    }

    [Fact]
    public async Task Cookie_de_sessao_e_Lax_para_a_volta_do_certificador_chegar_logada()
    {
        // A volta do PSC (signature/callback) é uma navegação que começa no site do certificador: com Strict, o
        // navegador não manda o cookie e o médico logado recebe 401. Lax manda em GET de navegação e segura POST,
        // PUT e DELETE vindos de outro site.
        var client = _factory.CreateApiClient();
        var email = await TestData.CadastrarAsync(_factory, client);
        var login = await client.PostAsJsonAsync("/api/auth/login", new { email, password = TestData.Senha });

        var cookie = login.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("telemed.auth="));

        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
    }
}
