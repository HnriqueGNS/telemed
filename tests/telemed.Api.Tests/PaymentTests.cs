using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using telemed.Domain.Entities;
using telemed.Infrastructure.Identity;
using telemed.Infrastructure.Payments;
using telemed.Infrastructure.Persistence;

namespace telemed.Api.Tests;

/// <summary>Pagamentos das consultas (Etapa 8, spec pagamentos). Dados fictícios; gateway de teste ou Mercado Pago falso.</summary>
public sealed class PaymentTests : IDisposable
{
    private const string TokenValido = "TEST-token-valido-da-clinica";
    private const string Segredo = "segredo-do-webhook-de-teste";

    private static readonly TimeZoneInfo Brasilia = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");

    private readonly MercadoPagoFalso _mp = new();
    private TelemedApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private static string Dia(int dias) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Brasilia)).AddDays(dias).ToString("yyyy-MM-dd");

    private static readonly object Grade = new
    {
        slotMinutes = 30,
        offersTelehealth = true,
        offersInPerson = true,
        rules = Enumerable.Range(0, 7).Select(d => new { dayOfWeek = d, start = "08:00", end = "12:00" }).ToArray()
    };

    private void UsarMercadoPago()
    {
        _factory.Dispose();
        _factory = new TelemedApiFactory(new Dictionary<string, string?>
        {
            ["Payments:Provider"] = "MercadoPago",
            ["Payments:MercadoPago:BaseUrl"] = "https://mp.exemplo.test"
        })
        {
            ExtraServices = s => s.AddHttpClient<MercadoPagoGateway>().ConfigurePrimaryHttpMessageHandler(() => _mp)
        };
    }

    private async Task<HttpClient> EquipeAsync(Guid clinica, string perfil)
    {
        var client = _factory.CreateApiClient();
        await TestData.EntrarComPerfilAsync(_factory, client, clinica, perfil, ativar2fa: perfil != Roles.Reception);
        return client;
    }

    private async Task<(Guid DoctorId, HttpClient? Cliente)> MedicoAsync(Guid clinica, bool comConta = false)
    {
        HttpClient? cliente = null;
        Guid userId;
        using var scope = _factory.Services.CreateScope();
        if (comConta)
        {
            cliente = _factory.CreateApiClient();
            await TestData.EntrarComPerfilAsync(_factory, cliente, clinica, Roles.Doctor, ativar2fa: true);
            userId = (await TestData.JsonAsync(await cliente.GetAsync("/api/auth/me"))).GetProperty("id").GetGuid();
        }
        else
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser { UserName = $"medico.{Guid.NewGuid():N}@exemplo.test", Email = $"medico.{Guid.NewGuid():N}@exemplo.test", FullName = "Dra. Valor Teste", ClinicId = clinica };
            await users.CreateAsync(user);
            await users.AddToRoleAsync(user, Roles.Doctor);
            userId = user.Id;
        }

        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var doctor = new Doctor { UserId = userId, FullName = "Dra. Valor Teste", Crm = Random.Shared.Next(1000, 999999).ToString(), CrmState = "SP", Specialty = "Psiquiatria" };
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
        return ((await db.Patients.IgnoreQueryFilters().FirstAsync(p => p.UserId == user.Id)).Id, cliente);
    }

    /// <summary>Consulta e cobrança gravadas direto (sem passar pela grade), para testar a sala e o gateway.</summary>
    private async Task<(Guid AppointmentId, Guid PaymentId)> ConsultaCobradaAsync(Guid clinica, Guid medico, Guid paciente, TimeSpan daquiA,
        int valor = 25000, string tipo = AppointmentTypes.Telehealth)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var inicio = DateTime.UtcNow.Add(daquiA);
        var a = new Appointment
        {
            PatientId = paciente, DoctorId = medico, StartsAt = inicio, EndsAt = inicio.AddMinutes(30), Type = tipo,
            Reason = AppointmentReasons.FollowUp, Status = AppointmentStatuses.Confirmed, CreatedByUserId = Guid.NewGuid()
        };
        var p = new Payment { AppointmentId = a.Id, PatientId = paciente, AmountCents = valor, OriginalAmountCents = valor };
        using (db.UseClinicScope(clinica))
        {
            db.Appointments.Add(a);
            db.Payments.Add(p);
            await db.SaveChangesAsync();
        }

        return (a.Id, p.Id);
    }

    private async Task<Payment> CobrancaAsync(Guid id)
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Payments.IgnoreQueryFilters().AsNoTracking().FirstAsync(p => p.Id == id);
    }

    private async Task<List<string>> AcoesAsync(Guid clinica, Guid pagamento)
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditEntries.IgnoreQueryFilters()
            .Where(e => e.ClinicId == clinica && e.TargetId == pagamento).OrderBy(e => e.OccurredAt).Select(e => e.Action).ToListAsync();
    }

    private static async Task<JsonElement> OkJsonAsync(HttpResponseMessage resposta, HttpStatusCode esperado = HttpStatusCode.OK)
    {
        Assert.Equal(esperado, resposta.StatusCode);
        return await TestData.JsonAsync(resposta);
    }

    [Fact]
    public async Task Paciente_paga_pelo_checkout_de_teste_e_o_cancelamento_estorna_sozinho()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var admin = await EquipeAsync(clinica, Roles.Admin);
        var recepcao = await EquipeAsync(clinica, Roles.Reception);
        var (medico, _) = await MedicoAsync(clinica);
        await OkJsonAsync(await recepcao.PutAsJsonAsync($"/api/doctors/{medico}/schedule", Grade));

        // Só o admin define os valores; fora da faixa é recusado.
        Assert.Equal(HttpStatusCode.Forbidden, (await recepcao.PutAsJsonAsync($"/api/doctors/{medico}/prices", new { telehealthCents = 20000 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/doctors/{medico}/prices", new { telehealthCents = 50 })).StatusCode);
        var precos = await OkJsonAsync(await admin.PutAsJsonAsync($"/api/doctors/{medico}/prices", new { telehealthCents = 20000, inPersonCents = (int?)null }));
        Assert.Equal(20000, precos.GetProperty("telehealthPriceCents").GetInt32());

        var (_, paciente) = await PacienteAsync(clinica);
        var opcoes = await OkJsonAsync(await paciente.GetAsync("/api/my/doctors"));
        Assert.Equal(20000, opcoes[0].GetProperty("telehealthPriceCents").GetInt32());

        var livres = (await OkJsonAsync(await paciente.GetAsync($"/api/my/doctors/{medico}/slots?from={Dia(3)}&to={Dia(6)}&type=telehealth")))
            .EnumerateArray().Select(e => e.GetDateTimeOffset()).ToList();
        var tele = await OkJsonAsync(await paciente.PostAsJsonAsync("/api/my/appointments",
            new { doctorId = medico, startsAt = livres[0], type = "telehealth", reason = "first_visit" }), HttpStatusCode.Created);
        Assert.Equal("pending", tele.GetProperty("payment").GetProperty("status").GetString());
        Assert.Equal(20000, tele.GetProperty("payment").GetProperty("amountCents").GetInt32());

        // Presencial sem valor: sem cobrança.
        var presencial = await OkJsonAsync(await paciente.PostAsJsonAsync("/api/my/appointments",
            new { doctorId = medico, startsAt = livres[1], type = "in_person", reason = "first_visit" }), HttpStatusCode.Created);
        Assert.Equal(JsonValueKind.Null, presencial.GetProperty("payment").ValueKind);
        Assert.Equal(HttpStatusCode.NoContent, (await paciente.GetAsync($"/api/my/appointments/{presencial.GetProperty("id").GetGuid()}/payment")).StatusCode);

        // Mudar o valor depois não muda a cobrança existente.
        await OkJsonAsync(await admin.PutAsJsonAsync($"/api/doctors/{medico}/prices", new { telehealthCents = 30000 }));

        var consulta = tele.GetProperty("id").GetGuid();
        var cobranca = await OkJsonAsync(await paciente.GetAsync($"/api/my/appointments/{consulta}/payment"));
        Assert.Equal(20000, cobranca.GetProperty("amountCents").GetInt32());
        Assert.True(cobranca.GetProperty("canPayOnline").GetBoolean());
        Assert.True(cobranca.GetProperty("testGateway").GetBoolean());

        var checkout = (await OkJsonAsync(await paciente.PostAsync($"/api/my/appointments/{consulta}/payment/checkout", null)))
            .GetProperty("checkoutUrl").GetString()!;
        Assert.StartsWith("/api/payments/dev-checkout?checkout=", checkout);
        var volta = await paciente.GetAsync(checkout);
        Assert.Equal(HttpStatusCode.Redirect, volta.StatusCode);
        Assert.Equal($"/consultas?consulta={consulta}&pagamento=ok", volta.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.NotFound, (await paciente.GetAsync(checkout)).StatusCode);

        var paga = await OkJsonAsync(await paciente.GetAsync($"/api/my/appointments/{consulta}/payment"));
        Assert.Equal("paid", paga.GetProperty("status").GetString());
        Assert.Equal("online", paga.GetProperty("method").GetString());
        Assert.False(paga.GetProperty("canPayOnline").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, (await paciente.PostAsync($"/api/my/appointments/{consulta}/payment/checkout", null)).StatusCode);
        Assert.Equal("paid", (await OkJsonAsync(await recepcao.GetAsync($"/api/appointments/{consulta}/payment"))).GetProperty("status").GetString());

        // Cancelar a consulta paga online estorna pelo gateway.
        await OkJsonAsync(await paciente.PostAsJsonAsync($"/api/my/appointments/{consulta}/cancel", new { reason = "schedule_conflict" }));
        var devolvida = await OkJsonAsync(await paciente.GetAsync($"/api/my/appointments/{consulta}/payment"));
        Assert.Equal("refunded", devolvida.GetProperty("status").GetString());
        var pagamentoId = devolvida.GetProperty("id").GetGuid();
        Assert.Equal(["payment.paid", "payment.refund_requested", "payment.refunded"], await AcoesAsync(clinica, pagamentoId));

        // Cópia de dados do titular traz a cobrança.
        var pedido = (await OkJsonAsync(await paciente.PostAsJsonAsync("/api/privacy/requests", new { type = "copy" }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/admin/privacy-requests/{pedido}/complete", null)).StatusCode);
        var copia = await OkJsonAsync(await paciente.GetAsync($"/api/privacy/requests/{pedido}/export"));
        var pagamento = copia.GetProperty("pagamentos")[0];
        Assert.Equal(200m, pagamento.GetProperty("valor").GetDecimal());
        Assert.Equal("Devolvida", pagamento.GetProperty("situacao").GetString());
    }

    [Fact]
    public async Task Recepcao_ajusta_cobranca_e_a_sala_so_abre_paga_ou_isenta()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var admin = await EquipeAsync(clinica, Roles.Admin);
        var recepcao = await EquipeAsync(clinica, Roles.Reception);
        var (medico, cliMedico) = await MedicoAsync(clinica, comConta: true);
        var (outroMedico, cliOutroMedico) = await MedicoAsync(clinica, comConta: true);
        var (pacienteId, paciente) = await PacienteAsync(clinica);
        var (consulta, cobranca) = await ConsultaCobradaAsync(clinica, medico, pacienteId, TimeSpan.FromMinutes(5));

        // Sem a regra, a sala abre mesmo a pagar.
        Assert.Equal(HttpStatusCode.OK, (await paciente.PostAsync($"/api/my/appointments/{consulta}/room", null)).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await recepcao.PutAsJsonAsync("/api/clinic/payment-settings", new { requireTelehealthPrepayment = true })).StatusCode);
        var regra = await OkJsonAsync(await admin.PutAsJsonAsync("/api/clinic/payment-settings", new { requireTelehealthPrepayment = true }));
        Assert.True(regra.GetProperty("requireTelehealthPrepayment").GetBoolean());
        Assert.False(regra.GetProperty("hasCredentials").GetBoolean());
        Assert.EndsWith($"/api/payments/webhooks/mercadopago/{clinica}", regra.GetProperty("webhookUrl").GetString());

        var bloqueada = await paciente.PostAsync($"/api/my/appointments/{consulta}/room", null);
        Assert.Equal(HttpStatusCode.PaymentRequired, bloqueada.StatusCode);
        Assert.True((await TestData.JsonAsync(bloqueada)).GetProperty("paymentRequired").GetBoolean());

        // Desconto: só menor que o atual, com motivo. O motivo não vai para o paciente nem para o médico.
        Assert.Equal(HttpStatusCode.Forbidden, (await paciente.PostAsJsonAsync($"/api/payments/{cobranca}/discount", new { amountCents = 100, reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await recepcao.PostAsJsonAsync($"/api/payments/{cobranca}/discount", new { amountCents = 25000, reason = "Motivo fictício" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await recepcao.PostAsJsonAsync($"/api/payments/{cobranca}/discount", new { amountCents = 20000, reason = " " })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await recepcao.PostAsJsonAsync($"/api/payments/{cobranca}/discount", new { amountCents = 99, reason = "Motivo fictício" })).StatusCode);
        var desconto = await OkJsonAsync(await recepcao.PostAsJsonAsync($"/api/payments/{cobranca}/discount", new { amountCents = 20000, reason = "Desconto fictício de convênio" }));
        Assert.Equal(20000, desconto.GetProperty("amountCents").GetInt32());
        Assert.Equal(25000, desconto.GetProperty("originalAmountCents").GetInt32());
        Assert.Equal("Desconto fictício de convênio", desconto.GetProperty("reason").GetString());
        Assert.Equal(JsonValueKind.Null, (await OkJsonAsync(await paciente.GetAsync($"/api/my/appointments/{consulta}/payment"))).GetProperty("reason").ValueKind);
        var doMedico = await OkJsonAsync(await cliMedico!.GetAsync($"/api/appointments/{consulta}/payment"));
        Assert.Equal(JsonValueKind.Null, doMedico.GetProperty("reason").ValueKind);
        Assert.Equal(HttpStatusCode.NoContent, (await cliOutroMedico!.GetAsync($"/api/appointments/{consulta}/payment")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await cliMedico.PostAsJsonAsync($"/api/payments/{cobranca}/waive", new { reason = "x" })).StatusCode);

        // Isenta: a sala abre e a baixa manual já não cabe.
        await OkJsonAsync(await recepcao.PostAsJsonAsync($"/api/payments/{cobranca}/waive", new { reason = "Isenção fictícia" }));
        Assert.Equal(HttpStatusCode.OK, (await paciente.PostAsync($"/api/my/appointments/{consulta}/room", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await recepcao.PostAsJsonAsync($"/api/payments/{cobranca}/manual", new { method = "cash" })).StatusCode);

        // Baixa no balcão e cancelamento: fica a devolver até a recepção registrar a devolução.
        var (consulta2, cobranca2) = await ConsultaCobradaAsync(clinica, outroMedico, pacienteId, TimeSpan.FromDays(3), tipo: AppointmentTypes.InPerson);
        Assert.Equal(HttpStatusCode.BadRequest, (await recepcao.PostAsJsonAsync($"/api/payments/{cobranca2}/manual", new { method = "online" })).StatusCode);
        Assert.Equal("cash", (await OkJsonAsync(await recepcao.PostAsJsonAsync($"/api/payments/{cobranca2}/manual", new { method = "cash" }))).GetProperty("method").GetString());
        await OkJsonAsync(await recepcao.PostAsJsonAsync($"/api/appointments/{consulta2}/cancel", new { reason = "clinic_request" }));
        Assert.Equal("refund_pending", (await OkJsonAsync(await recepcao.GetAsync($"/api/appointments/{consulta2}/payment"))).GetProperty("status").GetString());
        Assert.Equal("refunded", (await OkJsonAsync(await recepcao.PostAsync($"/api/payments/{cobranca2}/refund", null))).GetProperty("status").GetString());
        Assert.Equal(["payment.paid", "payment.refunded"], await AcoesAsync(clinica, cobranca2));

        // O motivo fica criptografado no banco; outra clínica não enxerga a cobrança.
        await using (var cmd = _factory.Connection.CreateCommand())
        {
            cmd.CommandText = $"SELECT AdjustmentReason FROM Payments WHERE Id = '{cobranca.ToString().ToUpperInvariant()}'";
            Assert.StartsWith("enc:", (string)(await cmd.ExecuteScalarAsync())!);
        }

        var outraClinica = await TestData.CriarClinicaAsync(_factory);
        var recepcaoAlheia = await EquipeAsync(outraClinica, Roles.Reception);
        Assert.Equal(HttpStatusCode.NoContent, (await recepcaoAlheia.GetAsync($"/api/appointments/{consulta}/payment")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await recepcaoAlheia.PostAsJsonAsync($"/api/payments/{cobranca2}/refund", new { })).StatusCode);
    }

    [Fact]
    public async Task Mercado_Pago_confirma_pelo_aviso_assinado_e_estorna_com_retentativa()
    {
        UsarMercadoPago();
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var admin = await EquipeAsync(clinica, Roles.Admin);
        var recepcao = await EquipeAsync(clinica, Roles.Reception);
        var (medico, _) = await MedicoAsync(clinica);
        var (pacienteId, paciente) = await PacienteAsync(clinica);
        var (consulta, cobranca) = await ConsultaCobradaAsync(clinica, medico, pacienteId, TimeSpan.FromDays(3));

        // Sem credenciais, sem pagamento online.
        Assert.False((await OkJsonAsync(await paciente.GetAsync($"/api/my/appointments/{consulta}/payment"))).GetProperty("canPayOnline").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, (await paciente.PostAsync($"/api/my/appointments/{consulta}/payment/checkout", null)).StatusCode);

        // Credenciais: só juntas, testadas no Mercado Pago, nunca devolvidas, criptografadas no banco.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/clinic/payment-settings", new { accessToken = TokenValido })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/clinic/payment-settings", new { accessToken = "TEST-token-recusado-x", webhookSecret = Segredo })).StatusCode);
        var salvas = await admin.PutAsJsonAsync("/api/clinic/payment-settings", new { accessToken = TokenValido, webhookSecret = Segredo });
        var texto = await salvas.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, salvas.StatusCode);
        Assert.DoesNotContain(TokenValido, texto);
        Assert.DoesNotContain(Segredo, texto);
        Assert.True((await OkJsonAsync(await admin.GetAsync("/api/clinic/payment-settings"))).GetProperty("hasCredentials").GetBoolean());
        await using (var cmd = _factory.Connection.CreateCommand())
        {
            cmd.CommandText = $"SELECT MercadoPagoAccessToken || '|' || MercadoPagoWebhookSecret FROM Clinics WHERE Id = '{clinica.ToString().ToUpperInvariant()}'";
            var gravado = (string)(await cmd.ExecuteScalarAsync())!;
            Assert.DoesNotContain(TokenValido, gravado);
            Assert.StartsWith("enc:", gravado);
        }

        // Checkout: só "Consulta" e a clínica; nada do médico, da especialidade nem do paciente.
        var url = (await OkJsonAsync(await paciente.PostAsync($"/api/my/appointments/{consulta}/payment/checkout", null))).GetProperty("checkoutUrl").GetString();
        Assert.Equal("https://mp.exemplo.test/checkout/pref-1", url);
        var preferencia = JsonDocument.Parse(_mp.Preferencias.Single()).RootElement;
        var titulo = preferencia.GetProperty("items")[0].GetProperty("title").GetString()!;
        Assert.StartsWith("Consulta - ", titulo);
        Assert.DoesNotContain("Psiquiatria", _mp.Preferencias.Single());
        Assert.DoesNotContain("Valor Teste", _mp.Preferencias.Single());
        Assert.Equal(250m, preferencia.GetProperty("items")[0].GetProperty("unit_price").GetDecimal());
        Assert.Equal(cobranca.ToString(), preferencia.GetProperty("external_reference").GetString());
        Assert.Equal($"https://app.telemed.test/api/payments/webhooks/mercadopago/{clinica}", preferencia.GetProperty("notification_url").GetString());
        Assert.Equal("Bearer " + TokenValido, _mp.Autorizacoes.Last());

        var anonimo = _factory.CreateApiClient();

        // Valor diferente: não marca como paga e devolve ao paciente.
        _mp.Pagamentos["7001"] = ("approved", cobranca.ToString(), 100m);
        Assert.Equal(HttpStatusCode.OK, (await Aviso(anonimo, clinica, "7001", Segredo)).StatusCode);
        Assert.Equal(PaymentStatuses.Pending, (await CobrancaAsync(cobranca)).Status);
        Assert.Equal("refund-7001", Assert.Single(_mp.ChavesDeEstorno));

        _mp.Pagamentos["7002"] = ("approved", cobranca.ToString(), 250m);
        // Assinatura errada, ou da URL de outra clínica: recusado, nada muda.
        Assert.Equal(HttpStatusCode.Unauthorized, (await Aviso(anonimo, clinica, "7002", "outro-segredo-qualquer")).StatusCode);
        var outraClinica = await TestData.CriarClinicaAsync(_factory);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Aviso(anonimo, outraClinica, "7002", Segredo)).StatusCode);
        Assert.Equal(PaymentStatuses.Pending, (await CobrancaAsync(cobranca)).Status);

        // Aviso válido: lê no Mercado Pago e marca como paga; repetido, não muda nada.
        Assert.Equal(HttpStatusCode.OK, (await Aviso(anonimo, clinica, "7002", Segredo)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Aviso(anonimo, clinica, "7002", Segredo)).StatusCode);
        var paga = await CobrancaAsync(cobranca);
        Assert.Equal(PaymentStatuses.Paid, paga.Status);
        Assert.Equal("7002", paga.ProviderPaymentId);
        Assert.Equal(["payment.paid"], await AcoesAsync(clinica, cobranca));

        // Cancelamento com o Mercado Pago fora do ar: fica a devolver; a recepção tenta de novo.
        _mp.FalharEstorno = true;
        await OkJsonAsync(await recepcao.PostAsJsonAsync($"/api/appointments/{consulta}/cancel", new { reason = "doctor_unavailable" }));
        var pendente = await OkJsonAsync(await recepcao.GetAsync($"/api/appointments/{consulta}/payment"));
        Assert.Equal("refund_pending", pendente.GetProperty("status").GetString());
        Assert.True(pendente.GetProperty("refundFailed").GetBoolean());
        Assert.Equal(HttpStatusCode.BadGateway, (await recepcao.PostAsync($"/api/payments/{cobranca}/refund", null)).StatusCode);

        _mp.FalharEstorno = false;
        Assert.Equal("refunded", (await OkJsonAsync(await recepcao.PostAsync($"/api/payments/{cobranca}/refund", null))).GetProperty("status").GetString());
        Assert.Equal($"refund-{cobranca}", _mp.ChavesDeEstorno.Last());
        Assert.Equal(["payment.paid", "payment.refund_requested", "payment.refund_failed", "payment.refund_requested", "payment.refund_failed",
            "payment.refund_requested", "payment.refunded"], await AcoesAsync(clinica, cobranca));
    }

    private static Task<HttpResponseMessage> Aviso(HttpClient cliente, Guid clinica, string id, string segredo)
    {
        var ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        var requestId = Guid.NewGuid().ToString();
        var manifesto = $"id:{id};request-id:{requestId};ts:{ts};";
        var v1 = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(segredo), Encoding.UTF8.GetBytes(manifesto)));
        var pedido = new HttpRequestMessage(HttpMethod.Post, $"/api/payments/webhooks/mercadopago/{clinica}?data.id={id}&type=payment")
        {
            Content = JsonContent.Create(new { action = "payment.updated", data = new { id } })
        };
        pedido.Headers.Add("x-signature", $"ts={ts},v1={v1}");
        pedido.Headers.Add("x-request-id", requestId);
        return cliente.SendAsync(pedido);
    }

    /// <summary>API do Mercado Pago falsa: preferências, pagamentos, busca, estorno e /users/me.</summary>
    private sealed class MercadoPagoFalso : HttpMessageHandler
    {
        public ConcurrentQueue<string> Preferencias { get; } = new();
        public ConcurrentQueue<string> Autorizacoes { get; } = new();
        public ConcurrentQueue<string> ChavesDeEstorno { get; } = new();
        public ConcurrentDictionary<string, (string Status, string Ref, decimal Valor)> Pagamentos { get; } = new();
        public bool FalharEstorno { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var token = request.Headers.Authorization?.Parameter;
            Autorizacoes.Enqueue($"{request.Headers.Authorization?.Scheme} {token}");
            if (token != TokenValido) return new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("{\"message\":\"invalid token\"}") };

            var caminho = request.RequestUri!.AbsolutePath;
            if (caminho == "/users/me") return Json(new { id = 1, nickname = "CLINICA_TESTE" });
            if (caminho == "/checkout/preferences")
            {
                Preferencias.Enqueue(await request.Content!.ReadAsStringAsync(ct));
                return Json(new { id = "pref-1", init_point = "https://mp.exemplo.test/checkout/pref-1" });
            }

            if (caminho == "/v1/payments/search")
            {
                var referencia = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query)["external_reference"];
                return Json(new { results = Pagamentos.Where(p => p.Value.Ref == referencia).Select(p => Pagamento(p.Key)).ToArray() });
            }

            var partes = caminho.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (partes is ["v1", "payments", var id] && Pagamentos.ContainsKey(id)) return Json(Pagamento(id));
            if (partes is ["v1", "payments", var pago, "refunds"] && Pagamentos.TryGetValue(pago, out var atual))
            {
                ChavesDeEstorno.Enqueue(request.Headers.GetValues("X-Idempotency-Key").Single());
                if (FalharEstorno) return new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("{\"payer\":\"dado do pagador\"}") };
                Pagamentos[pago] = atual with { Status = "refunded" };
                return Json(new { id = 1, payment_id = pago, status = "approved" });
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private object Pagamento(string id)
        {
            var p = Pagamentos[id];
            return new { id = long.Parse(id), status = p.Status, external_reference = p.Ref, transaction_amount = p.Valor, currency_id = "BRL" };
        }

        private static HttpResponseMessage Json(object corpo) =>
            new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(corpo), Encoding.UTF8, "application/json") };
    }
}
