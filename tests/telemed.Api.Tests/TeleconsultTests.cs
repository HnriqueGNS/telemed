using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using telemed.Domain.Entities;
using telemed.Infrastructure.Identity;
using telemed.Infrastructure.Persistence;
using telemed.Infrastructure.Video;

namespace telemed.Api.Tests;

/// <summary>Sala da teleconsulta (Etapa 5, spec teleconsulta). Dados fictícios; o LiveKit é falso.</summary>
public sealed class TeleconsultTests : IDisposable
{
    private readonly TelemedApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private async Task<(Guid DoctorId, Guid UserId, HttpClient Cliente)> MedicoAsync(Guid clinica)
    {
        var cliente = _factory.CreateApiClient();
        await TestData.EntrarComPerfilAsync(_factory, cliente, clinica, Roles.Doctor, ativar2fa: true);
        var userId = (await TestData.JsonAsync(await cliente.GetAsync("/api/auth/me"))).GetProperty("id").GetGuid();
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var doctor = new Doctor { UserId = userId, FullName = "Medico Sala Teste", Crm = Random.Shared.Next(1000, 999999).ToString(), CrmState = "SP", Specialty = "Clínica médica" };
        using (db.UseClinicScope(clinica))
        {
            db.Doctors.Add(doctor);
            await db.SaveChangesAsync();
        }

        return (doctor.Id, userId, cliente);
    }

    private async Task<(Guid PatientId, Guid UserId, HttpClient Cliente)> PacienteAsync(Guid clinica)
    {
        var cliente = _factory.CreateApiClient();
        var email = await TestData.CadastrarAsync(_factory, cliente, clinicId: clinica);
        Assert.Equal(HttpStatusCode.OK, (await cliente.PostAsJsonAsync("/api/auth/login", new { email, password = TestData.Senha })).StatusCode);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.Users.FirstAsync(u => u.Email == email);
        var patient = await db.Patients.IgnoreQueryFilters().FirstAsync(p => p.UserId == user.Id);
        return (patient.Id, user.Id, cliente);
    }

    /// <summary>Consulta gravada direto no banco, para controlar o horário em relação a agora.</summary>
    private async Task<Guid> ConsultaAsync(Guid clinica, Guid medico, Guid paciente, TimeSpan daquiA, string tipo = AppointmentTypes.Telehealth)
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
            Type = tipo,
            Reason = AppointmentReasons.FirstVisit,
            Status = AppointmentStatuses.AwaitingConfirmation,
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

    [Fact]
    public async Task Sala_de_espera_admissao_pelo_medico_e_encerramento_com_desfecho()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var (medico, medicoUser, medicoCli) = await MedicoAsync(clinica);
        var (_, _, outroMedico) = await MedicoAsync(clinica);
        var recepcao = _factory.CreateApiClient();
        await TestData.EntrarComPerfilAsync(_factory, recepcao, clinica, Roles.Reception, ativar2fa: false);
        var (paciente, pacienteUser, pacienteCli) = await PacienteAsync(clinica);

        // Fora da janela (daqui a 2 h): recusa com o horário de abertura.
        var cedo = await ConsultaAsync(clinica, medico, paciente, TimeSpan.FromHours(2));
        var fora = await OkJsonAsync(await pacienteCli.PostAsync($"/api/my/appointments/{cedo}/room", null), HttpStatusCode.Conflict);
        Assert.True(fora.TryGetProperty("opensAt", out _));
        Assert.Equal(HttpStatusCode.Conflict, (await medicoCli.PostAsync($"/api/appointments/{cedo}/room/start", null)).StatusCode);

        // Presencial não tem sala.
        var presencial = await ConsultaAsync(clinica, medico, paciente, TimeSpan.FromHours(5), AppointmentTypes.InPerson);
        Assert.Equal(HttpStatusCode.Conflict, (await pacienteCli.PostAsync($"/api/my/appointments/{presencial}/room", null)).StatusCode);

        // Começa em 10 min: a sala de espera já abriu. Entrar confirma a presença; ainda sem token.
        var id = await ConsultaAsync(clinica, medico, paciente, TimeSpan.FromMinutes(10));
        var espera = await OkJsonAsync(await pacienteCli.PostAsync($"/api/my/appointments/{id}/room", null));
        Assert.Equal("waiting", espera.GetProperty("state").GetString());
        Assert.Equal("confirmed", espera.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, espera.GetProperty("token").ValueKind);

