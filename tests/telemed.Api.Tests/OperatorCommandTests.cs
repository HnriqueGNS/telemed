using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using telemed.Api.Services;
using telemed.Application.Email;
using telemed.Domain.Entities;
using telemed.Infrastructure.Email;
using telemed.Infrastructure.Persistence;

namespace telemed.Api.Tests;

/// <summary>Implantação: comandos do operador (nova clínica e admin) e configuração do SMTP. Dados fictícios.</summary>
public sealed partial class OperatorCommandTests : IDisposable
{
    private readonly TelemedApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [GeneratedRegex(@"/convite\?u=([0-9a-f-]{36})&t=([A-Za-z0-9_-]+)")]
    private static partial Regex ConviteRegex();

    private static string NovoEmail() => $"admin.{Guid.NewGuid():N}@exemplo.test";

    private async Task<(int Codigo, string Saida)> RodarAsync(params string[] args)
    {
        var saida = new StringWriter();
        var codigo = await OperatorCommands.RunAsync(_factory.Services, args, saida);
        return (codigo, saida.ToString());
    }

    private (Guid UserId, string Token) Convite(string email)
    {
        var m = ConviteRegex().Match(_factory.Emails.Para(email)[^1].TextBody);
        Assert.True(m.Success, "O e-mail não tem o link do convite.");
        return (Guid.Parse(m.Groups[1].Value), m.Groups[2].Value);
    }

