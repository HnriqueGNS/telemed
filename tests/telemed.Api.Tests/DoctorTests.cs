using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using telemed.Domain.Entities;
using telemed.Infrastructure.Identity;
using telemed.Infrastructure.Persistence;

namespace telemed.Api.Tests;

/// <summary>Médicos e dados da clínica (Etapa 3, spec medicos-e-clinica). Dados fictícios.</summary>
public sealed partial class DoctorTests : IDisposable
{
    private readonly TelemedApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [GeneratedRegex(@"/convite\?u=([0-9a-f-]{36})&t=([A-Za-z0-9_-]+)")]
    private static partial Regex ConviteRegex();

    private static string Texto(JsonElement e, string nome) => e.GetProperty(nome).GetString()!;

    private static string NovoEmail() => $"medico.{Guid.NewGuid():N}@exemplo.test";

    private static object Medico(string email, string crm = "123456", string uf = "SP", string nome = "Medica Ficticia Teste",
        string especialidade = "Clínica médica", bool convite = true) =>
        new { fullName = nome, crm, crmState = uf, specialty = especialidade, email, sendInvite = convite };

    private async Task<HttpClient> ComPerfilAsync(Guid clinica, string perfil, bool ativar2fa = false, WebApplicationFactory<Program>? fabrica = null)
    {
        var client = fabrica is null ? _factory.CreateApiClient() : Cliente(fabrica);
        await TestData.EntrarComPerfilAsync(_factory, client, clinica, perfil, ativar2fa);
        return client;
    }

