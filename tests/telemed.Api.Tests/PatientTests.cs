using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using telemed.Domain.Entities;
using telemed.Infrastructure.Identity;
using telemed.Infrastructure.Persistence;

namespace telemed.Api.Tests;

public sealed partial class PatientTests : IDisposable
{
    private readonly TelemedApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [GeneratedRegex(@"/convite\?u=([0-9a-f-]{36})&t=([A-Za-z0-9_-]+)")]
    private static partial Regex ConviteRegex();

    private static string Texto(JsonElement e, string nome) => e.GetProperty(nome).GetString()!;

    private static string Formatado(string cpf) => $"{cpf[..3]}.{cpf[3..6]}.{cpf[6..9]}-{cpf[9..]}";

    private static object Ficha(string cpf, string email, string nome = "Paciente Ficticio Teste", string nascimento = "1985-03-14", bool convite = true) =>
        new { fullName = nome, cpf, birthDate = nascimento, phone = "(11) 90000-0000", email, sendInvite = convite };

    private static string NovoEmail() => $"ficha.{Guid.NewGuid():N}@exemplo.test";

    private async Task<HttpClient> ComPerfilAsync(Guid clinica, string perfil, bool ativar2fa = false)
    {
        var client = _factory.CreateApiClient();
        await TestData.EntrarComPerfilAsync(_factory, client, clinica, perfil, ativar2fa);
        return client;
    }

    private static async Task<JsonElement> CadastrarAsync(HttpClient recepcao, string cpf, string email, bool convite = true)
    {
        var resposta = await recepcao.PostAsJsonAsync("/api/patients", Ficha(cpf, email, convite: convite));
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

    private async Task<List<AuditEntry>> AuditoriaAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.AuditEntries.IgnoreQueryFilters().OrderBy(a => a.OccurredAt).ToListAsync();
    }

    [Fact]
    public async Task Recepcao_cadastra_e_o_paciente_cria_o_acesso_pelo_convite()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var recepcao = await ComPerfilAsync(clinica, Roles.Reception);
        var cpf = TestData.NovoCpf();
        var email = NovoEmail();

        var ficha = await CadastrarAsync(recepcao, Formatado(cpf), email);
        Assert.Equal("invited", Texto(ficha, "access"));
        Assert.Equal("pending", Texto(ficha.GetProperty("consent"), "status"));
        Assert.Equal($"•••.{cpf[3..6]}.{cpf[6..9]}-••", Texto(ficha, "cpfMasked"));
        Assert.DoesNotContain(cpf, ficha.GetRawText());
        Assert.Equal("11900000000", Texto(ficha, "phone"));

        // O convite leva só o link: nem CPF, nem nascimento, nem telefone.
        var mensagem = _factory.Emails.Para(email).Single();
        Assert.Equal("patient-invite", mensagem.Kind);
        Assert.DoesNotContain(cpf[3..9], mensagem.TextBody);
        Assert.DoesNotContain("1985", mensagem.TextBody);
        Assert.Contains($"{TelemedApiFactory.FrontOrigin}/convite?u=", mensagem.TextBody);

