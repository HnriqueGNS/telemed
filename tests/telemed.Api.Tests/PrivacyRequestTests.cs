using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using telemed.Application.Abstractions;
using telemed.Domain.Entities;
using telemed.Infrastructure.Identity;
using telemed.Infrastructure.Persistence;

namespace telemed.Api.Tests;

public sealed class PrivacyRequestTests : IDisposable
{
    // Dados fictícios.
    private const string CpfFicticio = "00000000191";
    private const string TelefoneFicticio = "11900000000";
    private const string Motivo = "Há uma consulta em andamento; refaça o pedido depois do retorno.";

    private readonly TelemedApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private static string Texto(JsonElement e, string nome) => e.GetProperty(nome).GetString()!;

    private sealed record Paciente(HttpClient Client, string Email, Guid UserId);

    private async Task<Paciente> PacienteAsync(Guid clinica)
    {
        var client = _factory.CreateApiClient();
        var email = await TestData.CadastrarAsync(_factory, client, clinicId: clinica);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new { email, password = TestData.Senha })).StatusCode);
        var me = await TestData.JsonAsync(await client.GetAsync("/api/auth/me"));
        return new Paciente(client, email, Guid.Parse(Texto(me, "id")));
    }

    private async Task<HttpClient> AdminAsync(Guid clinica)
    {
        var admin = _factory.CreateApiClient();
        await TestData.EntrarComoAdminAsync(_factory, admin, clinica);
        return admin;
    }

    private static async Task<Guid> PedirAsync(HttpClient client, string tipo)
    {
        var resposta = await client.PostAsJsonAsync("/api/privacy/requests", new { type = tipo });
        Assert.Equal(HttpStatusCode.Created, resposta.StatusCode);
        return Guid.Parse(Texto(await TestData.JsonAsync(resposta), "id"));
    }

    private async Task<List<AuditEntry>> AuditoriaAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.AuditEntries.IgnoreQueryFilters().OrderBy(a => a.OccurredAt).ToListAsync();
    }

    [Fact]
    public async Task Paciente_abre_um_pedido_por_tipo_com_prazo_de_15_dias()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var paciente = await PacienteAsync(clinica);

        var resposta = await paciente.Client.PostAsJsonAsync("/api/privacy/requests", new { type = "copy" });
        Assert.Equal(HttpStatusCode.Created, resposta.StatusCode);
        var pedido = await TestData.JsonAsync(resposta);
        Assert.Equal("open", Texto(pedido, "status"));
        var prazo = pedido.GetProperty("dueAt").GetDateTime() - pedido.GetProperty("requestedAt").GetDateTime();
        Assert.Equal(TimeSpan.FromDays(15), prazo);
        Assert.False(pedido.GetProperty("exportAvailable").GetBoolean());

        Assert.Equal(HttpStatusCode.Conflict, (await paciente.Client.PostAsJsonAsync("/api/privacy/requests", new { type = "copy" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await paciente.Client.PostAsJsonAsync("/api/privacy/requests", new { type = "correcao" })).StatusCode);
        await PedirAsync(paciente.Client, "deletion");

        var lista = await TestData.JsonAsync(await paciente.Client.GetAsync("/api/privacy/requests"));
        Assert.Equal(2, lista.GetArrayLength());

        var criados = (await AuditoriaAsync()).Where(a => a.Action == "privacy.request_created").ToList();
        Assert.Equal(["copy", "deletion"], criados.Select(a => a.Data).Order());
        Assert.All(criados, a => Assert.Equal(paciente.UserId, a.ActorUserId));
    }

    [Fact]
    public async Task Copia_so_sai_depois_de_liberada_e_vem_com_os_dados_da_conta()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var paciente = await PacienteAsync(clinica);
        await CriarFichaAsync(clinica, paciente.UserId);
        var admin = await AdminAsync(clinica);
        var id = await PedirAsync(paciente.Client, "copy");

        Assert.Equal(HttpStatusCode.Conflict, (await paciente.Client.GetAsync($"/api/privacy/requests/{id}/export")).StatusCode);

        var abertos = await TestData.JsonAsync(await admin.GetAsync("/api/admin/privacy-requests?status=open"));
        var item = Assert.Single(abertos.EnumerateArray());
        Assert.Equal(id, item.GetProperty("id").GetGuid());
        Assert.Equal(paciente.Email, Texto(item, "patientEmail"));
        Assert.False(item.GetProperty("overdue").GetBoolean());

        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/admin/privacy-requests/{id}/complete", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/admin/privacy-requests/{id}/complete", null)).StatusCode);

        // O aviso não leva os dados: só manda entrar na conta.
        var aviso = Assert.Single(_factory.Emails.Para(paciente.Email), m => m.Kind == "data-copy-ready");
        Assert.DoesNotContain(CpfFicticio, aviso.TextBody);
        Assert.Contains($"{TelemedApiFactory.FrontOrigin}/acesso", aviso.TextBody);

        // A equipe abre o CPF da ficha: a visualização entra na cópia, sem o IP de quem viu.
        var fichaId = Texto((await TestData.JsonAsync(await admin.GetAsync("/api/patients"))).GetProperty("items")[0], "id");
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/patients/{fichaId}/cpf", null)).StatusCode);

        var download = await paciente.Client.GetAsync($"/api/privacy/requests/{id}/export");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("application/json", download.Content.Headers.ContentType!.MediaType);
        Assert.StartsWith("meus-dados-telemed-", download.Content.Headers.ContentDisposition!.FileName!.Trim('"'));
        Assert.True(download.Headers.CacheControl!.NoStore);

        var copia = await TestData.JsonAsync(download);
        Assert.Equal("Clínica Teste", Texto(copia, "clinica"));
        Assert.Equal(paciente.Email, Texto(copia.GetProperty("conta"), "email"));
        Assert.Equal(CpfFicticio, Texto(copia.GetProperty("cadastro"), "cpf"));
        Assert.Equal(TelefoneFicticio, Texto(copia.GetProperty("cadastro"), "telefone"));
        Assert.Equal("1.0", Texto(copia.GetProperty("consentimentos")[0], "versao"));
        Assert.Equal("Atendido", Texto(copia.GetProperty("pedidos")[0], "situacao"));
        Assert.Contains(copia.GetProperty("registrosDeAcesso").EnumerateArray(), r => Texto(r, "acao") == "Aceite dos termos");
        Assert.Contains(copia.GetProperty("registrosDeAcesso").EnumerateArray(), r => Texto(r, "acao") == "Cadastro da ficha");
        var vista = copia.GetProperty("registrosDeAcesso").EnumerateArray().Single(r => Texto(r, "acao") == "Visualização do CPF pela equipe da clínica");
        Assert.Equal(JsonValueKind.Null, vista.GetProperty("ip").ValueKind);

        var lista = await TestData.JsonAsync(await paciente.Client.GetAsync("/api/privacy/requests"));
        Assert.True(lista[0].GetProperty("exportAvailable").GetBoolean());

        var auditoria = await AuditoriaAsync();
        Assert.Contains(auditoria, a => a.Action == "privacy.request_completed" && a.TargetId == id && a.Data == "copy");
        Assert.Contains(auditoria, a => a.Action == "privacy.export_downloaded" && a.TargetId == id && a.ActorUserId == paciente.UserId);
    }

    [Fact]
    public async Task Copia_vencida_nao_pode_mais_ser_baixada()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var paciente = await PacienteAsync(clinica);
        var admin = await AdminAsync(clinica);
        var id = await PedirAsync(paciente.Client, "copy");
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/admin/privacy-requests/{id}/complete", null)).StatusCode);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            using (db.UseClinicScope(clinica))
            {
                var pedido = await db.DataSubjectRequests.SingleAsync(r => r.Id == id);
                pedido.ExportAvailableUntil = DateTime.UtcNow.AddMinutes(-1);
                await db.SaveChangesAsync();
            }
        }

        Assert.Equal(HttpStatusCode.Gone, (await paciente.Client.GetAsync($"/api/privacy/requests/{id}/export")).StatusCode);
        // O pedido atendido não bloqueia um novo.
        await PedirAsync(paciente.Client, "copy");
    }

    [Fact]
    public async Task Recusa_exige_motivo_que_o_paciente_ve_mas_nao_vai_para_email_nem_auditoria()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var paciente = await PacienteAsync(clinica);
        var admin = await AdminAsync(clinica);
        var id = await PedirAsync(paciente.Client, "deletion");

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/admin/privacy-requests/{id}/refuse", new { reason = "curto" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"/api/admin/privacy-requests/{id}/refuse", new { reason = Motivo })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/admin/privacy-requests/{id}/complete", null)).StatusCode);

        var pedido = (await TestData.JsonAsync(await paciente.Client.GetAsync("/api/privacy/requests")))[0];
        Assert.Equal("refused", Texto(pedido, "status"));
        Assert.Equal(Motivo, Texto(pedido, "refusalReason"));

        var aviso = Assert.Single(_factory.Emails.Para(paciente.Email), m => m.Kind == "data-request-refused");
        Assert.DoesNotContain("consulta", aviso.TextBody);
        Assert.DoesNotContain(await AuditoriaAsync(), a => a.Data != null && a.Data.Contains("consulta"));
        var recusa = Assert.Single(await AuditoriaAsync(), a => a.Action == "privacy.request_refused");
        Assert.Equal("deletion", recusa.Data);

        // O motivo é gravado cifrado.
        using var cmd = _factory.Connection.CreateCommand();
        cmd.CommandText = "SELECT RefusalReason FROM DataSubjectRequests";
        Assert.DoesNotContain("consulta", (string)(await cmd.ExecuteScalarAsync())!);

        // A conta continua ativa.
        var login = await _factory.CreateApiClient().PostAsJsonAsync("/api/auth/login", new { email = paciente.Email, password = TestData.Senha });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Fact]
    public async Task Exclusao_anonimiza_a_conta_e_guarda_ficha_aceites_e_auditoria()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var paciente = await PacienteAsync(clinica);
        await CriarFichaAsync(clinica, paciente.UserId);
        var admin = await AdminAsync(clinica);
        var copia = await PedirAsync(paciente.Client, "copy");
        var exclusao = await PedirAsync(paciente.Client, "deletion");

        string carimboAntes;
        using (var scope = _factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByIdAsync(paciente.UserId.ToString()))!;
            carimboAntes = user.SecurityStamp!;
            await users.SetAuthenticationTokenAsync(user, "[AspNetUserStore]", "RecoveryCodes", "codigo-ficticio");
        }

        // Com a cópia em aberto, a exclusão espera.
        var cedo = await admin.PostAsync($"/api/admin/privacy-requests/{exclusao}/complete", null);
        Assert.Equal(HttpStatusCode.Conflict, cedo.StatusCode);
        Assert.Contains("cópia", Texto(await TestData.JsonAsync(cedo), "error"));

        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/admin/privacy-requests/{copia}/complete", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/admin/privacy-requests/{exclusao}/complete", null)).StatusCode);

        var aviso = Assert.Single(_factory.Emails.Para(paciente.Email), m => m.Kind == "account-deleted");
        Assert.DoesNotContain(CpfFicticio, aviso.TextBody);

        var login = await _factory.CreateApiClient().PostAsJsonAsync("/api/auth/login", new { email = paciente.Email, password = TestData.Senha });
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);

        // A sessão antiga só cai na próxima validação do cookie; até lá, não abre pedido nem baixa a cópia.
        Assert.Equal(HttpStatusCode.Unauthorized, (await paciente.Client.PostAsJsonAsync("/api/privacy/requests", new { type = "copy" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await paciente.Client.GetAsync($"/api/privacy/requests/{copia}/export")).StatusCode);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var user = await db.Users.SingleAsync(u => u.Id == paciente.UserId);
            Assert.False(user.IsActive);
            Assert.EndsWith("@anonimizado.invalid", user.Email);
            Assert.Equal(user.Email!.ToUpperInvariant(), user.NormalizedEmail);
            Assert.Equal("Conta excluída", user.FullName);
            Assert.Null(user.PasswordHash);
            Assert.False(user.TwoFactorEnabled);
            Assert.NotEqual(carimboAntes, user.SecurityStamp);
            Assert.False(await db.UserTokens.AnyAsync(t => t.UserId == paciente.UserId));

            var ficha = await db.Patients.IgnoreQueryFilters().SingleAsync(p => p.UserId == paciente.UserId);
            Assert.Equal(CpfFicticio, ficha.Cpf);
            Assert.Equal("Paciente Ficha Teste", ficha.FullName);
            Assert.Null(ficha.Phone);

            Assert.True(await db.Consents.IgnoreQueryFilters().AnyAsync(c => c.UserId == paciente.UserId));
        }

        var auditoria = await AuditoriaAsync();
        Assert.Contains(auditoria, a => a.Action == "privacy.account_anonymized" && a.TargetId == paciente.UserId);
        Assert.Contains(auditoria, a => a.Action == "consent.accepted" && a.ActorUserId == paciente.UserId);

        // O admin ainda identifica o pedido pela ficha; o e-mail fica livre para um novo cadastro.
        var atendidos = await TestData.JsonAsync(await admin.GetAsync("/api/admin/privacy-requests?status=completed"));
        Assert.All(atendidos.EnumerateArray(), p => Assert.Equal("Paciente Ficha Teste", Texto(p, "patientName")));
        var novo = await _factory.CreateApiClient().PostAsJsonAsync("/api/auth/register",
            new { fullName = "Paciente Novo", email = paciente.Email, password = TestData.Senha, clinicId = clinica, cpf = TestData.NovoCpf(), birthDate = TestData.Nascimento, termsVersion = TestData.VersaoTermos });
        Assert.Equal(HttpStatusCode.Created, novo.StatusCode);
    }

    [Fact]
    public async Task Pedidos_ficam_isolados_por_clinica_e_por_paciente()
    {
        var clinicaA = await TestData.CriarClinicaAsync(_factory);
        var clinicaB = await TestData.CriarClinicaAsync(_factory);
        var pacienteA = await PacienteAsync(clinicaA);
        var outroA = await PacienteAsync(clinicaA);
        var adminB = await AdminAsync(clinicaB);
        var id = await PedirAsync(pacienteA.Client, "copy");

        Assert.Equal(0, (await TestData.JsonAsync(await adminB.GetAsync("/api/admin/privacy-requests"))).GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.PostAsync($"/api/admin/privacy-requests/{id}/complete", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.PostAsJsonAsync($"/api/admin/privacy-requests/{id}/refuse", new { reason = Motivo })).StatusCode);

        // Outro paciente da mesma clínica não vê nem baixa o pedido.
        Assert.Equal(0, (await TestData.JsonAsync(await outroA.Client.GetAsync("/api/privacy/requests"))).GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await outroA.Client.GetAsync($"/api/privacy/requests/{id}/export")).StatusCode);

        // Perfis: o paciente não usa as rotas do admin, e o admin não abre pedido de paciente.
        Assert.Equal(HttpStatusCode.Forbidden, (await pacienteA.Client.GetAsync("/api/admin/privacy-requests")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await adminB.PostAsJsonAsync("/api/privacy/requests", new { type = "copy" })).StatusCode);
        var recepcao = _factory.CreateApiClient();
        var emailRecepcao = await TestData.CadastrarAsync(_factory, recepcao, perfil: Roles.Reception, clinicId: clinicaA);
        await recepcao.PostAsJsonAsync("/api/auth/login", new { email = emailRecepcao, password = TestData.Senha });
        Assert.Equal(HttpStatusCode.Forbidden, (await recepcao.GetAsync("/api/admin/privacy-requests")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateApiClient().GetAsync("/api/privacy/requests")).StatusCode);
    }

    [Fact]
    public async Task Banco_recusa_dois_pedidos_abertos_do_mesmo_tipo()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var paciente = await PacienteAsync(clinica);
        await PedirAsync(paciente.Client, "copy");

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        using (db.UseClinicScope(clinica))
        {
            db.DataSubjectRequests.Add(new DataSubjectRequest { UserId = paciente.UserId, Type = "copy", DueAt = DateTime.UtcNow.AddDays(15) });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
    }

    /// <summary>Troca a ficha criada no cadastro por dados fictícios conhecidos, para conferir a cópia e a exclusão.</summary>
    private async Task CriarFichaAsync(Guid clinica, Guid userId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var encryptor = scope.ServiceProvider.GetRequiredService<IFieldEncryptor>();
        using (db.UseClinicScope(clinica))
        {
            var ficha = await db.Patients.SingleAsync(p => p.UserId == userId);
            ficha.FullName = "Paciente Ficha Teste";
            ficha.Cpf = CpfFicticio;
            ficha.CpfHash = encryptor.BlindIndex(CpfFicticio);
            ficha.Phone = TelefoneFicticio;
            await db.SaveChangesAsync();
        }
    }
}
