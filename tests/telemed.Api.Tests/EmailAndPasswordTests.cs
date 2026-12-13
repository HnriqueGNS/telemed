using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using telemed.Infrastructure.Identity;
using telemed.Infrastructure.Persistence;

namespace telemed.Api.Tests;

public sealed partial class EmailAndPasswordTests : IDisposable
{
    private const string NovaSenha = "Nova@Senha2026x";
    private readonly TelemedApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [GeneratedRegex(@"/(confirmar-email|redefinir-senha)\?u=([0-9a-f-]{36})&t=([A-Za-z0-9_-]+)")]
    private static partial Regex LinkRegex();

    private (string Caminho, Guid UserId, string Token) UltimoLink(string email)
    {
        var mensagem = _factory.Emails.Para(email)[^1];
        var m = LinkRegex().Match(mensagem.TextBody);
        Assert.True(m.Success, "O e-mail não tem o link esperado.");
        Assert.Contains($"{TelemedApiFactory.FrontOrigin}/{m.Groups[1].Value}?u=", mensagem.TextBody);
        return (m.Groups[1].Value, Guid.Parse(m.Groups[2].Value), m.Groups[3].Value);
    }

    private Task<HttpResponseMessage> Login(HttpClient client, string email, string senha) =>
        client.PostAsJsonAsync("/api/auth/login", new { email, password = senha });

    private async Task<List<string>> AcoesAuditadasAsync(Guid userId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.AuditEntries.IgnoreQueryFilters().Where(a => a.TargetId == userId).Select(a => a.Action).ToListAsync();
    }

