using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace telemed.Api.Tests;

public sealed class ConsentTests : IDisposable
{
    private readonly TelemedApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private static string Texto(JsonElement e, string nome) => e.GetProperty(nome).GetString()!;

    [Fact]
    public async Task Termos_vigentes_sao_publicos_e_so_da_clinica_pedida()
    {
        var client = _factory.CreateApiClient();
        var comTermos = await TestData.CriarClinicaAsync(_factory);
        var semTermos = await TestData.CriarClinicaAsync(_factory, comTermos: false);

        var resposta = await client.GetAsync($"/api/clinics/{comTermos}/terms/current");
        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        var termos = await TestData.JsonAsync(resposta);
        Assert.Equal("1.0", Texto(termos, "version"));
        Assert.Contains("Termos de teste", Texto(termos, "content"));

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/clinics/{semTermos}/terms/current")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/clinics/{Guid.NewGuid()}/terms/current")).StatusCode);
    }

    [Fact]
    public async Task Cadastro_exige_termos_publicados_e_a_versao_vigente()
    {
        var client = _factory.CreateApiClient();
        var semTermos = await TestData.CriarClinicaAsync(_factory, comTermos: false);
        var comTermos = await TestData.CriarClinicaAsync(_factory);
        object Pedido(Guid clinicId, string versao, string email) =>
            new { fullName = "Paciente Teste", email, password = TestData.Senha, clinicId, cpf = TestData.NovoCpf(), birthDate = TestData.Nascimento, termsVersion = versao };

        var semPublicar = await client.PostAsJsonAsync("/api/auth/register", Pedido(semTermos, "1.0", "a@exemplo.test"));
        Assert.Equal(HttpStatusCode.BadRequest, semPublicar.StatusCode);

        var versaoAntiga = await client.PostAsJsonAsync("/api/auth/register", Pedido(comTermos, "0.9", "b@exemplo.test"));
        Assert.Equal(HttpStatusCode.Conflict, versaoAntiga.StatusCode);
        Assert.Equal("1.0", Texto(await TestData.JsonAsync(versaoAntiga), "currentVersion"));

        // Nenhuma das tentativas criou conta.
        var login = await client.PostAsJsonAsync("/api/auth/login", new { email = "b@exemplo.test", password = TestData.Senha });
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
    }

    [Fact]
    public async Task Paciente_cadastrado_tem_aceite_e_pode_revogar_e_aceitar_de_novo()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var paciente = _factory.CreateApiClient();
        await TestData.EntrarComoPacienteAsync(_factory, paciente, clinica);

        var inicial = await TestData.JsonAsync(await paciente.GetAsync("/api/consent"));
        Assert.Equal("active", Texto(inicial, "status"));
        Assert.Equal("1.0", Texto(inicial, "acceptedVersion"));
        Assert.Equal(1, inicial.GetProperty("history").GetArrayLength());

        var revogar = await paciente.PostAsync("/api/consent/revoke", null);
        Assert.Equal(HttpStatusCode.OK, revogar.StatusCode);
        Assert.Equal("revoked", Texto(await TestData.JsonAsync(revogar), "status"));
        Assert.Equal(HttpStatusCode.Conflict, (await paciente.PostAsync("/api/consent/revoke", null)).StatusCode);

        var aceitar = await paciente.PostAsJsonAsync("/api/consent/accept", new { version = "1.0" });
        Assert.Equal(HttpStatusCode.OK, aceitar.StatusCode);
        var final = await TestData.JsonAsync(aceitar);
        Assert.Equal("active", Texto(final, "status"));
        var historico = final.GetProperty("history");
        Assert.Equal(2, historico.GetArrayLength());
        Assert.Equal(JsonValueKind.Null, historico[0].GetProperty("revokedAt").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, historico[1].GetProperty("revokedAt").ValueKind);

        // Aceitar de novo a mesma versão não duplica o registro.
        var repetido = await TestData.JsonAsync(await paciente.PostAsJsonAsync("/api/consent/accept", new { version = "1.0" }));
        Assert.Equal(2, repetido.GetProperty("history").GetArrayLength());
    }

    [Fact]
    public async Task Nova_versao_deixa_o_paciente_desatualizado_ate_aceitar()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var admin = _factory.CreateApiClient();
        await TestData.EntrarComoAdminAsync(_factory, admin, clinica);
        var paciente = _factory.CreateApiClient();
        await TestData.EntrarComoPacienteAsync(_factory, paciente, clinica);

        var publicar = await admin.PostAsJsonAsync("/api/admin/terms", new
        {
            version = "2.0",
            content = "Termos de teste da clínica, segunda versão.",
            changes = new[] { "Inclui as regras da teleconsulta por vídeo." }
        });
        Assert.Equal(HttpStatusCode.Created, publicar.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/admin/terms",
            new { version = "2.0", content = "Termos de teste da clínica, repetidos." })).StatusCode);

        var lista = await TestData.JsonAsync(await admin.GetAsync("/api/admin/terms"));
        Assert.Equal(["2.0", "1.0"], lista.EnumerateArray().Select(t => Texto(t, "version")));

        var status = await TestData.JsonAsync(await paciente.GetAsync("/api/consent"));
        Assert.Equal("outdated", Texto(status, "status"));
        Assert.Equal("2.0", Texto(status.GetProperty("currentTerms"), "version"));
        Assert.Equal("Inclui as regras da teleconsulta por vídeo.", status.GetProperty("currentTerms").GetProperty("changes")[0].GetString());

        var antiga = await paciente.PostAsJsonAsync("/api/consent/accept", new { version = "1.0" });
        Assert.Equal(HttpStatusCode.Conflict, antiga.StatusCode);
        Assert.Equal("2.0", Texto(await TestData.JsonAsync(antiga), "currentVersion"));

        var nova = await TestData.JsonAsync(await paciente.PostAsJsonAsync("/api/consent/accept", new { version = "2.0" }));
        Assert.Equal("active", Texto(nova, "status"));
        Assert.Equal("2.0", Texto(nova, "acceptedVersion"));
    }

    [Fact]
    public async Task Auditoria_registra_aceite_revogacao_e_publicacao_so_da_propria_clinica()
    {
        var clinicaA = await TestData.CriarClinicaAsync(_factory);
        var clinicaB = await TestData.CriarClinicaAsync(_factory);
        var adminA = _factory.CreateApiClient();
        await TestData.EntrarComoAdminAsync(_factory, adminA, clinicaA);
        var adminB = _factory.CreateApiClient();
        await TestData.EntrarComoAdminAsync(_factory, adminB, clinicaB);
        var paciente = _factory.CreateApiClient();
        await TestData.EntrarComoPacienteAsync(_factory, paciente, clinicaA);

        await paciente.PostAsync("/api/consent/revoke", null);
        await adminA.PostAsJsonAsync("/api/admin/terms", new { version = "1.1", content = "Termos de teste da clínica A, revisão." });

        var trilhaA = (await TestData.JsonAsync(await adminA.GetAsync("/api/admin/audit"))).EnumerateArray().ToList();
        var acoesA = trilhaA.Select(e => Texto(e, "action")).ToList();
        Assert.Equal("terms.published", acoesA[0]);
        Assert.Equal("consent.revoked", acoesA[1]);
        Assert.Equal(2, acoesA.Count(a => a == "consent.accepted")); // cadastros do admin A e do paciente; o do admin B não aparece
        Assert.All(trilhaA.Where(e => !Texto(e, "action").StartsWith("patient.")), e => Assert.Matches(@"^v\d", Texto(e, "data")));
        Assert.Equal(2, acoesA.Count(a => a == "patient.created")); // a ficha nasce com cada cadastro

        var trilhaB = (await TestData.JsonAsync(await adminB.GetAsync("/api/admin/audit"))).EnumerateArray().ToList();
        Assert.Equal(["consent.accepted", "patient.created"], trilhaB.Select(e => Texto(e, "action")).Order());
        Assert.DoesNotContain(trilhaB, e => trilhaA.Any(a => Texto(a, "targetId") == Texto(e, "targetId")));
    }

    [Fact]
    public async Task Rotas_respeitam_o_perfil_e_o_2FA()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);

        var anonimo = _factory.CreateApiClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonimo.GetAsync("/api/consent")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonimo.GetAsync("/api/admin/audit")).StatusCode);

        var paciente = _factory.CreateApiClient();
        await TestData.EntrarComoPacienteAsync(_factory, paciente, clinica);
        Assert.Equal(HttpStatusCode.Forbidden, (await paciente.GetAsync("/api/admin/audit")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await paciente.PostAsJsonAsync("/api/admin/terms",
            new { version = "9.0", content = "Tentativa de publicar termos sem ser admin." })).StatusCode);

        var medico = _factory.CreateApiClient();
        var emailMedico = await TestData.CadastrarAsync(_factory, medico, perfil: "Doctor", clinicId: clinica);
        await medico.PostAsJsonAsync("/api/auth/login", new { email = emailMedico, password = TestData.Senha });
        Assert.Equal(HttpStatusCode.Forbidden, (await medico.GetAsync("/api/consent")).StatusCode);

        // Admin sem 2FA não tem acesso clínico.
        var adminSem2fa = _factory.CreateApiClient();
        var emailAdmin = await TestData.CadastrarAsync(_factory, adminSem2fa, perfil: "Admin", clinicId: clinica);
        await adminSem2fa.PostAsJsonAsync("/api/auth/login", new { email = emailAdmin, password = TestData.Senha });
        Assert.Equal(HttpStatusCode.Forbidden, (await adminSem2fa.GetAsync("/api/admin/audit")).StatusCode);
    }
}
