using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using telemed.Domain.Entities;
using telemed.Infrastructure.Identity;
using telemed.Infrastructure.Persistence;

namespace telemed.Api.Tests;

internal static class TestData
{
    public const string Senha = "Senha@Teste2026";

    public const string VersaoTermos = "1.0";

    /// <summary>Cria uma clínica; por padrão já com os termos v1.0 publicados, que o cadastro exige.</summary>
    public static async Task<Guid> CriarClinicaAsync(TelemedApiFactory factory, bool comTermos = true)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var clinic = new Clinic { Id = Guid.NewGuid(), Name = "Clínica Teste" };
        db.Clinics.Add(clinic);
        await db.SaveChangesAsync();

        if (comTermos)
        {
            using (db.UseClinicScope(clinic.Id))
            {
                db.TermsVersions.Add(new TermsVersion { Version = VersaoTermos, Content = "Termos de teste da clínica, versão inicial." });
                await db.SaveChangesAsync();
            }
        }

        return clinic.Id;
    }

    /// <summary>
    /// Cadastra pela API (como paciente), confirma o e-mail direto pelo UserManager (o fluxo do link tem
    /// testes próprios) e, se pedido, troca o perfil.
    /// </summary>
    public static async Task<string> CadastrarAsync(
        TelemedApiFactory factory, HttpClient client, string? perfil = null, Guid? clinicId = null, bool confirmarEmail = true)
    {
        var clinica = clinicId ?? await CriarClinicaAsync(factory);
        var email = $"usuario.{Guid.NewGuid():N}@exemplo.test";
        var resposta = await client.PostAsJsonAsync("/api/auth/register",
            new { fullName = "Usuário Teste", email, password = Senha, clinicId = clinica, termsVersion = VersaoTermos });
        Assert.Equal(HttpStatusCode.Created, resposta.StatusCode);

        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByEmailAsync(email))!;
        if (confirmarEmail)
        {
            user.EmailConfirmed = true;
            await users.UpdateAsync(user);
        }

        if (perfil is not null)
        {
            await users.RemoveFromRoleAsync(user, Roles.Patient);
            await users.AddToRoleAsync(user, perfil);
        }

        return email;
    }

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage resposta) =>
        await resposta.Content.ReadFromJsonAsync<JsonElement>();

    /// <summary>Cadastra, entra e ativa o 2FA: o cliente sai logado como admin com acesso clínico.</summary>
    public static async Task EntrarComoAdminAsync(TelemedApiFactory factory, HttpClient client, Guid clinicId)
    {
        var email = await CadastrarAsync(factory, client, perfil: Roles.Admin, clinicId: clinicId);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new { email, password = Senha })).StatusCode);
        var uri = (await JsonAsync(await client.PostAsync("/api/auth/2fa/setup", null))).GetProperty("otpauthUri").GetString()!;
        var chave = Regex.Match(uri, "secret=([A-Z2-7]+)").Groups[1].Value;
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/2fa/enable", new { code = Totp.Codigo(chave) })).StatusCode);
    }

    /// <summary>Cadastra e entra como paciente.</summary>
    public static async Task EntrarComoPacienteAsync(TelemedApiFactory factory, HttpClient client, Guid clinicId)
    {
        var email = await CadastrarAsync(factory, client, clinicId: clinicId);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new { email, password = Senha })).StatusCode);
    }
}

/// <summary>TOTP (RFC 6238, SHA-1, 6 dígitos, 30 s), como o app autenticador calcula.</summary>
internal static class Totp
{
    public static string Codigo(string base32, DateTimeOffset? quando = null)
    {
        var contador = (quando ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds() / 30;
        var bytes = BitConverter.GetBytes(contador);
        if (BitConverter.IsLittleEndian)
        {
            Array.Reverse(bytes);
        }

        var hash = HMACSHA1.HashData(Base32(base32), bytes);
        var offset = hash[^1] & 0x0F;
        var valor = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (valor % 1_000_000).ToString("D6");
    }

    private static byte[] Base32(string texto)
    {
        const string alfabeto = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var limpo = texto.Replace(" ", "").TrimEnd('=').ToUpperInvariant();
        var saida = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in limpo)
        {
            buffer = (buffer << 5) | alfabeto.IndexOf(c);
            bits += 5;
            if (bits >= 8)
            {
                saida.Add((byte)(buffer >> (bits - 8)));
                bits -= 8;
            }
        }
        return saida.ToArray();
    }
}