    [Fact]
    public async Task Paciente_so_entra_depois_de_confirmar_o_email_pelo_link()
    {
        var client = _factory.CreateApiClient();
        var email = await TestData.CadastrarAsync(_factory, client, confirmarEmail: false);

        var (caminho, userId, token) = UltimoLink(email);
        Assert.Equal("confirmar-email", caminho);

        var semConfirmar = await Login(client, email, TestData.Senha);
        Assert.Equal(HttpStatusCode.Forbidden, semConfirmar.StatusCode);
        Assert.True((await TestData.JsonAsync(semConfirmar)).GetProperty("requiresEmailConfirmation").GetBoolean());

        // Sem a senha certa, não revela que a conta existe e falta confirmar.
        var senhaErrada = await Login(client, email, "Errada@Senha2026");
        Assert.Equal(HttpStatusCode.Unauthorized, senhaErrada.StatusCode);
        Assert.False((await TestData.JsonAsync(senhaErrada)).TryGetProperty("requiresEmailConfirmation", out _));

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/email/confirm", new { userId, token })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/email/confirm", new { userId, token })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(client, email, TestData.Senha)).StatusCode);
        Assert.Equal(["auth.email_confirmed"], await AcoesAuditadasAsync(userId));
    }

    [Fact]
    public async Task Link_de_confirmacao_adulterado_ou_de_outra_conta_e_recusado()
    {
        var client = _factory.CreateApiClient();
        var email = await TestData.CadastrarAsync(_factory, client, confirmarEmail: false);
        var outro = await TestData.CadastrarAsync(_factory, client, confirmarEmail: false);
        var (_, userId, token) = UltimoLink(email);
        var (_, outroId, _) = UltimoLink(outro);

        object[] invalidos =
        [
            new { userId, token = token[..^4] + "AAAA" },
            new { userId, token = "isso não é base64!" },
            new { userId = outroId, token },
            new { userId = Guid.NewGuid(), token }
        ];
        foreach (var corpo in invalidos)
        {
            var resposta = await client.PostAsJsonAsync("/api/auth/email/confirm", corpo);
            Assert.Equal(HttpStatusCode.BadRequest, resposta.StatusCode);
            Assert.True((await TestData.JsonAsync(resposta)).GetProperty("invalidLink").GetBoolean());
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await Login(client, outro, TestData.Senha)).StatusCode);
    }

    [Fact]
    public async Task Reenvio_responde_igual_e_so_envia_para_quem_falta_confirmar()
    {
        var client = _factory.CreateApiClient();
        var pendente = await TestData.CadastrarAsync(_factory, client, confirmarEmail: false);
        var confirmado = await TestData.CadastrarAsync(_factory, client);
        var antes = _factory.Emails.Todas.Count;

        var respostas = new List<string>();
        foreach (var email in new[] { pendente, confirmado, "ninguem@exemplo.test" })
        {
            var r = await client.PostAsJsonAsync("/api/auth/email/resend", new { email });
            Assert.Equal(HttpStatusCode.Accepted, r.StatusCode);
            respostas.Add(await r.Content.ReadAsStringAsync());
        }

        Assert.Single(respostas.Distinct());
        Assert.Equal(antes + 1, _factory.Emails.Todas.Count);
        Assert.Equal(2, _factory.Emails.Para(pendente).Count);
    }

    [Fact]
    public async Task Equipe_nao_precisa_confirmar_o_email()
    {
        var client = _factory.CreateApiClient();
        var email = await TestData.CadastrarAsync(_factory, client, perfil: Roles.Reception, confirmarEmail: false);
        Assert.Equal(HttpStatusCode.OK, (await Login(client, email, TestData.Senha)).StatusCode);
    }

    [Fact]
    public async Task Esqueci_minha_senha_responde_igual_e_o_email_nao_traz_dados_da_pessoa_nem_da_clinica()
    {
        var client = _factory.CreateApiClient();
        var email = await TestData.CadastrarAsync(_factory, client);

        var existe = await client.PostAsJsonAsync("/api/auth/password/forgot", new { email });
        var naoExiste = await client.PostAsJsonAsync("/api/auth/password/forgot", new { email = "ninguem@exemplo.test" });
        Assert.Equal(HttpStatusCode.Accepted, existe.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, naoExiste.StatusCode);
        Assert.Equal(await existe.Content.ReadAsStringAsync(), await naoExiste.Content.ReadAsStringAsync());
        Assert.Empty(_factory.Emails.Para("ninguem@exemplo.test"));

        var mensagem = _factory.Emails.Para(email)[^1];
        Assert.Equal("password-reset", mensagem.Kind);
        Assert.Contains("30 minutos", mensagem.TextBody);
        Assert.DoesNotContain("Usuário Teste", mensagem.TextBody);
        Assert.DoesNotContain("Clínica", mensagem.TextBody);
        Assert.Equal("redefinir-senha", UltimoLink(email).Caminho);
    }

    [Fact]
    public async Task Redefinir_troca_a_senha_uma_vez_derruba_as_outras_sessoes_e_mantem_o_2FA()
    {
        // Revalida o cookie a cada requisição para ver a outra sessão cair sem esperar 1 minuto.
        using var fabrica = _factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.Zero)));
        HttpClient Cliente() => fabrica.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri(TelemedApiFactory.Host),
            AllowAutoRedirect = false
        });

        var clinica = await TestData.CriarClinicaAsync(_factory);
        var sessao = Cliente();
        await TestData.EntrarComoAdminAsync(_factory, sessao, clinica);
        var email = (await TestData.JsonAsync(await sessao.GetAsync("/api/auth/me"))).GetProperty("email").GetString()!;

        var anonimo = Cliente();
        await anonimo.PostAsJsonAsync("/api/auth/password/forgot", new { email });
        var (_, userId, token) = UltimoLink(email);

        var fraca = await anonimo.PostAsJsonAsync("/api/auth/password/reset", new { userId, token, newPassword = "fraca" });
        Assert.Equal(HttpStatusCode.BadRequest, fraca.StatusCode);
        Assert.False((await TestData.JsonAsync(fraca)).TryGetProperty("invalidLink", out _));

        Assert.Equal(HttpStatusCode.OK,
            (await anonimo.PostAsJsonAsync("/api/auth/password/reset", new { userId, token, newPassword = NovaSenha })).StatusCode);

        var deNovo = await anonimo.PostAsJsonAsync("/api/auth/password/reset", new { userId, token, newPassword = "Outra@Senha2026x" });
        Assert.Equal(HttpStatusCode.BadRequest, deNovo.StatusCode);
        Assert.True((await TestData.JsonAsync(deNovo)).GetProperty("invalidLink").GetBoolean());

        Assert.Equal(HttpStatusCode.Unauthorized, (await sessao.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(anonimo, email, TestData.Senha)).StatusCode);

        var login = await TestData.JsonAsync(await Login(anonimo, email, NovaSenha));
        Assert.True(login.GetProperty("requiresTwoFactor").GetBoolean());

        Assert.Equal(["auth.password_reset_requested", "auth.password_reset"], await AcoesAuditadasAsync(userId));
    }

    [Fact]
    public async Task Redefinir_pelo_link_confirma_o_email_e_tira_o_bloqueio()
    {
        var client = _factory.CreateApiClient();
        var email = await TestData.CadastrarAsync(_factory, client, confirmarEmail: false);
        for (var i = 0; i < 5; i++)
        {
            await Login(client, email, "Errada@Senha2026");
        }
        Assert.Equal((HttpStatusCode)423, (await Login(client, email, TestData.Senha)).StatusCode);

        await client.PostAsJsonAsync("/api/auth/password/forgot", new { email });
        var (_, userId, token) = UltimoLink(email);
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsJsonAsync("/api/auth/password/reset", new { userId, token, newPassword = NovaSenha })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await Login(client, email, NovaSenha)).StatusCode);
    }

    [Fact]
    public void Link_de_senha_vale_30_minutos_e_usa_o_provedor_proprio()
    {
        using var scope = _factory.Services.CreateScope();
        var identity = scope.ServiceProvider.GetRequiredService<IOptions<IdentityOptions>>().Value;
        var opcoes = scope.ServiceProvider.GetRequiredService<IOptions<PasswordResetTokenProviderOptions>>().Value;

        Assert.Equal(PasswordResetTokenProvider.ProviderName, identity.Tokens.PasswordResetTokenProvider);
        Assert.Equal(TimeSpan.FromMinutes(30), opcoes.TokenLifespan);
    }
}
