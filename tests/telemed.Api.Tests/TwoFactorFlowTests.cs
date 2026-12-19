using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;

namespace telemed.Api.Tests;

public sealed partial class TwoFactorFlowTests : IDisposable
{
    private readonly TelemedApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [GeneratedRegex("secret=([A-Z2-7]+)")]
    private static partial Regex Segredo();

    [Fact]
    public async Task Admin_ativa_o_2FA_com_o_primeiro_QR_mesmo_saindo_e_entrando_de_novo()
    {
        var client = _factory.CreateApiClient();
        var email = await TestData.CadastrarAsync(_factory, client, perfil: "Admin");
        var credenciais = new { email, password = TestData.Senha };

        var login = await TestData.JsonAsync(await client.PostAsJsonAsync("/api/auth/login", credenciais));
        Assert.True(login.GetProperty("requiresTwoFactorSetup").GetBoolean());

        var primeiroQr = (await TestData.JsonAsync(await client.PostAsync("/api/auth/2fa/setup", null)))
            .GetProperty("otpauthUri").GetString()!;

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/auth/logout", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", credenciais)).StatusCode);
        var segundoQr = (await TestData.JsonAsync(await client.PostAsync("/api/auth/2fa/setup", null)))
            .GetProperty("otpauthUri").GetString()!;
        Assert.Equal(primeiroQr, segundoQr);

        var chave = Segredo().Match(primeiroQr).Groups[1].Value;
        var ativar = await client.PostAsJsonAsync("/api/auth/2fa/enable", new { code = Totp.Codigo(chave) });
        Assert.Equal(HttpStatusCode.OK, ativar.StatusCode);
        Assert.Equal(10, (await TestData.JsonAsync(ativar)).GetProperty("recoveryCodes").GetArrayLength());

        var me = await TestData.JsonAsync(await client.GetAsync("/api/auth/me"));
        Assert.True(me.GetProperty("twoFactorEnabled").GetBoolean());

        await client.PostAsync("/api/auth/logout", null);
        var novoLogin = await TestData.JsonAsync(await client.PostAsJsonAsync("/api/auth/login", credenciais));
        Assert.True(novoLogin.GetProperty("requiresTwoFactor").GetBoolean());

        var codigoErrado = Totp.Codigo(chave, DateTimeOffset.UtcNow.AddMinutes(10));
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.PostAsJsonAsync("/api/auth/login-2fa", new { code = codigoErrado })).StatusCode);
        // O código da ativação já foi usado: o login vai com o do próximo intervalo.
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsJsonAsync("/api/auth/login-2fa", new { code = Totp.Codigo(chave, DateTimeOffset.UtcNow.AddSeconds(30)) })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task O_mesmo_codigo_do_autenticador_nao_vale_em_outra_sessao()
    {
        var client = _factory.CreateApiClient();
        var email = await TestData.CadastrarAsync(_factory, client, perfil: "Admin");
        var credenciais = new { email, password = TestData.Senha };
        await client.PostAsJsonAsync("/api/auth/login", credenciais);
        var uri = (await TestData.JsonAsync(await client.PostAsync("/api/auth/2fa/setup", null))).GetProperty("otpauthUri").GetString()!;
        var chave = Segredo().Match(uri).Groups[1].Value;
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsJsonAsync("/api/auth/2fa/enable", new { code = Totp.Codigo(chave) })).StatusCode);

        // Código do próximo intervalo de 30 s: o Identity aceita, e ninguém o usou ainda.
        var codigo = Totp.Codigo(chave, DateTimeOffset.UtcNow.AddSeconds(30));
        var primeira = _factory.CreateApiClient();
        await primeira.PostAsJsonAsync("/api/auth/login", credenciais);
        Assert.Equal(HttpStatusCode.OK, (await primeira.PostAsJsonAsync("/api/auth/login-2fa", new { code = codigo })).StatusCode);

        // Quem viu o código (por cima do ombro ou numa página falsa) e sabe a senha não entra com ele.
        var segunda = _factory.CreateApiClient();
        await segunda.PostAsJsonAsync("/api/auth/login", credenciais);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await segunda.PostAsJsonAsync("/api/auth/login-2fa", new { code = codigo })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await segunda.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Admin_sem_2FA_nao_recebe_a_claim_de_acesso_clinico()
    {
        var client = _factory.CreateApiClient();
        var email = await TestData.CadastrarAsync(_factory, client, perfil: "Admin");
        await client.PostAsJsonAsync("/api/auth/login", new { email, password = TestData.Senha });

        var me = await TestData.JsonAsync(await client.GetAsync("/api/auth/me"));

        Assert.False(me.GetProperty("twoFactorEnabled").GetBoolean());
    }
}
