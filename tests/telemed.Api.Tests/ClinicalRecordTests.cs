using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using telemed.Domain.Entities;
using telemed.Infrastructure.Identity;
using telemed.Infrastructure.Persistence;

namespace telemed.Api.Tests;

/// <summary>Prontuário (Etapa 6, spec prontuario). Dados fictícios; nenhum texto clínico real.</summary>
public sealed class ClinicalRecordTests : IDisposable
{
    private readonly TelemedApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private async Task<(Guid DoctorId, HttpClient Cliente)> MedicoAsync(Guid clinica, string nome)
    {
        var cliente = _factory.CreateApiClient();
        await TestData.EntrarComPerfilAsync(_factory, cliente, clinica, Roles.Doctor, ativar2fa: true);
        var userId = (await TestData.JsonAsync(await cliente.GetAsync("/api/auth/me"))).GetProperty("id").GetGuid();
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var doctor = new Doctor { UserId = userId, FullName = nome, Crm = Random.Shared.Next(1000, 999999).ToString(), CrmState = "SP", Specialty = "Clínica médica" };
        using (db.UseClinicScope(clinica))
        {
            db.Doctors.Add(doctor);
            await db.SaveChangesAsync();
        }

        return (doctor.Id, cliente);
    }

    private async Task<(Guid PatientId, HttpClient Cliente)> PacienteAsync(Guid clinica)
    {
        var cliente = _factory.CreateApiClient();
        var email = await TestData.CadastrarAsync(_factory, cliente, clinicId: clinica);
        Assert.Equal(HttpStatusCode.OK, (await cliente.PostAsJsonAsync("/api/auth/login", new { email, password = TestData.Senha })).StatusCode);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.Users.FirstAsync(u => u.Email == email);
        var patient = await db.Patients.IgnoreQueryFilters().FirstAsync(p => p.UserId == user.Id);
        return (patient.Id, cliente);
    }

    private async Task<Guid> ConsultaAsync(Guid clinica, Guid medico, Guid paciente, TimeSpan daquiA, string status = AppointmentStatuses.Confirmed)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var inicio = DateTime.UtcNow.Add(daquiA);
        var a = new Appointment
        {
            PatientId = paciente,
            DoctorId = medico,
            StartsAt = inicio,
            EndsAt = inicio.AddMinutes(30),
            Type = AppointmentTypes.Telehealth,
            Reason = AppointmentReasons.FollowUp,
            Status = status,
            CreatedByUserId = Guid.NewGuid()
        };
        using (db.UseClinicScope(clinica))
        {
            db.Appointments.Add(a);
            await db.SaveChangesAsync();
        }

