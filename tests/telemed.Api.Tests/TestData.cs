using System.Net.Http.Json;
using System.Security.Cryptography;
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

    public static async Task<Guid> CriarClinicaAsync(TelemedApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var clinic = new Clinic { Id = Guid.NewGuid(), Name = "Clínica Teste" };
        db.Clinics.Add(clinic);
        await db.SaveChangesAsync();
        return clinic.Id;
    }

    /// <summary>Cadastra pela API (como paciente) e, se pedido, troca o perfil direto pelo UserManager.</summary>
    public static async Task<string> CadastrarAsync(TelemedApiFactory factory, HttpClient client, string? perfil = null)
    {
        var clinicId = await CriarClinicaAsync(factory);
        var email = $"usuario.{Guid.NewGuid():N}@exemplo.test";
        var resposta = await client.PostAsJsonAsync("/api/auth/register",
            new { fullName = "Usuário Teste", email, password = Senha, clinicId });
        Assert.Equal(System.Net.HttpStatusCode.Created, resposta.StatusCode);

        if (perfil is not null)
        {
            using var scope = factory.Services.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await users.FindByEmailAsync(email);
            await users.RemoveFromRoleAsync(user!, Roles.Patient);
            await users.AddToRoleAsync(user!, perfil);
        }

        return email;
    }

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage resposta) =>
        await resposta.Content.ReadFromJsonAsync<JsonElement>();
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