    private static HttpClient Cliente(WebApplicationFactory<Program> fabrica) => fabrica.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri(TelemedApiFactory.Host),
        AllowAutoRedirect = false
    });

    private static async Task<JsonElement> CadastrarAsync(HttpClient equipe, object corpo)
    {
        var resposta = await equipe.PostAsJsonAsync("/api/doctors", corpo);
        Assert.Equal(HttpStatusCode.Created, resposta.StatusCode);
        return await TestData.JsonAsync(resposta);
    }

    private (Guid UserId, string Token) Convite(string email)
    {
        var mensagem = _factory.Emails.Para(email)[^1];
        var m = ConviteRegex().Match(mensagem.TextBody);
        Assert.True(m.Success, "O e-mail não tem o link do convite.");
        return (Guid.Parse(m.Groups[1].Value), m.Groups[2].Value);
    }

    /// <summary>Aceita o convite, entra e ativa o 2FA. Devolve a chave do autenticador.</summary>
    private async Task<string> PrimeiroAcessoAsync(HttpClient medico, string email)
    {
        var (userId, token) = Convite(email);
        Assert.Equal(HttpStatusCode.OK, (await medico.PostAsJsonAsync("/api/auth/invite/accept", new { userId, token, password = TestData.Senha })).StatusCode);
        var login = await TestData.JsonAsync(await medico.PostAsJsonAsync("/api/auth/login", new { email, password = TestData.Senha }));
        Assert.True(login.GetProperty("requiresTwoFactorSetup").GetBoolean());

        var uri = Texto(await TestData.JsonAsync(await medico.PostAsync("/api/auth/2fa/setup", null)), "otpauthUri");
        var chave = Regex.Match(uri, "secret=([A-Z2-7]+)").Groups[1].Value;
        Assert.Equal(HttpStatusCode.OK, (await medico.PostAsJsonAsync("/api/auth/2fa/enable", new { code = Totp.Codigo(chave) })).StatusCode);
        return chave;
    }

    private async Task<List<AuditEntry>> AuditoriaAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.AuditEntries.IgnoreQueryFilters().OrderBy(a => a.OccurredAt).ToListAsync();
    }

    [Fact]
    public async Task Recepcao_cadastra_o_medico_e_ele_so_ve_dados_clinicos_depois_do_2FA()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var recepcao = await ComPerfilAsync(clinica, Roles.Reception);
        var email = NovoEmail();

        var medico = await CadastrarAsync(recepcao, Medico(email, crm: "0012345", uf: "sp"));
        Assert.Equal("invited", Texto(medico, "access"));
        Assert.Equal("12345", Texto(medico, "crm"));
        Assert.Equal("SP", Texto(medico, "crmState"));

        var mensagem = _factory.Emails.Para(email).Single();
        Assert.Equal("doctor-invite", mensagem.Kind);
        Assert.Contains("verificação em duas etapas", mensagem.TextBody);
        Assert.DoesNotContain("12345", mensagem.TextBody);

        var cliente = _factory.CreateApiClient();
        var (userId, token) = Convite(email);
        var conferido = await TestData.JsonAsync(await cliente.PostAsJsonAsync("/api/auth/invite/check", new { userId, token }));
        Assert.Equal("doctor", Texto(conferido, "kind"));
        Assert.Equal("Medica", Texto(conferido, "firstName"));

        // O médico não aceita os termos do paciente: a criação da senha basta.
        Assert.Equal(HttpStatusCode.OK, (await cliente.PostAsJsonAsync("/api/auth/invite/accept", new { userId, token, password = TestData.Senha })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await cliente.PostAsJsonAsync("/api/auth/invite/accept", new { userId, token, password = TestData.Senha })).StatusCode);

        // Com a senha e sem o 2FA, o acesso clínico fica fechado.
        var login = await TestData.JsonAsync(await cliente.PostAsJsonAsync("/api/auth/login", new { email, password = TestData.Senha }));
        Assert.True(login.GetProperty("requiresTwoFactorSetup").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await cliente.GetAsync("/api/patients")).StatusCode);
        Assert.Equal("twofa_pending", Texto(await TestData.JsonAsync(await recepcao.GetAsync($"/api/doctors/{Texto(medico, "id")}")), "access"));

        var uri = Texto(await TestData.JsonAsync(await cliente.PostAsync("/api/auth/2fa/setup", null)), "otpauthUri");
        var chave = Regex.Match(uri, "secret=([A-Z2-7]+)").Groups[1].Value;
        Assert.Equal(HttpStatusCode.OK, (await cliente.PostAsJsonAsync("/api/auth/2fa/enable", new { code = Totp.Codigo(chave) })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await cliente.GetAsync("/api/patients")).StatusCode);

        // O médico consulta a lista, mas não cadastra, não corrige e não convida.
        var lista = await TestData.JsonAsync(await cliente.GetAsync("/api/doctors"));
        Assert.Equal("active", Texto(lista.EnumerateArray().Single(), "access"));
        Assert.Equal(HttpStatusCode.Forbidden, (await cliente.PostAsJsonAsync("/api/doctors", Medico(NovoEmail(), crm: "999"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await cliente.PutAsJsonAsync($"/api/doctors/{Texto(medico, "id")}", Medico(email))).StatusCode);

        // O paciente não vê os médicos por esta rota.
        var paciente = _factory.CreateApiClient();
        await TestData.EntrarComoPacienteAsync(_factory, paciente, clinica);
        Assert.Equal(HttpStatusCode.Forbidden, (await paciente.GetAsync("/api/doctors")).StatusCode);

        var auditoria = await AuditoriaAsync();
        Assert.Contains(auditoria, a => a.Action == "doctor.created");
        Assert.Contains(auditoria, a => a.Action == "auth.invite_sent" && a.TargetType == "Doctor");
        Assert.Contains(auditoria, a => a.Action == "auth.invite_accepted" && a.TargetId == userId);
        Assert.DoesNotContain(auditoria, a => a.Action == "consent.accepted" && a.ActorUserId == userId);
    }

    [Fact]
    public async Task Cadastro_valida_os_campos_e_o_CRM_e_unico_so_dentro_da_clinica()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var admin = _factory.CreateApiClient();
        await TestData.EntrarComoAdminAsync(_factory, admin, clinica);
        var email = NovoEmail();
        var medico = await CadastrarAsync(admin, Medico(email, crm: "54321", uf: "RJ"));

        async Task<(HttpStatusCode, string)> Tentar(object corpo)
        {
            var r = await admin.PostAsJsonAsync("/api/doctors", corpo);
            var json = await TestData.JsonAsync(r);
            return (r.StatusCode, json.TryGetProperty("field", out var f) ? f.GetString()! : "");
        }

        Assert.Equal((HttpStatusCode.BadRequest, "fullName"), await Tentar(Medico(NovoEmail(), nome: "Mononimo")));
        Assert.Equal((HttpStatusCode.BadRequest, "crm"), await Tentar(Medico(NovoEmail(), crm: "000")));
        Assert.Equal((HttpStatusCode.BadRequest, "crm"), await Tentar(Medico(NovoEmail(), crm: "12345678")));
        Assert.Equal((HttpStatusCode.BadRequest, "crmState"), await Tentar(Medico(NovoEmail(), uf: "XX")));
        Assert.Equal((HttpStatusCode.BadRequest, "specialty"), await Tentar(Medico(NovoEmail(), especialidade: " Ab ")));
        Assert.Equal((HttpStatusCode.Conflict, "crm"), await Tentar(Medico(NovoEmail(), crm: "054321", uf: "rj")));
        Assert.Equal((HttpStatusCode.Conflict, "email"), await Tentar(Medico(email, crm: "777")));

        // Mesmo CRM/UF em outra UF ou em outra clínica: vale.
        Assert.Equal((HttpStatusCode.Created, ""), await Tentar(Medico(NovoEmail(), crm: "54321", uf: "SP", convite: false)));
        var outra = await TestData.CriarClinicaAsync(_factory);
        var recepcaoOutra = await ComPerfilAsync(outra, Roles.Reception);
        Assert.Equal(HttpStatusCode.Created, (await recepcaoOutra.PostAsJsonAsync("/api/doctors", Medico(NovoEmail(), crm: "54321", uf: "RJ"))).StatusCode);

        // A outra clínica não vê nem altera o médico desta.
        var id = Texto(medico, "id");
        Assert.Equal(HttpStatusCode.NotFound, (await recepcaoOutra.GetAsync($"/api/doctors/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await recepcaoOutra.PutAsJsonAsync($"/api/doctors/{id}", Medico(NovoEmail()))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await recepcaoOutra.PostAsync($"/api/doctors/{id}/invite", null)).StatusCode);
        Assert.Single((await TestData.JsonAsync(await recepcaoOutra.GetAsync("/api/doctors"))).EnumerateArray());

        // Correção: com o convite pendente, o e-mail muda e o convite antigo deixa de valer.
        var (userId, tokenAntigo) = Convite(email);
        var novoEmail = NovoEmail();
        var corrigido = await admin.PutAsJsonAsync($"/api/doctors/{id}",
            new { fullName = "Medica Ficticia Corrigida", crm = "54321", crmState = "RJ", specialty = "Cardiologia", email = novoEmail });
        Assert.Equal(HttpStatusCode.OK, corrigido.StatusCode);
        var json = await TestData.JsonAsync(corrigido);
        Assert.Equal("Cardiologia", Texto(json, "specialty"));
        Assert.Equal(novoEmail, Texto(json, "email"));
        Assert.Equal(HttpStatusCode.BadRequest, (await _factory.CreateApiClient().PostAsJsonAsync("/api/auth/invite/check", new { userId, token = tokenAntigo })).StatusCode);

        // CRM repetido na correção.
        var repetido = await admin.PutAsJsonAsync($"/api/doctors/{id}", Medico(novoEmail, crm: "54321", uf: "SP"));
        Assert.Equal(HttpStatusCode.Conflict, repetido.StatusCode);

        Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsync($"/api/doctors/{id}/invite", null)).StatusCode);
        var cliente = _factory.CreateApiClient();
        await PrimeiroAcessoAsync(cliente, novoEmail);

        // Depois do acesso criado, o e-mail fica travado e o convite não é reenviado.
        var travado = await admin.PutAsJsonAsync($"/api/doctors/{id}", Medico(NovoEmail(), crm: "54321", uf: "RJ"));
        Assert.Equal(HttpStatusCode.Conflict, travado.StatusCode);
        Assert.Equal("email", Texto(await TestData.JsonAsync(travado), "field"));
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/doctors/{id}/invite", null)).StatusCode);

        var atualizacao = (await AuditoriaAsync()).Single(a => a.Action == "doctor.updated");
        Assert.Equal("nome,especialidade,email", atualizacao.Data);
    }

    [Fact]
    public async Task Admin_desativa_o_medico_a_sessao_cai_e_a_reativacao_devolve_o_acesso()
    {
        // Revalida o cookie a cada requisição para ver a sessão cair sem esperar 1 minuto.
        using var fabrica = _factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.Zero)));

        var clinica = await TestData.CriarClinicaAsync(_factory);
        var admin = Cliente(fabrica);
        await TestData.EntrarComoAdminAsync(_factory, admin, clinica);
        var recepcao = await ComPerfilAsync(clinica, Roles.Reception, fabrica: fabrica);
        var email = NovoEmail();
        var id = Texto(await CadastrarAsync(recepcao, Medico(email)), "id");

        var medico = Cliente(fabrica);
        var chave = await PrimeiroAcessoAsync(medico, email);
        Assert.Equal(HttpStatusCode.OK, (await medico.GetAsync("/api/patients")).StatusCode);

        // A recepção cadastra, mas não desativa.
        Assert.Equal(HttpStatusCode.Forbidden, (await recepcao.PostAsync($"/api/doctors/{id}/deactivate", null)).StatusCode);

        var desativado = await admin.PostAsync($"/api/doctors/{id}/deactivate", null);
        Assert.Equal(HttpStatusCode.OK, desativado.StatusCode);
        Assert.Equal("deactivated", Texto(await TestData.JsonAsync(desativado), "access"));

        Assert.Equal(HttpStatusCode.Unauthorized, (await medico.GetAsync("/api/patients")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Cliente(fabrica).PostAsJsonAsync("/api/auth/login", new { email, password = TestData.Senha })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await recepcao.PostAsync($"/api/doctors/{id}/invite", null)).StatusCode);

        // O admin de outra clínica não encontra o médico.
        var outra = await TestData.CriarClinicaAsync(_factory);
        var adminOutra = Cliente(fabrica);
        await TestData.EntrarComoAdminAsync(_factory, adminOutra, outra);
        Assert.Equal(HttpStatusCode.NotFound, (await adminOutra.PostAsync($"/api/doctors/{id}/reactivate", null)).StatusCode);

        var reativado = await admin.PostAsync($"/api/doctors/{id}/reactivate", null);
        Assert.Equal("active", Texto(await TestData.JsonAsync(reativado), "access"));

        // A senha e o 2FA continuam: entra com os dois.
        var novaSessao = Cliente(fabrica);
        var login = await TestData.JsonAsync(await novaSessao.PostAsJsonAsync("/api/auth/login", new { email, password = TestData.Senha }));
        Assert.True(login.GetProperty("requiresTwoFactor").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await novaSessao.PostAsJsonAsync("/api/auth/login-2fa", new { code = Totp.Codigo(chave) })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await novaSessao.GetAsync("/api/patients")).StatusCode);

        var acoes = (await AuditoriaAsync()).Select(a => a.Action).ToList();
        Assert.Contains("doctor.deactivated", acoes);
        Assert.Contains("doctor.reactivated", acoes);
    }

    [Fact]
    public async Task Conta_que_tambem_administra_a_clinica_nao_e_desativada_por_aqui()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var admin = _factory.CreateApiClient();
        await TestData.EntrarComoAdminAsync(_factory, admin, clinica);
        var email = NovoEmail();
        var id = Texto(await CadastrarAsync(admin, Medico(email, convite: false)), "id");

        using (var scope = _factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            await users.AddToRoleAsync((await users.FindByEmailAsync(email))!, Roles.Admin);
        }

        var resposta = await admin.PostAsync($"/api/doctors/{id}/deactivate", null);
        Assert.Equal(HttpStatusCode.Conflict, resposta.StatusCode);
        Assert.DoesNotContain(await AuditoriaAsync(), a => a.Action == "doctor.deactivated");
    }

    [Fact]
    public async Task Dados_da_clinica_o_admin_altera_com_auditoria_e_cada_clinica_ve_os_seus()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var admin = _factory.CreateApiClient();
        await TestData.EntrarComoAdminAsync(_factory, admin, clinica);
        var recepcao = await ComPerfilAsync(clinica, Roles.Reception);
        await CadastrarAsync(recepcao, Medico(NovoEmail(), convite: false));

        var atual = await TestData.JsonAsync(await recepcao.GetAsync("/api/clinic"));
        Assert.Equal("Clínica Teste", Texto(atual, "name"));
        Assert.Equal(JsonValueKind.Null, atual.GetProperty("cnpj").ValueKind);
        Assert.Equal(1, atual.GetProperty("activeDoctors").GetInt32());

        async Task<(HttpStatusCode, string)> Salvar(HttpClient quem, object corpo)
        {
            var r = await quem.PutAsJsonAsync("/api/clinic", corpo);
            var json = await TestData.JsonAsync(r);
            return (r.StatusCode, json.ValueKind == JsonValueKind.Object && json.TryGetProperty("field", out var f) ? f.GetString()! : "");
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await recepcao.PutAsJsonAsync("/api/clinic", new { name = "Outra" })).StatusCode);
        Assert.Equal((HttpStatusCode.BadRequest, "name"), await Salvar(admin, new { name = "AB" }));
        Assert.Equal((HttpStatusCode.BadRequest, "cnpj"), await Salvar(admin, new { name = "Clínica Teste", cnpj = "11.222.333/0001-82" }));
        Assert.Equal((HttpStatusCode.BadRequest, "cnpj"), await Salvar(admin, new { name = "Clínica Teste", cnpj = "11.111.111/1111-11" }));

        var salvo = await admin.PutAsJsonAsync("/api/clinic",
            new { name = "  Clínica   Teste  ", cnpj = "11.222.333/0001-81", address = "Rua Ficticia, 100, sala 2 · Cidade/UF" });
        Assert.Equal(HttpStatusCode.OK, salvo.StatusCode);
        var json = await TestData.JsonAsync(salvo);
        Assert.Equal("11.222.333/0001-81", Texto(json, "cnpj"));
        Assert.Equal("Rua Ficticia, 100, sala 2 · Cidade/UF", Texto(json, "address"));

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Equal("11222333000181", (await db.Clinics.SingleAsync(c => c.Id == clinica)).Cnpj);
        }

        // Só o que mudou vai para a auditoria, sem os valores; salvar igual não grava nada.
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/clinic",
            new { name = "Clínica Teste", cnpj = "11222333000181", address = "Rua Ficticia, 100, sala 2 · Cidade/UF" })).StatusCode);
        var registro = (await AuditoriaAsync()).Single(a => a.Action == "clinic.updated");
        Assert.Equal("cnpj,endereco", registro.Data);
        Assert.Equal(clinica, registro.ClinicId);

        // A outra clínica continua com os próprios dados; o paciente não usa esta rota.
        var outra = await TestData.CriarClinicaAsync(_factory);
        var recepcaoOutra = await ComPerfilAsync(outra, Roles.Reception);
        var dadosOutra = await TestData.JsonAsync(await recepcaoOutra.GetAsync("/api/clinic"));
        Assert.Equal(outra, dadosOutra.GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, dadosOutra.GetProperty("cnpj").ValueKind);

        var paciente = _factory.CreateApiClient();
        await TestData.EntrarComoPacienteAsync(_factory, paciente, clinica);
        Assert.Equal(HttpStatusCode.Forbidden, (await paciente.GetAsync("/api/clinic")).StatusCode);
    }
}