        // Só o médico da consulta vê a sala.
        var visao = await OkJsonAsync(await medicoCli.GetAsync($"/api/appointments/{id}/room"));
        Assert.True(visao.GetProperty("patientWaiting").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await outroMedico.GetAsync($"/api/appointments/{id}/room")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outroMedico.PostAsync($"/api/appointments/{id}/room/start", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await recepcao.GetAsync($"/api/appointments/{id}/room")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await pacienteCli.GetAsync($"/api/appointments/{id}/room")).StatusCode);

        // Antes de iniciar: não dá para registrar realizada nem, antes do horário, falta.
        Assert.Equal(HttpStatusCode.Conflict, (await medicoCli.PostAsJsonAsync($"/api/appointments/{id}/room/end", new { status = "completed" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await medicoCli.PostAsJsonAsync($"/api/appointments/{id}/room/end", new { status = "no_show" })).StatusCode);

        // Servidor de vídeo fora do ar: 503, nada gravado.
        _factory.Rooms.Configured = false;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await medicoCli.PostAsync($"/api/appointments/{id}/room/start", null)).StatusCode);
        _factory.Rooms.Configured = true;

        // O médico inicia: a sala é criada e ele recebe o token.
        var inicio = await OkJsonAsync(await medicoCli.PostAsync($"/api/appointments/{id}/room/start", null));
        Assert.Equal("in_call", inicio.GetProperty("state").GetString());
        Assert.Equal($"token:{id}:{medicoUser}", inicio.GetProperty("token").GetString());
        Assert.Contains(id.ToString(), _factory.Rooms.Criadas);

        // Agora o paciente recebe o token dele.
        var entrada = await OkJsonAsync(await pacienteCli.PostAsync($"/api/my/appointments/{id}/room", null));
        Assert.Equal($"token:{id}:{pacienteUser}", entrada.GetProperty("token").GetString());

        // Sem consentimento vigente, não entra (nem pela API).
        Assert.Equal(HttpStatusCode.OK, (await pacienteCli.PostAsync("/api/consent/revoke", null)).StatusCode);
        var semTermo = await OkJsonAsync(await pacienteCli.PostAsync($"/api/my/appointments/{id}/room", null), HttpStatusCode.Forbidden);
        Assert.True(semTermo.GetProperty("consentRequired").GetBoolean());

        // Encerrar grava o desfecho e apaga a sala.
        var fim = await OkJsonAsync(await medicoCli.PostAsJsonAsync($"/api/appointments/{id}/room/end", new { status = "completed" }));
        Assert.Equal("ended", fim.GetProperty("state").GetString());
        Assert.Equal("completed", fim.GetProperty("status").GetString());
        Assert.Contains(id.ToString(), _factory.Rooms.Apagadas);
        Assert.Equal(HttpStatusCode.Conflict, (await medicoCli.PostAsync($"/api/appointments/{id}/room/start", null)).StatusCode);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var actions = await db.AuditEntries.IgnoreQueryFilters().Where(e => e.TargetId == id).Select(e => e.Action).ToListAsync();
        Assert.Contains("teleconsult.started", actions);
        Assert.Contains("teleconsult.joined", actions);
        Assert.Contains("teleconsult.ended", actions);
    }

    [Fact]
    public void Token_do_LiveKit_tem_a_sala_a_pessoa_e_validade_curta()
    {
        var segredo = new string('s', 40);
        var rooms = new LiveKitRooms(new HttpClient(), Options.Create(new LiveKitOptions { ApiUrl = "http://livekit:7880", ApiKey = "chave-teste", ApiSecret = segredo }), TimeProvider.System);
        Assert.True(rooms.Configured);
        var pessoa = Guid.NewGuid();
        var token = rooms.JoinToken("sala-1", pessoa, "Pessoa Teste");

        var resultado = new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = "chave-teste",
            ValidateAudience = false,
            IssuerSigningKey = new SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(segredo))
        }).GetAwaiter().GetResult();
        Assert.True(resultado.IsValid);
        var jwt = (JsonWebToken)resultado.SecurityToken;
        Assert.Equal(pessoa.ToString(), jwt.Subject);
        Assert.Equal("Pessoa Teste", jwt.GetClaim("name").Value);
        Assert.True(jwt.ValidTo <= DateTime.UtcNow.AddMinutes(16));
        var video = JsonDocument.Parse(jwt.GetClaim("video").Value).RootElement;
        Assert.Equal("sala-1", video.GetProperty("room").GetString());
        Assert.True(video.GetProperty("roomJoin").GetBoolean());
        Assert.False(video.TryGetProperty("roomCreate", out _));

        // Segredo curto demais: considerado não configurado.
        Assert.False(new LiveKitRooms(new HttpClient(), Options.Create(new LiveKitOptions { ApiUrl = "x", ApiKey = "k", ApiSecret = "curto" }), TimeProvider.System).Configured);
    }
}
