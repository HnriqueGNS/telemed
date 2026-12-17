using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Asn1.Pkcs;
using Org.BouncyCastle.Cms;
using Org.BouncyCastle.X509;
using telemed.Domain.Entities;
using telemed.Infrastructure.Identity;
using telemed.Infrastructure.Persistence;

namespace telemed.Api.Tests;

/// <summary>Receitas, atestados e pedidos de exames (Etapa 7, spec documentos). Dados fictícios; assinatura de desenvolvimento.</summary>
public sealed partial class MedicalDocumentTests : IDisposable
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
            Type = AppointmentTypes.InPerson,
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

    private static readonly object Receita = new
    {
        type = "prescription",
        prescription = new
        {
            items = new[]
            {
                new { medication = "Medicamento Fictício A 500 mg", dosage = "Tomar 1 comprimido a cada 8 horas por 5 dias.", quantity = "1 caixa" },
                new { medication = "Medicamento Fictício B 10 mg", dosage = "Tomar 1 comprimido à noite.", quantity = "30 comprimidos" }
            },
            notes = "Orientação fictícia de teste."
        }
    };

    /// <summary>Segue a ida ao PSC (assinador de desenvolvimento) e devolve o destino final no front.</summary>
    private static async Task<string> AssinarAsync(HttpClient medico, string authorizeUrl, string? erro = null)
    {
        var ida = await medico.GetAsync(authorizeUrl);
        Assert.Equal(HttpStatusCode.Redirect, ida.StatusCode);
        var callback = ida.Headers.Location!.OriginalString;
        Assert.StartsWith("/api/documents/signature/callback?", callback);
        if (erro is not null) callback = Regex.Replace(callback, "code=[^&]*", "error=" + erro);
        var volta = await medico.GetAsync(callback);
        Assert.Equal(HttpStatusCode.Redirect, volta.StatusCode);
        return volta.Headers.Location!.OriginalString;
    }

    [Fact]
    public async Task Receita_assinada_com_pades_chega_ao_paciente_e_a_verificacao_publica()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var (medico, cliMedico) = await MedicoAsync(clinica, "Dra. Autora Teste");
        var (colega, cliColega) = await MedicoAsync(clinica, "Dr. Colega Teste");
        var (_, cliSemVinculo) = await MedicoAsync(clinica, "Dr. Sem Vínculo Teste");
        var recepcao = _factory.CreateApiClient();
        await TestData.EntrarComPerfilAsync(_factory, recepcao, clinica, Roles.Reception, ativar2fa: false);
        var admin = _factory.CreateApiClient();
        await TestData.EntrarComoAdminAsync(_factory, admin, clinica);
        var (paciente, cliPaciente) = await PacienteAsync(clinica);
        var (_, cliOutroPaciente) = await PacienteAsync(clinica);

        var agora = await ConsultaAsync(clinica, medico, paciente, TimeSpan.FromMinutes(5));
        var futura = await ConsultaAsync(clinica, medico, paciente, TimeSpan.FromDays(3));
        var cancelada = await ConsultaAsync(clinica, medico, paciente, TimeSpan.FromMinutes(-60), AppointmentStatuses.Cancelled);
        await ConsultaAsync(clinica, colega, paciente, TimeSpan.FromDays(5));

        // Janela, validação e quem emite.
        Assert.Equal(HttpStatusCode.Conflict, (await cliMedico.PostAsJsonAsync($"/api/appointments/{futura}/documents", Receita)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await cliMedico.PostAsJsonAsync($"/api/appointments/{cancelada}/documents", Receita)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await cliMedico.PostAsJsonAsync($"/api/appointments/{agora}/documents",
            new { type = "prescription", prescription = new { items = Array.Empty<object>() } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await cliMedico.PostAsJsonAsync($"/api/appointments/{agora}/documents",
            new { type = "prescription", prescription = new { items = new[] { new { medication = "Fictício", dosage = "", quantity = "1" } } } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await cliMedico.PostAsJsonAsync($"/api/appointments/{agora}/documents",
            new { type = "certificate", certificate = new { kind = "attendance", cid10 = "Z00.0", cidAuthorized = false } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await cliMedico.PostAsJsonAsync($"/api/appointments/{agora}/documents",
            new { type = "certificate", certificate = new { kind = "absence", days = 0, startDate = DateOnly.FromDateTime(DateTime.UtcNow) } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await cliMedico.PostAsJsonAsync($"/api/appointments/{agora}/documents", new { type = "outro" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await cliColega.PostAsJsonAsync($"/api/appointments/{agora}/documents", Receita)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await recepcao.PostAsJsonAsync($"/api/appointments/{agora}/documents", Receita)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync($"/api/appointments/{agora}/documents")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await cliPaciente.PostAsJsonAsync($"/api/appointments/{agora}/documents", Receita)).StatusCode);

        // Cria: aguarda assinatura, sem código; o colega e o paciente ainda não veem.
        var criado = await OkJsonAsync(await cliMedico.PostAsJsonAsync($"/api/appointments/{agora}/documents", Receita), HttpStatusCode.Created);
        var docId = criado.GetProperty("documentId").GetGuid();
        var authorizeUrl = criado.GetProperty("authorizeUrl").GetString()!;
        Assert.StartsWith("/api/documents/signature/dev-authorize?", authorizeUrl);
        var pendente = Assert.Single((await OkJsonAsync(await cliMedico.GetAsync($"/api/appointments/{agora}/documents"))).EnumerateArray());
        Assert.Equal("pending", pendente.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, pendente.GetProperty("verificationCode").ValueKind);
        Assert.Equal(2, pendente.GetProperty("content").GetProperty("prescription").GetProperty("items").GetArrayLength());
        Assert.Empty((await OkJsonAsync(await cliColega.GetAsync($"/api/patients/{paciente}/documents"))).EnumerateArray());
        Assert.Empty((await OkJsonAsync(await cliPaciente.GetAsync("/api/my/documents"))).EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await cliMedico.GetAsync($"/api/documents/{docId}/pdf")).StatusCode);

        // A volta do PSC só vale para quem foi: outro médico não usa o state.
        var ida = await cliMedico.GetAsync(authorizeUrl);
        var callback = ida.Headers.Location!.OriginalString;
        var alheio = await cliColega.GetAsync(callback);
        Assert.Equal("/painel?assinatura=falhou", alheio.Headers.Location!.OriginalString);

        // Assina pelo assinador de desenvolvimento e volta ao prontuário, na consulta.
        var volta = await cliMedico.GetAsync(callback);
        Assert.Equal(HttpStatusCode.Redirect, volta.StatusCode);
        Assert.Equal($"/prontuario/{paciente}?consulta={agora}&documento={docId}&assinatura=ok", volta.Headers.Location!.OriginalString);
        // A mesma volta não é processada duas vezes.
        Assert.Equal("/painel?assinatura=falhou", (await cliMedico.GetAsync(callback)).Headers.Location!.OriginalString);

        var assinado = Assert.Single((await OkJsonAsync(await cliMedico.GetAsync($"/api/appointments/{agora}/documents"))).EnumerateArray());
        Assert.Equal("signed", assinado.GetProperty("status").GetString());
        Assert.True(assinado.GetProperty("testSignature").GetBoolean());
        var codigo = assinado.GetProperty("verificationCode").GetString()!;
        Assert.Matches("^[A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}$", codigo);
        var sha = assinado.GetProperty("pdfSha256").GetString()!;
        Assert.Equal(HttpStatusCode.Conflict, (await cliMedico.PostAsync($"/api/documents/{docId}/sign", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await cliMedico.DeleteAsync($"/api/documents/{docId}")).StatusCode);

        // PDF: o mesmo arquivo para médico e paciente, com assinatura PAdES válida.
        var pdfMedico = await cliMedico.GetAsync($"/api/documents/{docId}/pdf");
        Assert.Equal(HttpStatusCode.OK, pdfMedico.StatusCode);
        Assert.Equal("application/pdf", pdfMedico.Content.Headers.ContentType!.MediaType);
        Assert.DoesNotContain("Paciente", pdfMedico.Content.Headers.ContentDisposition!.FileNameStar ?? pdfMedico.Content.Headers.ContentDisposition.FileName);
        var pdf = await pdfMedico.Content.ReadAsByteArrayAsync();
        Assert.Equal(sha, Convert.ToHexStringLower(SHA256.HashData(pdf)));
        ConferirAssinatura(pdf);

        var meus = Assert.Single((await OkJsonAsync(await cliPaciente.GetAsync("/api/my/documents"))).EnumerateArray());
        Assert.Equal("prescription", meus.GetProperty("type").GetString());
        Assert.Equal("Dra. Autora Teste", meus.GetProperty("doctorName").GetString());
        Assert.Equal(pdf, await (await cliPaciente.GetAsync($"/api/my/documents/{docId}/pdf")).Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await cliOutroPaciente.GetAsync($"/api/my/documents/{docId}/pdf")).StatusCode);
        Assert.Empty((await OkJsonAsync(await cliOutroPaciente.GetAsync("/api/my/documents"))).EnumerateArray());

        // Colega com vínculo vê no prontuário; sem vínculo, 404; recepção, 403.
        Assert.Single((await OkJsonAsync(await cliColega.GetAsync($"/api/patients/{paciente}/documents"))).EnumerateArray());
        Assert.Equal(HttpStatusCode.OK, (await cliColega.GetAsync($"/api/documents/{docId}/pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await cliSemVinculo.GetAsync($"/api/patients/{paciente}/documents")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await cliSemVinculo.GetAsync($"/api/documents/{docId}/pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await recepcao.GetAsync($"/api/documents/{docId}/pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await recepcao.GetAsync($"/api/patients/{paciente}/documents")).StatusCode);

        // Verificação pública: sem login, sem paciente nem conteúdo; aceita o código sem hífens.
        var anonimo = _factory.CreateApiClient();
        var verificacao = await anonimo.GetAsync($"/api/public/documents/{codigo.Replace("-", "").ToLowerInvariant()}");
        var publico = await OkJsonAsync(verificacao);
        Assert.Equal("signed", publico.GetProperty("status").GetString());
        Assert.Equal(sha, publico.GetProperty("pdfSha256").GetString());
        Assert.Equal("Dra. Autora Teste", publico.GetProperty("doctorName").GetString());
        Assert.DoesNotContain("Fictício", publico.GetRawText());
        Assert.DoesNotContain(paciente.ToString(), publico.GetRawText());
        Assert.False(publico.TryGetProperty("patientName", out _));
        Assert.Equal(HttpStatusCode.NotFound, (await anonimo.GetAsync("/api/public/documents/AAAA-AAAA-AAAA-AAAA")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anonimo.GetAsync("/api/public/documents/curto")).StatusCode);

        // Cancelamento: só o autor, com motivo; a verificação passa a mostrar.
        Assert.Equal(HttpStatusCode.NotFound, (await cliColega.PostAsJsonAsync($"/api/documents/{docId}/cancel", new { reason = "Erro de digitação" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await cliMedico.PostAsJsonAsync($"/api/documents/{docId}/cancel", new { reason = "" })).StatusCode);
        var cancelado = await OkJsonAsync(await cliMedico.PostAsJsonAsync($"/api/documents/{docId}/cancel", new { reason = "Erro de digitação fictício" }));
        Assert.Equal("cancelled", cancelado.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await cliMedico.PostAsJsonAsync($"/api/documents/{docId}/cancel", new { reason = "De novo" })).StatusCode);
        Assert.Equal("cancelled", (await OkJsonAsync(await anonimo.GetAsync($"/api/public/documents/{codigo}"))).GetProperty("status").GetString());
        Assert.Equal("cancelled", Assert.Single((await OkJsonAsync(await cliPaciente.GetAsync("/api/my/documents"))).EnumerateArray()).GetProperty("status").GetString());

        // Banco: conteúdo, PDF e motivo cifrados. Auditoria só com o tipo.
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var conexao = db.Database.GetDbConnection();
        await using (var cmd = conexao.CreateCommand())
        {
            if (conexao.State != System.Data.ConnectionState.Open) await conexao.OpenAsync();
            cmd.CommandText = $"SELECT \"Content\" || '|' || \"SignedPdf\" || '|' || \"CancelReason\" FROM \"MedicalDocuments\" WHERE \"Id\" = '{docId}'";
            var bruto = (string)(await cmd.ExecuteScalarAsync())!;
            Assert.DoesNotContain("Fictício", bruto);
            Assert.DoesNotContain("digitação", bruto);
            Assert.DoesNotContain("JVBER", bruto); // "%PDF" em Base64
        }

        var auditoria = await db.AuditEntries.IgnoreQueryFilters().Where(a => a.Action.StartsWith("document.") && a.TargetId == docId).ToListAsync();
        Assert.Contains(auditoria, a => a.Action == "document.created");
        Assert.Contains(auditoria, a => a.Action == "document.signed");
        Assert.Contains(auditoria, a => a.Action == "document.downloaded");
        Assert.Contains(auditoria, a => a.Action == "document.cancelled");
        Assert.All(auditoria, a => Assert.Equal("prescription", a.Data));

        // E-mail ao paciente: aviso genérico, sem o tipo do documento nem o médico.
        var aviso = Assert.Single(_factory.Emails.Todas, m => m.Kind == "document-available");
        Assert.DoesNotContain("receita", aviso.Subject + aviso.TextBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Autora", aviso.TextBody);
        Assert.EndsWith("/documentos", aviso.TextBody.Split('\n').First(l => l.Contains("http")).Trim());
    }

    [Fact]
    public async Task Atestado_recusado_no_psc_fica_pendente_e_pode_ser_assinado_de_novo_ou_descartado()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var (medico, cliMedico) = await MedicoAsync(clinica, "Dra. Autora Teste");
        var (paciente, _) = await PacienteAsync(clinica);
        var realizada = await ConsultaAsync(clinica, medico, paciente, TimeSpan.FromHours(-3), AppointmentStatuses.Completed);
        var hoje = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(-3));

        var atestado = new
        {
            type = "certificate",
            certificate = new { kind = "absence", days = 3, startDate = hoje, cid10 = "j06.9", cidAuthorized = true, notes = "Observação fictícia." }
        };
        var criado = await OkJsonAsync(await cliMedico.PostAsJsonAsync($"/api/appointments/{realizada}/documents", atestado), HttpStatusCode.Created);
        var docId = criado.GetProperty("documentId").GetGuid();

        // O médico recusa no PSC: volta com falha e o documento continua aguardando.
        var destino = await AssinarAsync(cliMedico, criado.GetProperty("authorizeUrl").GetString()!, erro: "access_denied");
        Assert.EndsWith("assinatura=falhou", destino);
        var doc = Assert.Single((await OkJsonAsync(await cliMedico.GetAsync($"/api/appointments/{realizada}/documents"))).EnumerateArray());
        Assert.Equal("pending", doc.GetProperty("status").GetString());
        Assert.Equal("J06.9", doc.GetProperty("content").GetProperty("certificate").GetProperty("cid10").GetString());

        // Nova tentativa: assina.
        var nova = await OkJsonAsync(await cliMedico.PostAsync($"/api/documents/{docId}/sign", null));
        Assert.EndsWith("assinatura=ok", await AssinarAsync(cliMedico, nova.GetProperty("authorizeUrl").GetString()!));
        ConferirAssinatura(await (await cliMedico.GetAsync($"/api/documents/{docId}/pdf")).Content.ReadAsByteArrayAsync());

        // Pedido de exames com muitos itens (várias páginas): descartado antes de assinar.
        var exames = new
        {
            type = "exam_request",
            examRequest = new { exams = Enumerable.Range(1, 30).Select(i => $"Exame fictício número {i} com descrição longa para quebrar a página").ToArray(), clinicalIndication = "Indicação fictícia." }
        };
        var pedido = await OkJsonAsync(await cliMedico.PostAsJsonAsync($"/api/appointments/{realizada}/documents", exames), HttpStatusCode.Created);
        var pedidoId = pedido.GetProperty("documentId").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await cliMedico.DeleteAsync($"/api/documents/{pedidoId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await cliMedico.PostAsync($"/api/documents/{pedidoId}/sign", null)).StatusCode);
        // A volta de uma ida antiga, depois do descarte, só falha.
        Assert.EndsWith("assinatura=falhou", await AssinarAsync(cliMedico, pedido.GetProperty("authorizeUrl").GetString()!));

        // Receita longa (várias páginas) assinada.
        var longa = new
        {
            type = "prescription",
            prescription = new
            {
                items = Enumerable.Range(1, 20).Select(i => new
                {
                    medication = $"Medicamento fictício {i} 100 mg",
                    dosage = string.Join(' ', Enumerable.Repeat("Posologia fictícia de teste com bastante texto.", 8)),
                    quantity = "1 caixa"
                }).ToArray(),
                notes = (string?)null
            }
        };
        var receita = await OkJsonAsync(await cliMedico.PostAsJsonAsync($"/api/appointments/{realizada}/documents", longa), HttpStatusCode.Created);
        Assert.EndsWith("assinatura=ok", await AssinarAsync(cliMedico, receita.GetProperty("authorizeUrl").GetString()!));
        var pdfLongo = await (await cliMedico.GetAsync($"/api/documents/{receita.GetProperty("documentId").GetGuid()}/pdf")).Content.ReadAsByteArrayAsync();
        Assert.True(Regex.Matches(Encoding.Latin1.GetString(pdfLongo), @"/Type\s*/Page[^s]").Count > 1);
        ConferirAssinatura(pdfLongo);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var acoes = await db.AuditEntries.IgnoreQueryFilters().Where(a => a.TargetId == docId || a.TargetId == pedidoId).Select(a => a.Action).ToListAsync();
        Assert.Contains("document.signature_failed", acoes);
        Assert.Contains("document.discarded", acoes);
    }

    [Fact]
    public async Task Outra_clinica_nao_ve_e_a_copia_dos_dados_lista_os_documentos_assinados()
    {
        var clinica = await TestData.CriarClinicaAsync(_factory);
        var (medico, cliMedico) = await MedicoAsync(clinica, "Dra. Autora Teste");
        var (paciente, cliPaciente) = await PacienteAsync(clinica);
        var consulta = await ConsultaAsync(clinica, medico, paciente, TimeSpan.FromMinutes(-10));
        var assinado = await OkJsonAsync(await cliMedico.PostAsJsonAsync($"/api/appointments/{consulta}/documents", Receita), HttpStatusCode.Created);
        await AssinarAsync(cliMedico, assinado.GetProperty("authorizeUrl").GetString()!);
        var docId = assinado.GetProperty("documentId").GetGuid();
        // Um que só aguarda assinatura não entra na cópia.
        await OkJsonAsync(await cliMedico.PostAsJsonAsync($"/api/appointments/{consulta}/documents",
            new { type = "certificate", certificate = new { kind = "attendance" } }), HttpStatusCode.Created);

        var outraClinica = await TestData.CriarClinicaAsync(_factory);
        var (_, cliDeFora) = await MedicoAsync(outraClinica, "Dr. De Fora");
        Assert.Equal(HttpStatusCode.NotFound, (await cliDeFora.GetAsync($"/api/documents/{docId}/pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await cliDeFora.GetAsync($"/api/appointments/{consulta}/documents")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await cliDeFora.PostAsync($"/api/documents/{docId}/cancel", JsonContent.Create(new { reason = "x" }))).StatusCode);

        var pedido = await OkJsonAsync(await cliPaciente.PostAsJsonAsync("/api/privacy/requests", new { type = "copy" }), HttpStatusCode.Created);
        var id = pedido.GetProperty("id").GetGuid();
        var admin = _factory.CreateApiClient();
        await TestData.EntrarComoAdminAsync(_factory, admin, clinica);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/admin/privacy-requests/{id}/complete", null)).StatusCode);
        var copia = await OkJsonAsync(await cliPaciente.GetAsync($"/api/privacy/requests/{id}/export"));
        var documento = Assert.Single(copia.GetProperty("documentos").EnumerateArray());
        Assert.Equal("Receita", documento.GetProperty("tipo").GetString());
        Assert.Equal("Assinado", documento.GetProperty("situacao").GetString());
    }

    /// <summary>Confere a assinatura PAdES: ByteRange cobre o arquivo todo menos o CMS, e o CMS confere com o certificado.</summary>
    private static void ConferirAssinatura(byte[] pdf)
    {
        var texto = Encoding.Latin1.GetString(pdf);
        Assert.StartsWith("%PDF", texto);
        Assert.Contains("/SubFilter/ETSI.CAdES.detached", texto);
        Assert.DoesNotContain("adbe.pkcs7", texto);
        var range = ByteRange().Match(texto);
        Assert.True(range.Success, "PDF sem ByteRange");
        var (a, b, c, d) = (int.Parse(range.Groups[1].Value), int.Parse(range.Groups[2].Value), int.Parse(range.Groups[3].Value), int.Parse(range.Groups[4].Value));
        Assert.Equal(0, a);
        Assert.Equal(pdf.Length, c + d);
        Assert.Equal('<', (char)pdf[b]);
        Assert.Equal('>', (char)pdf[c - 1]);

        var hex = texto.Substring(b + 1, c - b - 2);
        var der = Convert.FromHexString(hex);
        var conteudo = pdf.AsSpan(a, b).ToArray().Concat(pdf.AsSpan(c, d).ToArray()).ToArray();
        var cms = new CmsSignedData(new CmsProcessableByteArray(conteudo), Org.BouncyCastle.Asn1.Cms.ContentInfo.GetInstance(new Asn1InputStream(der).ReadObject()));
        var signer = Assert.Single(cms.GetSignerInfos().GetSigners());
        var cert = Assert.Single(cms.GetCertificates().EnumerateMatches(signer.SignerID));
        Assert.True(signer.Verify(cert));
        Assert.NotNull(signer.SignedAttributes[PkcsObjectIdentifiers.IdAASigningCertificateV2]);
        Assert.Contains("Assinatura de teste do Telemed", cert.SubjectDN.ToString());
    }

    [GeneratedRegex(@"/ByteRange\s*\[\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s*\]")]
    private static partial Regex ByteRange();
}