        return a.Id;
    }

    private static async Task<JsonElement> OkJsonAsync(HttpResponseMessage resposta, HttpStatusCode esperado = HttpStatusCode.OK)
    {
        Assert.Equal(esperado, resposta.StatusCode);
        return await TestData.JsonAsync(resposta);
    }

    private static readonly object Evolucao = new
    {
        subjective = "Texto fictício: queixa de teste.",
        objective = "Texto fictício: exame de teste.",
        assessment = "Texto fictício: avaliação de teste.",
        plan = "Texto fictício: plano de teste.",
        cid10 = "z00.0"
    };

    [Fact]
    public async Task Evolucao_rascunho_finaliza_adendo_e_acesso_so_com_vinculo()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var (medico, cliMedico) = await MedicoAsync(clinica, "Dra. Autora Teste");
        var (outro, cliOutro) = await MedicoAsync(clinica, "Dr. Colega Teste");
        var (_, cliSemVinculo) = await MedicoAsync(clinica, "Dr. Sem Vínculo Teste");
        var recepcao = _factory.CreateApiClient();
        await TestData.EntrarComPerfilAsync(_factory, recepcao, clinica, Roles.Reception, ativar2fa: false);
        var admin = _factory.CreateApiClient();
        await TestData.EntrarComoAdminAsync(_factory, admin, clinica);
        var (paciente, cliPaciente) = await PacienteAsync(clinica);

        var agora = await ConsultaAsync(clinica, medico, paciente, TimeSpan.FromMinutes(5));
        var futura = await ConsultaAsync(clinica, medico, paciente, TimeSpan.FromDays(3));
        var cancelada = await ConsultaAsync(clinica, medico, paciente, TimeSpan.FromMinutes(-60), AppointmentStatuses.Cancelled);
        // O colega tem consulta marcada com o paciente: vínculo.
        await ConsultaAsync(clinica, outro, paciente, TimeSpan.FromDays(5));

        // Ainda não há evolução; consulta futura (mais de 15 min) e cancelada não aceitam escrita.
        Assert.Equal(HttpStatusCode.NoContent, (await cliMedico.GetAsync($"/api/appointments/{agora}/note")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await cliMedico.PutAsJsonAsync($"/api/appointments/{futura}/note", Evolucao)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await cliMedico.PutAsJsonAsync($"/api/appointments/{cancelada}/note", Evolucao)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await cliMedico.PutAsJsonAsync($"/api/appointments/{agora}/note", new { cid10 = "XYZ" })).StatusCode);
        // Finalizar sem nada escrito: recusado.
        Assert.Equal(HttpStatusCode.BadRequest, (await cliMedico.PostAsync($"/api/appointments/{agora}/note/finalize", null)).StatusCode);
        // Só o médico da consulta escreve a evolução dela.
        Assert.Equal(HttpStatusCode.NotFound, (await cliOutro.PutAsJsonAsync($"/api/appointments/{agora}/note", Evolucao)).StatusCode);

        var rascunho = await OkJsonAsync(await cliMedico.PutAsJsonAsync($"/api/appointments/{agora}/note", Evolucao));
        Assert.Equal("draft", rascunho.GetProperty("status").GetString());
        Assert.Equal("Z00.0", rascunho.GetProperty("cid10").GetString());
        var notaId = rascunho.GetProperty("id").GetGuid();

        // Rascunho: o autor vê, o colega não (nem para adendo).
        var doAutor = await OkJsonAsync(await cliMedico.GetAsync($"/api/patients/{paciente}/record"));
        Assert.Single(doAutor.GetProperty("notes").EnumerateArray());
        var doColega = await OkJsonAsync(await cliOutro.GetAsync($"/api/patients/{paciente}/record"));
        Assert.Empty(doColega.GetProperty("notes").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await cliOutro.PostAsJsonAsync($"/api/clinical-notes/{notaId}/addenda", new { text = "Adendo fictício." })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await cliMedico.PostAsJsonAsync($"/api/clinical-notes/{notaId}/addenda", new { text = "Adendo fictício." })).StatusCode);

        // Sem vínculo, recepção, admin e o próprio paciente: nada clínico.
        Assert.Equal(HttpStatusCode.NotFound, (await cliSemVinculo.GetAsync($"/api/patients/{paciente}/record")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await recepcao.GetAsync($"/api/patients/{paciente}/record")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync($"/api/patients/{paciente}/record")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await cliPaciente.GetAsync($"/api/patients/{paciente}/record")).StatusCode);

        // Finalizada: não muda mais; correções viram adendos, inclusive de colega com vínculo.
        var final = await OkJsonAsync(await cliMedico.PostAsync($"/api/appointments/{agora}/note/finalize", null));
        Assert.Equal("final", final.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await cliMedico.PutAsJsonAsync($"/api/appointments/{agora}/note", Evolucao)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await cliMedico.PostAsync($"/api/appointments/{agora}/note/finalize", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await cliOutro.PostAsJsonAsync($"/api/clinical-notes/{notaId}/addenda", new { text = "   " })).StatusCode);
        await OkJsonAsync(await cliOutro.PostAsJsonAsync($"/api/clinical-notes/{notaId}/addenda", new { text = "Adendo fictício do colega." }), HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.NotFound, (await cliSemVinculo.PostAsJsonAsync($"/api/clinical-notes/{notaId}/addenda", new { text = "Adendo." })).StatusCode);

        // Resumo do paciente: cada gravação é uma versão; a tela mostra a última.
        await OkJsonAsync(await cliMedico.PutAsJsonAsync($"/api/patients/{paciente}/record/summary", new { allergies = "Alergia fictícia A" }));
        var resumo = await OkJsonAsync(await cliOutro.PutAsJsonAsync($"/api/patients/{paciente}/record/summary", new { allergies = "Alergia fictícia B", medications = "Remédio fictício" }));
        Assert.Equal("Dr. Colega Teste", resumo.GetProperty("doctorName").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await cliSemVinculo.PutAsJsonAsync($"/api/patients/{paciente}/record/summary", new { allergies = "x" })).StatusCode);

        var prontuario = await OkJsonAsync(await cliOutro.GetAsync($"/api/patients/{paciente}/record"));
        Assert.Equal("Alergia fictícia B", prontuario.GetProperty("summary").GetProperty("allergies").GetString());
        var nota = Assert.Single(prontuario.GetProperty("notes").EnumerateArray());
        Assert.False(nota.GetProperty("mine").GetBoolean());
        Assert.Equal("Dra. Autora Teste", nota.GetProperty("doctorName").GetString());
        Assert.Equal("Adendo fictício do colega.", Assert.Single(nota.GetProperty("addenda").EnumerateArray()).GetProperty("text").GetString());

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(2, await db.ClinicalSummaries.IgnoreQueryFilters().CountAsync(s => s.PatientId == paciente));

        // No banco, o texto clínico fica cifrado.
        var conexao = db.Database.GetDbConnection();
        await using (var cmd = conexao.CreateCommand())
        {
            if (conexao.State != System.Data.ConnectionState.Open) await conexao.OpenAsync();
            cmd.CommandText = $"SELECT \"Subjective\" || '|' || \"Cid10\" FROM \"ClinicalNotes\" WHERE \"Id\" = '{notaId}'";
            var bruto = (string)(await cmd.ExecuteScalarAsync())!;
            Assert.DoesNotContain("fictício", bruto);
            Assert.DoesNotContain("Z00", bruto);
        }

        // Auditoria: leituras e escritas, sem conteúdo clínico.
        var auditoria = await db.AuditEntries.IgnoreQueryFilters().Where(a => a.Action.StartsWith("record.")).ToListAsync();
        Assert.Contains(auditoria, a => a.Action == "record.viewed" && a.TargetId == paciente);
        Assert.Contains(auditoria, a => a.Action == "record.note_saved" && a.TargetId == notaId);
        Assert.Contains(auditoria, a => a.Action == "record.note_finalized" && a.TargetId == notaId);
        Assert.Contains(auditoria, a => a.Action == "record.addendum_added" && a.TargetId == notaId);
        Assert.Contains(auditoria, a => a.Action == "record.summary_updated" && a.TargetId == paciente);
        Assert.All(auditoria, a => Assert.Null(a.Data));
    }

    [Fact]
    public async Task Copia_dos_dados_traz_o_prontuario_finalizado_sem_rascunhos_e_outra_clinica_nao_ve()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var (medico, cliMedico) = await MedicoAsync(clinica, "Dra. Autora Teste");
        var (paciente, cliPaciente) = await PacienteAsync(clinica);
        var finalizada = await ConsultaAsync(clinica, medico, paciente, TimeSpan.FromMinutes(-30), AppointmentStatuses.Completed);
        var rascunho = await ConsultaAsync(clinica, medico, paciente, TimeSpan.FromMinutes(0));
        await OkJsonAsync(await cliMedico.PutAsJsonAsync($"/api/appointments/{finalizada}/note", Evolucao));
        await OkJsonAsync(await cliMedico.PostAsync($"/api/appointments/{finalizada}/note/finalize", null));
        await OkJsonAsync(await cliMedico.PutAsJsonAsync($"/api/appointments/{rascunho}/note", new { subjective = "Rascunho fictício" }));
        await OkJsonAsync(await cliMedico.PutAsJsonAsync($"/api/patients/{paciente}/record/summary", new { allergies = "Alergia fictícia" }));

        // Médico de outra clínica não acha nem o paciente nem a consulta.
        var outraClinica = await TestData.CriarClinicaAsync(_factory);
        var (_, cliDeFora) = await MedicoAsync(outraClinica, "Dr. De Fora");
        Assert.Equal(HttpStatusCode.NotFound, (await cliDeFora.GetAsync($"/api/patients/{paciente}/record")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await cliDeFora.PutAsJsonAsync($"/api/appointments/{finalizada}/note", Evolucao)).StatusCode);

        var pedido = await OkJsonAsync(await cliPaciente.PostAsJsonAsync("/api/privacy/requests", new { type = "copy" }), HttpStatusCode.Created);
        var id = pedido.GetProperty("id").GetGuid();
        var admin = _factory.CreateApiClient();
        await TestData.EntrarComoAdminAsync(_factory, admin, clinica);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/admin/privacy-requests/{id}/complete", null)).StatusCode);

        var copia = await OkJsonAsync(await cliPaciente.GetAsync($"/api/privacy/requests/{id}/export"));
        var pront = copia.GetProperty("prontuario");
        Assert.Equal("Alergia fictícia", pront.GetProperty("resumo").GetProperty("alergias").GetString());
        var evolucao = Assert.Single(pront.GetProperty("evolucoes").EnumerateArray());
        Assert.Equal("Texto fictício: plano de teste.", evolucao.GetProperty("plano").GetString());
        Assert.Equal("Teleconsulta", evolucao.GetProperty("tipo").GetString());
        Assert.DoesNotContain("Rascunho fictício", copia.GetRawText());
    }
}
