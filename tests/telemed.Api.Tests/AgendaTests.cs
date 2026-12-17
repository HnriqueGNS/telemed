using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using telemed.Api.Services;
using telemed.Domain.Entities;
using telemed.Infrastructure.Identity;
using telemed.Infrastructure.Persistence;

namespace telemed.Api.Tests;

/// <summary>Agenda e agendamento (Etapa 4, spec agenda). Dados fictícios.</summary>
public sealed class AgendaTests : IDisposable
{
    private readonly TelemedApiFactory _factory = new();
    private static readonly TimeZoneInfo Brasilia = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");

    public void Dispose() => _factory.Dispose();

    private static string Hoje(int dias = 0) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Brasilia)).AddDays(dias).ToString("yyyy-MM-dd");

    private static readonly object GradeManha = new
    {
        slotMinutes = 30,
        offersTelehealth = true,
        offersInPerson = true,
        rules = Enumerable.Range(0, 7).Select(d => new { dayOfWeek = d, start = "08:00", end = "12:00" }).ToArray()
    };

    private async Task<HttpClient> EquipeAsync(Guid clinica, string perfil = Roles.Reception)
    {
        var client = _factory.CreateApiClient();
        await TestData.EntrarComPerfilAsync(_factory, client, clinica, perfil, ativar2fa: perfil != Roles.Reception);
        return client;
    }

    /// <summary>Médico com ficha ligada à conta logada (perfil Doctor), ou só a ficha (sem conta logada).</summary>
    private async Task<(Guid DoctorId, HttpClient? Cliente)> MedicoAsync(Guid clinica, bool comConta = false, string nome = "Medico Agenda Teste")
    {
        HttpClient? cliente = null;
        Guid userId;
        using var scope = _factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        if (comConta)
        {
            cliente = _factory.CreateApiClient();
            await TestData.EntrarComPerfilAsync(_factory, cliente, clinica, Roles.Doctor, ativar2fa: true);
            userId = (await TestData.JsonAsync(await cliente.GetAsync("/api/auth/me"))).GetProperty("id").GetGuid();
        }
        else
        {
            var user = new ApplicationUser { UserName = $"medico.{Guid.NewGuid():N}@exemplo.test", Email = $"medico.{Guid.NewGuid():N}@exemplo.test", FullName = nome, ClinicId = clinica };
            await users.CreateAsync(user);
            await users.AddToRoleAsync(user, Roles.Doctor);
            userId = user.Id;
        }

        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var doctor = new Doctor { UserId = userId, FullName = nome, Crm = Random.Shared.Next(1000, 999999).ToString(), CrmState = "SP", Specialty = "Clínica médica" };
        using (db.UseClinicScope(clinica))
        {
            db.Doctors.Add(doctor);
            await db.SaveChangesAsync();
        }

        return (doctor.Id, cliente);
    }

    private async Task<(Guid PatientId, string Email, HttpClient Cliente)> PacienteAsync(Guid clinica)
    {
        var cliente = _factory.CreateApiClient();
        var email = await TestData.CadastrarAsync(_factory, cliente, clinicId: clinica);
        Assert.Equal(HttpStatusCode.OK, (await cliente.PostAsJsonAsync("/api/auth/login", new { email, password = TestData.Senha })).StatusCode);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.Users.FirstAsync(u => u.Email == email);
        var patient = await db.Patients.IgnoreQueryFilters().FirstAsync(p => p.UserId == user.Id);
        return (patient.Id, email, cliente);
    }

    private static async Task<List<DateTimeOffset>> HorariosAsync(HttpClient c, string url)
    {
        var resposta = await c.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        return (await TestData.JsonAsync(resposta)).EnumerateArray().Select(e => e.GetDateTimeOffset()).ToList();
    }

    private static async Task<JsonElement> OkJsonAsync(HttpResponseMessage resposta, HttpStatusCode esperado = HttpStatusCode.OK)
    {
        Assert.Equal(esperado, resposta.StatusCode);
        return await TestData.JsonAsync(resposta);
    }

    private static object Marcacao(Guid medico, DateTimeOffset inicio, Guid? paciente = null, string tipo = "telehealth") =>
        new { patientId = paciente, doctorId = medico, startsAt = inicio, type = tipo, reason = "first_visit" };

    [Fact]
    public async Task Grade_bloqueio_e_permissoes_definem_os_horarios_livres()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var recepcao = await EquipeAsync(clinica);
        var (medico, medicoCliente) = await MedicoAsync(clinica, comConta: true);

        Assert.Equal(HttpStatusCode.BadRequest, (await recepcao.PutAsJsonAsync($"/api/doctors/{medico}/schedule", new { slotMinutes = 25, offersTelehealth = true, offersInPerson = true, rules = Array.Empty<object>() })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await recepcao.PutAsJsonAsync($"/api/doctors/{medico}/schedule", new { slotMinutes = 30, offersTelehealth = false, offersInPerson = false, rules = Array.Empty<object>() })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await recepcao.PutAsJsonAsync($"/api/doctors/{medico}/schedule", new
        {
            slotMinutes = 30, offersTelehealth = true, offersInPerson = true,
            rules = new[] { new { dayOfWeek = 1, start = "08:00", end = "12:00" }, new { dayOfWeek = 1, start = "11:00", end = "13:00" } }
        })).StatusCode);

        var grade = await OkJsonAsync(await recepcao.PutAsJsonAsync($"/api/doctors/{medico}/schedule", GradeManha));
        Assert.Equal(7, grade.GetProperty("rules").GetArrayLength());

        // O médico consulta a própria grade, mas não edita.
        Assert.Equal(HttpStatusCode.OK, (await medicoCliente!.GetAsync($"/api/doctors/{medico}/schedule")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await medicoCliente.PutAsJsonAsync($"/api/doctors/{medico}/schedule", GradeManha)).StatusCode);

        var horarios = await HorariosAsync(recepcao, $"/api/doctors/{medico}/slots?from={Hoje(1)}&to={Hoje(3)}&type=telehealth");
        Assert.Equal(24, horarios.Count); // 3 dias x 8 horários de 30 min entre 8h e 12h
        Assert.All(horarios, h =>
        {
            var local = TimeZoneInfo.ConvertTime(h, Brasilia);
            Assert.InRange(local.Hour, 8, 11);
            Assert.Contains(local.Minute, new[] { 0, 30 });
        });

        // Bloqueio de amanhã: o dia some.
        var bloqueio = await OkJsonAsync(await recepcao.PostAsJsonAsync($"/api/doctors/{medico}/blocks", new { startDate = Hoje(1), endDate = Hoje(1) }), HttpStatusCode.Created);
        Assert.Equal(16, (await HorariosAsync(recepcao, $"/api/doctors/{medico}/slots?from={Hoje(1)}&to={Hoje(3)}&type=telehealth")).Count);
        Assert.Equal(HttpStatusCode.BadRequest, (await recepcao.PostAsJsonAsync($"/api/doctors/{medico}/blocks", new { startDate = Hoje(-5), endDate = Hoje(-2) })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await recepcao.DeleteAsync($"/api/doctors/{medico}/blocks/{bloqueio.GetProperty("id").GetGuid()}")).StatusCode);
        Assert.Equal(24, (await HorariosAsync(recepcao, $"/api/doctors/{medico}/slots?from={Hoje(1)}&to={Hoje(3)}&type=telehealth")).Count);

        // Tipo que o médico não atende e consulta longa demais.
        await recepcao.PutAsJsonAsync($"/api/doctors/{medico}/schedule", new { slotMinutes = 60, offersTelehealth = false, offersInPerson = true, rules = new[] { new { dayOfWeek = 2, start = "14:00", end = "16:30" } } });
        Assert.Equal(HttpStatusCode.NotFound, (await recepcao.GetAsync($"/api/doctors/{medico}/slots?from={Hoje(1)}&to={Hoje(7)}&type=telehealth")).StatusCode);
        var tercas = await HorariosAsync(recepcao, $"/api/doctors/{medico}/slots?from={Hoje(1)}&to={Hoje(7)}&type=in_person");
        Assert.Equal(2, tercas.Count); // 14h e 15h; 16h não cabe até 16h30
        Assert.Equal(HttpStatusCode.BadRequest, (await recepcao.GetAsync($"/api/doctors/{medico}/slots?from={Hoje(0)}&to={Hoje(90)}&type=in_person")).StatusCode);
    }

    [Fact]
    public async Task Paciente_agenda_com_os_limites_e_sem_conflito()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var recepcao = await EquipeAsync(clinica);
        var (medico, _) = await MedicoAsync(clinica);
        await OkJsonAsync(await recepcao.PutAsJsonAsync($"/api/doctors/{medico}/schedule", GradeManha));
        var (_, _, paciente) = await PacienteAsync(clinica);
        var (_, _, outro) = await PacienteAsync(clinica);

        var medicos = await OkJsonAsync(await paciente.GetAsync("/api/my/doctors"));
        Assert.Equal(medico, medicos[0].GetProperty("id").GetGuid());
        Assert.False(medicos[0].TryGetProperty("email", out _));

        var livres = await HorariosAsync(paciente, $"/api/my/doctors/{medico}/slots?from={Hoje(2)}&to={Hoje(5)}&type=telehealth");
        Assert.All(livres, h => Assert.True(h > DateTimeOffset.UtcNow.AddHours(2)));

        var marcada = await OkJsonAsync(await paciente.PostAsJsonAsync("/api/my/appointments", Marcacao(medico, livres[0])), HttpStatusCode.Created);
        Assert.Equal("confirmed", marcada.GetProperty("status").GetString());
        Assert.Equal("Medico Agenda Teste", marcada.GetProperty("doctorName").GetString());

        // O horário sai da lista e outro paciente não consegue marcar nele.
        Assert.DoesNotContain(livres[0], await HorariosAsync(outro, $"/api/my/doctors/{medico}/slots?from={Hoje(2)}&to={Hoje(5)}&type=telehealth"));
        Assert.Equal(HttpStatusCode.Conflict, (await outro.PostAsJsonAsync("/api/my/appointments", Marcacao(medico, livres[0]))).StatusCode);

        // Fora da grade, menos de 2 h e mais de 60 dias.
        Assert.Equal(HttpStatusCode.Conflict, (await outro.PostAsJsonAsync("/api/my/appointments", Marcacao(medico, livres[0].AddMinutes(10)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await outro.PostAsJsonAsync("/api/my/appointments", Marcacao(medico, DateTimeOffset.UtcNow.AddMinutes(30)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await outro.PostAsJsonAsync("/api/my/appointments", Marcacao(medico, DateTimeOffset.UtcNow.AddDays(70)))).StatusCode);

        // No máximo 3 consultas futuras.
        await OkJsonAsync(await paciente.PostAsJsonAsync("/api/my/appointments", Marcacao(medico, livres[1])), HttpStatusCode.Created);
        await OkJsonAsync(await paciente.PostAsJsonAsync("/api/my/appointments", Marcacao(medico, livres[2])), HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.Conflict, (await paciente.PostAsJsonAsync("/api/my/appointments", Marcacao(medico, livres[3]))).StatusCode);

        // Cancelar com mais de 24 h libera o horário; motivo fora da lista é recusado.
        var id = marcada.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.BadRequest, (await paciente.PostAsJsonAsync($"/api/my/appointments/{id}/cancel", new { reason = "texto livre" })).StatusCode);
        var cancelada = await OkJsonAsync(await paciente.PostAsJsonAsync($"/api/my/appointments/{id}/cancel", new { reason = "schedule_conflict" }));
        Assert.Equal("cancelled", cancelada.GetProperty("status").GetString());
        await OkJsonAsync(await outro.PostAsJsonAsync("/api/my/appointments", Marcacao(medico, livres[0])), HttpStatusCode.Created);

        // Remarcar pelo paciente mantém confirmada.
        var segunda = (await OkJsonAsync(await paciente.GetAsync("/api/my/appointments"))).EnumerateArray().First(a => a.GetProperty("status").GetString() == "confirmed");
        var remarcada = await OkJsonAsync(await paciente.PostAsJsonAsync($"/api/my/appointments/{segunda.GetProperty("id").GetGuid()}/reschedule", new { startsAt = livres[4] }));
        Assert.Equal("confirmed", remarcada.GetProperty("status").GetString());
        Assert.Equal(livres[4], remarcada.GetProperty("startsAt").GetDateTimeOffset());

        // Sem consentimento vigente: não agenda nem remarca, mas cancela.
        Assert.Equal(HttpStatusCode.OK, (await paciente.PostAsync("/api/consent/revoke", null)).StatusCode);
        var semTermos = await paciente.PostAsJsonAsync("/api/my/appointments", Marcacao(medico, livres[5]));
        Assert.Equal(HttpStatusCode.Forbidden, semTermos.StatusCode);
        Assert.True((await TestData.JsonAsync(semTermos)).GetProperty("consentRequired").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await paciente.PostAsJsonAsync($"/api/my/appointments/{remarcada.GetProperty("id").GetGuid()}/reschedule", new { startsAt = livres[6] })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await paciente.PostAsJsonAsync($"/api/my/appointments/{remarcada.GetProperty("id").GetGuid()}/cancel", new { reason = "other" })).StatusCode);

        // Paciente não entra nas rotas da equipe.
        Assert.Equal(HttpStatusCode.Forbidden, (await paciente.GetAsync($"/api/appointments?from={Hoje()}&to={Hoje(5)}")).StatusCode);
    }

    [Fact]
    public async Task Clinica_marca_aguardando_confirmacao_e_o_paciente_confirma_com_e_mail_sem_dados_de_saude()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var recepcao = await EquipeAsync(clinica);
        var (medico, _) = await MedicoAsync(clinica, nome: "Doutora Especialidade Sigilosa");
        await OkJsonAsync(await recepcao.PutAsJsonAsync($"/api/doctors/{medico}/schedule", GradeManha));
        var (pacienteId, email, paciente) = await PacienteAsync(clinica);

        // A equipe marca dentro das próximas 24 h (sem o limite do paciente).
        var emailsAntes = _factory.Emails.Para(email).Count;
        var proximos = await HorariosAsync(recepcao, $"/api/doctors/{medico}/slots?from={Hoje()}&to={Hoje(1)}&type=in_person");
        var cedo = proximos.First(h => h > DateTimeOffset.UtcNow);
        Assert.True(cedo < DateTimeOffset.UtcNow.AddHours(24));
        var marcada = await OkJsonAsync(await recepcao.PostAsJsonAsync("/api/appointments", Marcacao(medico, cedo, pacienteId, "in_person")), HttpStatusCode.Created);
        Assert.Equal("awaiting_confirmation", marcada.GetProperty("status").GetString());
        var id = marcada.GetProperty("id").GetGuid();

        var mensagem = _factory.Emails.Para(email)[^1];
        Assert.Contains("consulta presencial", mensagem.TextBody);
        Assert.Contains("/consultas", mensagem.TextBody);
        Assert.DoesNotContain("Sigilosa", mensagem.TextBody);
        Assert.DoesNotContain("Clínica médica", mensagem.TextBody);
        Assert.DoesNotContain("Primeira", mensagem.TextBody);

        // Conflito de paciente: o mesmo paciente não tem duas consultas no mesmo horário, mesmo com outro médico.
        var (medico2, _) = await MedicoAsync(clinica, nome: "Outro Medico Teste");
        await OkJsonAsync(await recepcao.PutAsJsonAsync($"/api/doctors/{medico2}/schedule", GradeManha));
        Assert.Equal(HttpStatusCode.Conflict, (await recepcao.PostAsJsonAsync("/api/appointments", Marcacao(medico2, cedo, pacienteId))).StatusCode);

        // O paciente confirma, mas com menos de 24 h não cancela nem remarca; a recepção pode.
        Assert.Equal("confirmed", (await OkJsonAsync(await paciente.PostAsync($"/api/my/appointments/{id}/confirm", null))).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await paciente.PostAsJsonAsync($"/api/my/appointments/{id}/cancel", new { reason = "other" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await paciente.PostAsJsonAsync($"/api/my/appointments/{id}/reschedule", new { startsAt = proximos[^1] })).StatusCode);

        var depois = (await HorariosAsync(recepcao, $"/api/doctors/{medico}/slots?from={Hoje(3)}&to={Hoje(3)}&type=in_person"))[0];
        var remarcada = await OkJsonAsync(await recepcao.PostAsJsonAsync($"/api/appointments/{id}/reschedule", new { startsAt = depois }));
        Assert.Equal("awaiting_confirmation", remarcada.GetProperty("status").GetString());
        Assert.Equal(emailsAntes + 2, _factory.Emails.Para(email).Count); // marcada e remarcada
        Assert.Equal(HttpStatusCode.OK, (await recepcao.PostAsJsonAsync($"/api/appointments/{id}/cancel", new { reason = "clinic_request" })).StatusCode);
        var cancelamento = _factory.Emails.Para(email)[^1];
        Assert.Equal("Uma consulta sua foi cancelada no Telemed", cancelamento.Subject);
        Assert.DoesNotContain("Pedido", cancelamento.TextBody);
        Assert.DoesNotContain("Sigilosa", cancelamento.TextBody);
        Assert.Equal(HttpStatusCode.Conflict, (await recepcao.PostAsJsonAsync($"/api/appointments/{id}/cancel", new { reason = "clinic_request" })).StatusCode);

        using var scope = _factory.Services.CreateScope();
        var acoes = await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditEntries.IgnoreQueryFilters()
            .Where(a => a.TargetId == id).Select(a => a.Action).ToListAsync();
        Assert.Equal(new[] { "appointment.cancelled", "appointment.confirmed", "appointment.created", "appointment.rescheduled" }, acoes.Order().ToArray());
    }

    [Fact]
    public async Task Medico_ve_so_as_proprias_e_registra_o_desfecho_depois_do_inicio()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var recepcao = await EquipeAsync(clinica);
        var (medico, medicoCliente) = await MedicoAsync(clinica, comConta: true);
        var (outroMedico, _) = await MedicoAsync(clinica, nome: "Colega Teste");
        await OkJsonAsync(await recepcao.PutAsJsonAsync($"/api/doctors/{medico}/schedule", GradeManha));
        await OkJsonAsync(await recepcao.PutAsJsonAsync($"/api/doctors/{outroMedico}/schedule", GradeManha));
        var (pacienteId, _, _) = await PacienteAsync(clinica);
        var (paciente2Id, _, _) = await PacienteAsync(clinica);

        var h = (await HorariosAsync(recepcao, $"/api/doctors/{medico}/slots?from={Hoje(2)}&to={Hoje(2)}&type=telehealth"))[0];
        var minha = (await OkJsonAsync(await recepcao.PostAsJsonAsync("/api/appointments", Marcacao(medico, h, pacienteId)), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var alheia = (await OkJsonAsync(await recepcao.PostAsJsonAsync("/api/appointments", Marcacao(outroMedico, h, paciente2Id)), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        var lista = await OkJsonAsync(await medicoCliente!.GetAsync($"/api/appointments?from={Hoje()}&to={Hoje(5)}"));
        Assert.Equal(minha, Assert.Single(lista.EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.NotFound, (await medicoCliente.GetAsync($"/api/appointments/{alheia}")).StatusCode);
        Assert.Equal(2, (await OkJsonAsync(await recepcao.GetAsync($"/api/appointments?from={Hoje()}&to={Hoje(5)}"))).GetArrayLength());

        // Antes do início, não há desfecho; o médico também não marca nem cancela consultas.
        Assert.Equal(HttpStatusCode.Conflict, (await medicoCliente.PostAsJsonAsync($"/api/appointments/{minha}/outcome", new { status = "completed" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await medicoCliente.PostAsJsonAsync($"/api/appointments/{minha}/cancel", new { reason = "other" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await medicoCliente.PostAsJsonAsync("/api/appointments", Marcacao(medico, h, paciente2Id))).StatusCode);

        // Passado o horário (simulado no banco), o desfecho é registrado uma vez.
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            foreach (var a in await db.Appointments.IgnoreQueryFilters().Where(a => a.Id == minha || a.Id == alheia).ToListAsync())
            {
                a.StartsAt = DateTime.UtcNow.AddHours(-1);
                a.EndsAt = DateTime.UtcNow.AddMinutes(-30);
            }
            using (db.UseClinicScope(clinica)) await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await medicoCliente.PostAsJsonAsync($"/api/appointments/{minha}/outcome", new { status = "cancelled" })).StatusCode);
        Assert.Equal("completed", (await OkJsonAsync(await medicoCliente.PostAsJsonAsync($"/api/appointments/{minha}/outcome", new { status = "completed" }))).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await medicoCliente.PostAsJsonAsync($"/api/appointments/{minha}/outcome", new { status = "no_show" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await medicoCliente.PostAsJsonAsync($"/api/appointments/{alheia}/outcome", new { status = "no_show" })).StatusCode);
        Assert.Equal("no_show", (await OkJsonAsync(await recepcao.PostAsJsonAsync($"/api/appointments/{alheia}/outcome", new { status = "no_show" }))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Outra_clinica_nao_ve_grade_horarios_nem_consultas()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var recepcao = await EquipeAsync(clinica);
        var (medico, _) = await MedicoAsync(clinica);
        await OkJsonAsync(await recepcao.PutAsJsonAsync($"/api/doctors/{medico}/schedule", GradeManha));
        var (pacienteId, _, _) = await PacienteAsync(clinica);
        var h = (await HorariosAsync(recepcao, $"/api/doctors/{medico}/slots?from={Hoje(2)}&to={Hoje(2)}&type=telehealth"))[0];
        var id = (await OkJsonAsync(await recepcao.PostAsJsonAsync("/api/appointments", Marcacao(medico, h, pacienteId)), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        var outraClinica = await TestData.CriarClinicaAsync(_factory);
        var intrusa = await EquipeAsync(outraClinica, Roles.Admin);
        var (_, _, pacienteDeFora) = await PacienteAsync(outraClinica);
        Assert.Equal(HttpStatusCode.NotFound, (await intrusa.GetAsync($"/api/doctors/{medico}/schedule")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await intrusa.PutAsJsonAsync($"/api/doctors/{medico}/schedule", GradeManha)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await intrusa.GetAsync($"/api/doctors/{medico}/slots?from={Hoje(1)}&to={Hoje(3)}&type=telehealth")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await intrusa.GetAsync($"/api/appointments/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await intrusa.PostAsJsonAsync($"/api/appointments/{id}/cancel", new { reason = "other" })).StatusCode);
        Assert.Empty((await OkJsonAsync(await intrusa.GetAsync($"/api/appointments?from={Hoje()}&to={Hoje(5)}"))).EnumerateArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await intrusa.PostAsJsonAsync("/api/appointments", Marcacao(medico, h, pacienteId))).StatusCode);

        Assert.Empty((await OkJsonAsync(await pacienteDeFora.GetAsync("/api/my/doctors"))).EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await pacienteDeFora.GetAsync($"/api/my/doctors/{medico}/slots?from={Hoje(2)}&to={Hoje(3)}&type=telehealth")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await pacienteDeFora.PostAsync($"/api/my/appointments/{id}/confirm", null)).StatusCode);
    }

    [Fact]
    public async Task Lembrete_sai_uma_vez_24h_antes_e_sem_dados_de_saude()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var recepcao = await EquipeAsync(clinica);
        var (medico, _) = await MedicoAsync(clinica, nome: "Doutor Nome Sigiloso");
        await OkJsonAsync(await recepcao.PutAsJsonAsync($"/api/doctors/{medico}/schedule", GradeManha));
        var (pacienteId, email, _) = await PacienteAsync(clinica);
        var (paciente2Id, email2, _) = await PacienteAsync(clinica);

        var horarios = await HorariosAsync(recepcao, $"/api/doctors/{medico}/slots?from={Hoje()}&to={Hoje(1)}&type=telehealth");
        var dentro = horarios.Where(h => h > DateTimeOffset.UtcNow && h < DateTimeOffset.UtcNow.AddHours(24)).Take(2).ToList();
        var a1 = (await OkJsonAsync(await recepcao.PostAsJsonAsync("/api/appointments", Marcacao(medico, dentro[0], pacienteId)), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await OkJsonAsync(await recepcao.PostAsJsonAsync("/api/appointments", Marcacao(medico, dentro[1], paciente2Id)), HttpStatusCode.Created);
        var antes = _factory.Emails.Todas.Count;

        // Só a primeira foi marcada há mais de 24 h (simulado); a segunda, marcada agora, não recebe lembrete.
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var a = await db.Appointments.IgnoreQueryFilters().FirstAsync(x => x.Id == a1);
            a.CreatedAt = a.UpdatedAt = DateTime.UtcNow.AddDays(-3);
            using (db.UseClinicScope(clinica)) await db.SaveChangesAsync();
        }

        var lembretes = _factory.Services.GetRequiredService<AppointmentReminderService>();
        Assert.Equal(1, await lembretes.RunOnceAsync());
        Assert.Equal(0, await lembretes.RunOnceAsync());
        Assert.Equal(antes + 1, _factory.Emails.Todas.Count);

        var lembrete = _factory.Emails.Para(email)[^1];
        Assert.Equal("Lembrete da sua consulta no Telemed", lembrete.Subject);
        Assert.Contains("teleconsulta", lembrete.TextBody);
        Assert.DoesNotContain("Sigiloso", lembrete.TextBody);
        Assert.DoesNotContain("Lembrete", _factory.Emails.Para(email2)[^1].Subject);
    }

    [Fact]
    public async Task Resumo_do_painel_traz_pendencias_no_escopo_e_o_paciente_ve_o_endereco()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var recepcao = await EquipeAsync(clinica);
        var (medico, medicoCliente) = await MedicoAsync(clinica, comConta: true);
        var (outroMedico, _) = await MedicoAsync(clinica, nome: "Colega Resumo");
        await OkJsonAsync(await recepcao.PutAsJsonAsync($"/api/doctors/{medico}/schedule", GradeManha));
        await OkJsonAsync(await recepcao.PutAsJsonAsync($"/api/doctors/{outroMedico}/schedule", GradeManha));
        var (p1, _, paciente1) = await PacienteAsync(clinica);
        var (p2, _, _) = await PacienteAsync(clinica);

        // Amanhã, aguardando: uma com cada médico. O paciente 1 revoga depois de marcado.
        var amanha = (await HorariosAsync(recepcao, $"/api/doctors/{medico}/slots?from={Hoje(1)}&to={Hoje(1)}&type=telehealth"))[0];
        var minha = (await OkJsonAsync(await recepcao.PostAsJsonAsync("/api/appointments", Marcacao(medico, amanha, p1)), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await OkJsonAsync(await recepcao.PostAsJsonAsync("/api/appointments", Marcacao(outroMedico, amanha, p2)), HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.OK, (await paciente1.PostAsync("/api/consent/revoke", null)).StatusCode);

        // Uma consulta do outro médico já começou, sem desfecho (simulado no banco).
        var depois = (await HorariosAsync(recepcao, $"/api/doctors/{outroMedico}/slots?from={Hoje(3)}&to={Hoje(3)}&type=telehealth"))[0];
        var passada = (await OkJsonAsync(await recepcao.PostAsJsonAsync("/api/appointments", Marcacao(outroMedico, depois, p2)), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var a = await db.Appointments.IgnoreQueryFilters().FirstAsync(x => x.Id == passada);
            a.StartsAt = DateTime.UtcNow.AddHours(-2);
            a.EndsAt = DateTime.UtcNow.AddHours(-1.5);
            using (db.UseClinicScope(clinica)) await db.SaveChangesAsync();
        }

        var resumo = await OkJsonAsync(await recepcao.GetAsync("/api/appointments/summary"));
        Assert.Equal(2, resumo.GetProperty("awaitingTomorrow").GetInt32());
        Assert.Equal(1, resumo.GetProperty("missingOutcome").GetInt32());
        var revogado = Assert.Single(resumo.GetProperty("revokedWithUpcoming").EnumerateArray());
        Assert.Equal(p1, revogado.GetProperty("patientId").GetGuid());
        Assert.Equal(1, revogado.GetProperty("upcoming").GetInt32());

        // O médico vê só o escopo dele: a consulta sem desfecho é do colega.
        var doMedico = await OkJsonAsync(await medicoCliente!.GetAsync("/api/appointments/summary"));
        Assert.Equal(1, doMedico.GetProperty("awaitingTomorrow").GetInt32());
        Assert.Equal(0, doMedico.GetProperty("missingOutcome").GetInt32());
        Assert.Single(doMedico.GetProperty("revokedWithUpcoming").EnumerateArray());

        // Cancelada, a pendência de revogação some.
        Assert.Equal(HttpStatusCode.OK, (await recepcao.PostAsJsonAsync($"/api/appointments/{minha}/cancel", new { reason = "clinic_request" })).StatusCode);
        Assert.Empty((await OkJsonAsync(await recepcao.GetAsync("/api/appointments/summary"))).GetProperty("revokedWithUpcoming").EnumerateArray());

        // O paciente não lê o resumo, mas lê o nome e o endereço da própria clínica.
        Assert.Equal(HttpStatusCode.Forbidden, (await paciente1.GetAsync("/api/appointments/summary")).StatusCode);
        var dadosClinica = await OkJsonAsync(await paciente1.GetAsync("/api/my/clinic"));
        Assert.Equal("Clínica Teste", dadosClinica.GetProperty("name").GetString());
        Assert.False(dadosClinica.TryGetProperty("cnpj", out _));
    }
}