        // Sem senha, a conta ainda não entra.
        var paciente = _factory.CreateApiClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await paciente.PostAsJsonAsync("/api/auth/login", new { email, password = TestData.Senha })).StatusCode);

        var (userId, token) = Convite(email);
        var conferido = await TestData.JsonAsync(await paciente.PostAsJsonAsync("/api/auth/invite/check", new { userId, token }));
        Assert.Equal("Paciente", Texto(conferido, "firstName"));
        Assert.Equal(clinica, conferido.GetProperty("clinicId").GetGuid());

        // Versão dos termos diferente da vigente: nada é gravado e o link continua valendo.
        var antiga = await paciente.PostAsJsonAsync("/api/auth/invite/accept", new { userId, token, password = TestData.Senha, termsVersion = "0.9" });
        Assert.Equal(HttpStatusCode.Conflict, antiga.StatusCode);
        var fraca = await paciente.PostAsJsonAsync("/api/auth/invite/accept", new { userId, token, password = "curta", termsVersion = TestData.VersaoTermos });
        Assert.Equal(HttpStatusCode.BadRequest, fraca.StatusCode);

        var aceite = await paciente.PostAsJsonAsync("/api/auth/invite/accept", new { userId, token, password = TestData.Senha, termsVersion = TestData.VersaoTermos });
        Assert.Equal(HttpStatusCode.OK, aceite.StatusCode);

        // Uso único.
        var deNovo = await paciente.PostAsJsonAsync("/api/auth/invite/accept", new { userId, token, password = "OutraSenha@2026", termsVersion = TestData.VersaoTermos });
        Assert.Equal(HttpStatusCode.BadRequest, deNovo.StatusCode);
        Assert.True((await TestData.JsonAsync(deNovo)).GetProperty("invalidLink").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await paciente.PostAsJsonAsync("/api/auth/invite/check", new { userId, token })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await paciente.PostAsJsonAsync("/api/auth/login", new { email, password = TestData.Senha })).StatusCode);
        var minha = await TestData.JsonAsync(await paciente.GetAsync("/api/patients/me"));
        Assert.Equal("active", Texto(minha, "access"));
        Assert.Equal("active", Texto(minha.GetProperty("consent"), "status"));

        // O paciente não vê a lista nem a ficha dos outros.
        Assert.Equal(HttpStatusCode.Forbidden, (await paciente.GetAsync("/api/patients")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await paciente.GetAsync($"/api/patients/{Texto(ficha, "id")}")).StatusCode);

        var acoes = (await AuditoriaAsync()).Select(a => a.Action).ToList();
        Assert.Contains("patient.created", acoes);
        Assert.Contains("auth.invite_sent", acoes);
        Assert.Contains("auth.invite_accepted", acoes);
        Assert.Contains("consent.accepted", acoes);
    }

    [Fact]
    public async Task Cadastro_valida_os_campos_e_recusa_cpf_ou_email_repetidos()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var recepcao = await ComPerfilAsync(clinica, Roles.Reception);
        var cpf = TestData.NovoCpf();
        await CadastrarAsync(recepcao, cpf, NovoEmail(), convite: false);

        async Task<(HttpStatusCode, string)> Tentar(object corpo)
        {
            var r = await recepcao.PostAsJsonAsync("/api/patients", corpo);
            var json = await TestData.JsonAsync(r);
            return (r.StatusCode, json.TryGetProperty("field", out var f) ? f.GetString()! : "");
        }

        var amanha = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(2)).ToString("yyyy-MM-dd");
        Assert.Equal((HttpStatusCode.BadRequest, "cpf"), await Tentar(Ficha("123.456.789-00", NovoEmail())));
        Assert.Equal((HttpStatusCode.BadRequest, "cpf"), await Tentar(Ficha("111.111.111-11", NovoEmail())));
        Assert.Equal((HttpStatusCode.BadRequest, "fullName"), await Tentar(Ficha(TestData.NovoCpf(), NovoEmail(), nome: "Mononimo")));
        Assert.Equal((HttpStatusCode.BadRequest, "birthDate"), await Tentar(Ficha(TestData.NovoCpf(), NovoEmail(), nascimento: amanha)));
        Assert.Equal((HttpStatusCode.Conflict, "cpf"), await Tentar(Ficha(Formatado(cpf), NovoEmail())));

        var emailEmUso = NovoEmail();
        await CadastrarAsync(recepcao, TestData.NovoCpf(), emailEmUso, convite: false);
        var cpfLivre = TestData.NovoCpf();
        Assert.Equal((HttpStatusCode.Conflict, "email"), await Tentar(Ficha(cpfLivre, emailEmUso)));

        // A tentativa com e-mail em uso não deixou ficha nem conta pela metade: o CPF continua livre.
        await CadastrarAsync(recepcao, cpfLivre, NovoEmail(), convite: false);
        var lista = await TestData.JsonAsync(await recepcao.GetAsync("/api/patients"));
        Assert.Equal(3, lista.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Busca_por_nome_ou_cpf_completo_e_filtro_de_termo_pendente()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var recepcao = await ComPerfilAsync(clinica, Roles.Reception);
        var cpf = TestData.NovoCpf();
        await recepcao.PostAsJsonAsync("/api/patients", Ficha(cpf, NovoEmail(), nome: "Joana Ficticia Prado", convite: false));
        await recepcao.PostAsJsonAsync("/api/patients", Ficha(TestData.NovoCpf(), NovoEmail(), nome: "Bruno Ficticio Lima", convite: false));
        // Cadastro pelo link da clínica: já nasce com o aceite.
        await TestData.CadastrarAsync(_factory, _factory.CreateApiClient(), clinicId: clinica);

        async Task<JsonElement> Buscar(string? texto, bool pendentes = false) =>
            await TestData.JsonAsync(await recepcao.PostAsJsonAsync("/api/patients/search", new { query = texto, pending = pendentes }));

        var todos = await TestData.JsonAsync(await recepcao.GetAsync("/api/patients"));
        Assert.Equal(3, todos.GetProperty("total").GetInt32());
        Assert.Equal(2, todos.GetProperty("consentPending").GetInt32());
        Assert.Equal(TestData.VersaoTermos, Texto(todos, "currentTermsVersion"));

        var porNome = await Buscar("joana");
        Assert.Equal("Joana Ficticia Prado", Texto(porNome.GetProperty("items")[0], "fullName"));
        Assert.Equal(1, porNome.GetProperty("total").GetInt32());

        Assert.Equal(1, (await Buscar(Formatado(cpf))).GetProperty("total").GetInt32());
        Assert.Equal(1, (await Buscar(cpf)).GetProperty("total").GetInt32());
        // Parte do CPF não acha: o número é criptografado e só o inteiro bate no índice cego.
        Assert.Equal(0, (await Buscar(cpf[..6])).GetProperty("total").GetInt32());

        var pendentes = await Buscar(null, pendentes: true);
        Assert.Equal(2, (await TestData.JsonAsync(await recepcao.GetAsync("/api/patients?pending=true"))).GetProperty("total").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await recepcao.PostAsJsonAsync("/api/patients/search", new { query = new string('a', 151) })).StatusCode);
        Assert.Equal(2, pendentes.GetProperty("total").GetInt32());
        Assert.All(pendentes.GetProperty("items").EnumerateArray(), p => Assert.Equal("pending", Texto(p.GetProperty("consent"), "status")));
    }

    [Fact]
    public async Task Permissoes_da_equipe_e_cpf_completo_auditado()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var recepcao = await ComPerfilAsync(clinica, Roles.Reception);
        var cpf = TestData.NovoCpf();
        var id = Texto(await CadastrarAsync(recepcao, cpf, NovoEmail(), convite: false), "id");

        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateApiClient().GetAsync("/api/patients")).StatusCode);

        // Médico sem 2FA não acessa; com 2FA consulta, mas não cadastra nem corrige.
        var medicoSem2fa = await ComPerfilAsync(clinica, Roles.Doctor);
        Assert.Equal(HttpStatusCode.Forbidden, (await medicoSem2fa.GetAsync("/api/patients")).StatusCode);
        var medico = await ComPerfilAsync(clinica, Roles.Doctor, ativar2fa: true);
        Assert.Equal(HttpStatusCode.OK, (await medico.GetAsync("/api/patients")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await medico.GetAsync($"/api/patients/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await medico.PostAsJsonAsync("/api/patients", Ficha(TestData.NovoCpf(), NovoEmail()))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await medico.PutAsJsonAsync($"/api/patients/{id}", Ficha(cpf, NovoEmail()))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await medico.PostAsync($"/api/patients/{id}/invite", null)).StatusCode);

        var admin = await ComPerfilAsync(clinica, Roles.Admin, ativar2fa: true);
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/patients", Ficha(TestData.NovoCpf(), NovoEmail(), convite: false))).StatusCode);

        // A lista e a ficha nunca trazem o CPF inteiro; o "Mostrar" traz e fica na auditoria.
        Assert.DoesNotContain(cpf, await (await medico.GetAsync("/api/patients")).Content.ReadAsStringAsync());
        var revelado = await medico.PostAsync($"/api/patients/{id}/cpf", null);
        Assert.Equal(HttpStatusCode.OK, revelado.StatusCode);
        Assert.Equal("no-store", revelado.Headers.CacheControl?.ToString());
        Assert.Equal(cpf, Texto(await TestData.JsonAsync(revelado), "cpf"));

        var visto = (await AuditoriaAsync()).Single(a => a.Action == "patient.cpf_viewed");
        Assert.Equal(Guid.Parse(id), visto.TargetId);
        Assert.Null(visto.Data);
        Assert.DoesNotContain(await AuditoriaAsync(), a => a.Data != null && a.Data.Contains(cpf[3..9]));
    }

    [Fact]
    public async Task Fichas_ficam_isoladas_por_clinica()
    {
        var clinicaA = await TestData.CriarClinicaAsync(_factory);
        var clinicaB = await TestData.CriarClinicaAsync(_factory);
        var recepcaoA = await ComPerfilAsync(clinicaA, Roles.Reception);
        var recepcaoB = await ComPerfilAsync(clinicaB, Roles.Reception);
        var cpf = TestData.NovoCpf();
        var id = Texto(await CadastrarAsync(recepcaoA, cpf, NovoEmail(), convite: false), "id");

        Assert.Equal(HttpStatusCode.NotFound, (await recepcaoB.GetAsync($"/api/patients/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await recepcaoB.PostAsync($"/api/patients/{id}/cpf", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await recepcaoB.PutAsJsonAsync($"/api/patients/{id}", Ficha(cpf, NovoEmail()))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await recepcaoB.PostAsync($"/api/patients/{id}/invite", null)).StatusCode);
        Assert.Equal(0, (await TestData.JsonAsync(await recepcaoB.PostAsJsonAsync("/api/patients/search", new { query = cpf }))).GetProperty("total").GetInt32());

        // O mesmo CPF em outra clínica é outro cadastro (decisão 8).
        await CadastrarAsync(recepcaoB, cpf, NovoEmail(), convite: false);
        Assert.Equal(1, (await TestData.JsonAsync(await recepcaoA.GetAsync("/api/patients"))).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Correcao_registra_os_campos_e_o_email_so_muda_com_o_convite_pendente()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var recepcao = await ComPerfilAsync(clinica, Roles.Reception);
        var emailErrado = NovoEmail();
        var cpf = TestData.NovoCpf();
        var id = Texto(await CadastrarAsync(recepcao, cpf, emailErrado), "id");
        var (userId, tokenAntigo) = Convite(emailErrado);

        var cpfCorreto = TestData.NovoCpf();
        var emailCerto = NovoEmail();
        var corrigida = await recepcao.PutAsJsonAsync($"/api/patients/{id}",
            new { fullName = "Paciente Ficticio Corrigido", cpf = cpfCorreto, birthDate = "1985-03-15", phone = "(11) 90000-0000", email = emailCerto });
        Assert.Equal(HttpStatusCode.OK, corrigida.StatusCode);
        var ficha = await TestData.JsonAsync(corrigida);
        Assert.Equal("Paciente Ficticio Corrigido", Texto(ficha, "fullName"));
        Assert.Equal(emailCerto, Texto(ficha, "email"));

        var auditoria = await AuditoriaAsync();
        Assert.Contains(auditoria, a => a.Action == "patient.cpf_corrected" && a.Data == null);
        Assert.Contains(auditoria, a => a.Action == "patient.updated" && a.Data == "nome,nascimento,email");

        // O convite do e-mail errado deixou de valer; o reenvio vai para o certo.
        var paciente = _factory.CreateApiClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await paciente.PostAsJsonAsync("/api/auth/invite/check", new { userId, token = tokenAntigo })).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await recepcao.PostAsync($"/api/patients/{id}/invite", null)).StatusCode);
        var (_, token) = Convite(emailCerto);
        Assert.Equal(HttpStatusCode.OK, (await paciente.PostAsJsonAsync("/api/auth/invite/accept",
            new { userId, token, password = TestData.Senha, termsVersion = TestData.VersaoTermos })).StatusCode);

        // Com o acesso criado, o e-mail não muda por aqui e não há convite a reenviar.
        var outroEmail = await recepcao.PutAsJsonAsync($"/api/patients/{id}",
            new { fullName = "Paciente Ficticio Corrigido", cpf = cpfCorreto, birthDate = "1985-03-15", phone = (string?)null, email = NovoEmail() });
        Assert.Equal(HttpStatusCode.Conflict, outroEmail.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await recepcao.PostAsync($"/api/patients/{id}/invite", null)).StatusCode);

        // Sem CPF e sem e-mail no pedido, ficam os atuais; o telefone pode ser apagado.
        var semTelefone = await recepcao.PutAsJsonAsync($"/api/patients/{id}",
            new { fullName = "Paciente Ficticio Corrigido", cpf = (string?)null, birthDate = "1985-03-15", phone = (string?)null, email = (string?)null });
        Assert.Equal(HttpStatusCode.OK, semTelefone.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await TestData.JsonAsync(semTelefone)).GetProperty("phone").ValueKind);
        Assert.Equal(cpfCorreto, Texto(await TestData.JsonAsync(await recepcao.PostAsync($"/api/patients/{id}/cpf", null)), "cpf"));
        Assert.Single(await AuditoriaAsync(), a => a.Action == "patient.cpf_corrected");
    }

    [Fact]
    public async Task Cadastro_pelo_link_da_clinica_pede_cpf_e_nascimento()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var client = _factory.CreateApiClient();
        var cpf = TestData.NovoCpf();
        object Pedido(string email, string? cpfDoPedido) =>
            new { fullName = "Paciente Link Teste", email, password = TestData.Senha, clinicId = clinica, cpf = cpfDoPedido, birthDate = TestData.Nascimento, termsVersion = TestData.VersaoTermos };

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/auth/register", Pedido(NovoEmail(), null))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/auth/register", Pedido(NovoEmail(), "123.456.789-00"))).StatusCode);

        var email = NovoEmail();
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/auth/register", Pedido(email, Formatado(cpf)))).StatusCode);

        // CPF já cadastrado na clínica: recusa sem dizer que o CPF é paciente dali, e sem deixar conta criada.
        var repetidoEmail = NovoEmail();
        var repetido = await client.PostAsJsonAsync("/api/auth/register", Pedido(repetidoEmail, cpf));
        Assert.Equal(HttpStatusCode.Conflict, repetido.StatusCode);
        Assert.DoesNotContain("CPF", Texto(await TestData.JsonAsync(repetido), "error"));
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.False(await db.Users.AnyAsync(u => u.Email == repetidoEmail));
            var user = await db.Users.SingleAsync(u => u.Email == email);
            user.EmailConfirmed = true;
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new { email, password = TestData.Senha })).StatusCode);
        var minha = await TestData.JsonAsync(await client.GetAsync("/api/patients/me"));
        Assert.Equal("Paciente Link Teste", Texto(minha, "fullName"));
        Assert.Equal(TestData.Nascimento, Texto(minha, "birthDate"));
        Assert.Equal("active", Texto(minha.GetProperty("consent"), "status"));
        Assert.DoesNotContain(cpf, minha.GetRawText());
    }

    [Fact]
    public async Task Ficha_de_conta_excluida_fica_so_para_consulta()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var recepcao = await ComPerfilAsync(clinica, Roles.Reception);
        var cpf = TestData.NovoCpf();
        var id = Texto(await CadastrarAsync(recepcao, cpf, NovoEmail(), convite: false), "id");

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var userId = await db.Patients.IgnoreQueryFilters().Where(p => p.Id == Guid.Parse(id)).Select(p => p.UserId).SingleAsync();
            var user = await db.Users.SingleAsync(u => u.Id == userId);
            user.IsActive = false;
            await db.SaveChangesAsync();
        }

        var ficha = await TestData.JsonAsync(await recepcao.GetAsync($"/api/patients/{id}"));
        Assert.Equal("deleted", Texto(ficha, "access"));
        Assert.Equal(JsonValueKind.Null, ficha.GetProperty("email").ValueKind);
        Assert.Equal(HttpStatusCode.Conflict, (await recepcao.PutAsJsonAsync($"/api/patients/{id}", Ficha(cpf, NovoEmail()))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await recepcao.PostAsync($"/api/patients/{id}/invite", null)).StatusCode);
        var lista = await TestData.JsonAsync(await recepcao.GetAsync("/api/patients?pending=true"));
        Assert.Equal(0, lista.GetProperty("total").GetInt32());
    }
}