    private async Task<List<AuditEntry>> AuditoriaAsync(Guid clinica)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.AuditEntries.IgnoreQueryFilters().Where(a => a.ClinicId == clinica).ToListAsync();
    }

    [Fact]
    public async Task Criar_clinica_convida_o_admin_que_cria_a_senha_e_precisa_do_2FA()
    {
        var email = NovoEmail();
        var (codigo, saida) = await RodarAsync(OperatorCommands.CreateClinic, "--nome", "Clínica Implantação Teste",
            "--cnpj", "11.222.333/0001-81", "--admin-nome", "Admin  Ficticio Teste", "--admin-email", email);
        Assert.Equal(0, codigo);
        var clinica = Guid.Parse(Regex.Match(saida, "Clínica criada: ([0-9a-f-]{36})").Groups[1].Value);

        // A saída nunca mostra o link nem o token: eles só vão por e-mail.
        var (userId, token) = Convite(email);
        Assert.DoesNotContain(token, saida);
        Assert.Contains("verificação em duas etapas", _factory.Emails.Para(email)[^1].TextBody);

        var admin = _factory.CreateApiClient();
        var conferido = await TestData.JsonAsync(await admin.PostAsJsonAsync("/api/auth/invite/check", new { userId, token }));
        Assert.Equal("admin", conferido.GetProperty("kind").GetString());
        Assert.Equal("Admin", conferido.GetProperty("firstName").GetString());

        // O admin não aceita os termos do paciente (a clínica nova ainda nem tem termos).
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync("/api/auth/invite/accept", new { userId, token, password = TestData.Senha })).StatusCode);
        var login = await TestData.JsonAsync(await admin.PostAsJsonAsync("/api/auth/login", new { email, password = TestData.Senha }));
        Assert.True(login.GetProperty("requiresTwoFactorSetup").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync("/api/clinic")).StatusCode);

        var uri = (await TestData.JsonAsync(await admin.PostAsync("/api/auth/2fa/setup", null))).GetProperty("otpauthUri").GetString()!;
        var chave = Regex.Match(uri, "secret=([A-Z2-7]+)").Groups[1].Value;
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync("/api/auth/2fa/enable", new { code = Totp.Codigo(chave) })).StatusCode);

        var dados = await TestData.JsonAsync(await admin.GetAsync("/api/clinic"));
        Assert.Equal("Clínica Implantação Teste", dados.GetProperty("name").GetString());
        Assert.Equal("11.222.333/0001-81", dados.GetProperty("cnpj").GetString());

        // Com o 2FA, o admin publica os primeiros termos da clínica.
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/admin/terms",
            new { version = "1.0", content = "Termos de teste da clínica.", changes = Array.Empty<string>() })).StatusCode);

        var acoes = (await AuditoriaAsync(clinica)).Select(a => a.Action).ToList();
        Assert.Contains("clinic.created", acoes);
        Assert.Contains("auth.invite_sent", acoes);
        Assert.Contains("auth.invite_accepted", acoes);
    }

    [Fact]
    public async Task Convidar_admin_reenvia_so_enquanto_nao_ha_senha_e_recusa_dados_invalidos()
    {
        var email = NovoEmail();
        var (_, saida) = await RodarAsync(OperatorCommands.CreateClinic, "--nome", "Clínica Reenvio Teste",
            "--admin-nome", "Admin Ficticio Teste", "--admin-email", email);
        var clinica = Regex.Match(saida, "Clínica criada: ([0-9a-f-]{36})").Groups[1].Value;
        var primeiro = Convite(email);

        // Reenvio ao admin pendente: o link novo funciona.
        Assert.Equal(0, (await RodarAsync(OperatorCommands.InviteAdmin, "--clinica", clinica, "--email", email)).Codigo);
        var (userId, token) = Convite(email);
        Assert.NotEqual(primeiro.Token, token);
        Assert.Equal(HttpStatusCode.OK, (await _factory.CreateApiClient().PostAsJsonAsync("/api/auth/invite/accept", new { userId, token, password = TestData.Senha })).StatusCode);

        // Com a senha criada, não há reenvio; um segundo admin novo é aceito.
        Assert.Equal(1, (await RodarAsync(OperatorCommands.InviteAdmin, "--clinica", clinica, "--email", email)).Codigo);
        var segundo = NovoEmail();
        Assert.Equal(0, (await RodarAsync(OperatorCommands.InviteAdmin, "--clinica", clinica, "--nome", "Outra Admin Teste", "--email", segundo)).Codigo);
        Assert.Single(_factory.Emails.Para(segundo));

        // E-mail de outra conta, clínica inexistente e dados inválidos.
        var outraClinica = await TestData.CriarClinicaAsync(_factory);
        Assert.Equal(1, (await RodarAsync(OperatorCommands.InviteAdmin, "--clinica", outraClinica.ToString(), "--email", segundo)).Codigo);
        Assert.Equal(1, (await RodarAsync(OperatorCommands.InviteAdmin, "--clinica", Guid.NewGuid().ToString(), "--nome", "Admin Teste", "--email", NovoEmail())).Codigo);
        Assert.Equal(1, (await RodarAsync(OperatorCommands.CreateClinic, "--nome", "Clínica Repetida", "--admin-nome", "Admin Teste", "--admin-email", email)).Codigo);
        Assert.Equal(2, (await RodarAsync(OperatorCommands.CreateClinic, "--nome", "Clínica CNPJ", "--cnpj", "11.222.333/0001-82", "--admin-nome", "Admin Teste", "--admin-email", NovoEmail())).Codigo);
        Assert.Equal(2, (await RodarAsync(OperatorCommands.CreateClinic, "--nome", "Clínica Sem Sobrenome", "--admin-nome", "Admin", "--admin-email", NovoEmail())).Codigo);
        Assert.Equal(2, (await RodarAsync(OperatorCommands.CreateClinic, "--nome", "Clínica E-mail", "--admin-nome", "Admin Teste", "--admin-email", "nao-e-email")).Codigo);
        Assert.Equal(2, (await RodarAsync(OperatorCommands.CreateClinic, "--nome")).Codigo);
    }

    [Fact]
    public async Task Falha_no_envio_do_convite_e_avisada_e_o_reenvio_resolve()
    {
        var email = NovoEmail();
        _factory.Emails.Falhar = true;
        var (codigo, saida) = await RodarAsync(OperatorCommands.CreateClinic, "--nome", "Clínica SMTP Fora Teste",
            "--admin-nome", "Admin Ficticio Teste", "--admin-email", email);
        Assert.Equal(1, codigo);
        Assert.Contains("NÃO foi enviado", saida);
        var clinica = Guid.Parse(Regex.Match(saida, "Clínica criada: ([0-9a-f-]{36})").Groups[1].Value);
        Assert.DoesNotContain("auth.invite_sent", (await AuditoriaAsync(clinica)).Select(a => a.Action));

        _factory.Emails.Falhar = false;
        Assert.Equal(0, (await RodarAsync(OperatorCommands.InviteAdmin, "--clinica", clinica.ToString(), "--email", email)).Codigo);
        Assert.Single(_factory.Emails.Para(email));
        Assert.Contains("auth.invite_sent", (await AuditoriaAsync(clinica)).Select(a => a.Action));
    }

    private sealed class Ambiente(string nome) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = nome;
        public string ApplicationName { get; set; } = "telemed.Api";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static IEmailSender Montar(string ambiente, Dictionary<string, string?> email)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(email.ToDictionary(kv => "Email:" + kv.Key, kv => kv.Value))
            .Build();
        var services = new ServiceCollection().AddLogging().AddTelemedEmail(config, new Ambiente(ambiente));
        return services.BuildServiceProvider().GetRequiredService<IEmailSender>();
    }

    [Fact]
    public void Smtp_incompleto_ou_sem_TLS_fora_de_Development_impede_a_subida()
    {
        var valido = new Dictionary<string, string?>
        {
            ["Provider"] = "Smtp",
            ["LinkBaseUrl"] = "https://app.exemplo.test",
            ["Smtp:Host"] = "smtp.exemplo.test",
            ["Smtp:FromAddress"] = "nao-responda@exemplo.test"
        };
        Assert.IsType<SmtpEmailSender>(Montar("Production", valido));

        Assert.Throws<InvalidOperationException>(() => Montar("Production", new(valido) { ["Smtp:Host"] = null }));
        Assert.Throws<InvalidOperationException>(() => Montar("Production", new(valido) { ["Smtp:FromAddress"] = "nao-e-email" }));
        Assert.Throws<InvalidOperationException>(() => Montar("Production", new(valido) { ["Smtp:Security"] = "None" }));
        Assert.IsType<SmtpEmailSender>(Montar("Development", new(valido) { ["Smtp:Security"] = "None", ["Smtp:Port"] = "1025" }));

        // Sem provedor fora de Development, a API não sobe.
        Assert.Throws<InvalidOperationException>(() => Montar("Production", new(valido) { ["Provider"] = null }));
    }
}
