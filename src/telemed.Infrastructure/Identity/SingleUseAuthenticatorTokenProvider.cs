using Microsoft.AspNetCore.Identity;

namespace telemed.Infrastructure.Identity;

/// <summary>
/// Código do app autenticador de uso único (RFC 6238, seção 5.2): depois de aceito, o mesmo código não vale de novo,
/// nem em outra sessão. Vale para o login, a ativação e a desativação do 2FA.
/// </summary>
public sealed class SingleUseAuthenticatorTokenProvider : AuthenticatorTokenProvider<ApplicationUser>
{
    private const string Store = "Telemed";
    private const string UsedCodes = "UsedAuthenticatorCodes";

    // O Identity aceita o código de até 90 s antes ou depois da hora certa: a lista cobre essa janela com folga.
    private static readonly TimeSpan Remember = TimeSpan.FromMinutes(5);

    public override async Task<bool> ValidateAsync(string purpose, string token, UserManager<ApplicationUser> manager, ApplicationUser user)
    {
        if (!await base.ValidateAsync(purpose, token, manager, user))
        {
            return false;
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var used = Parse(await manager.GetAuthenticationTokenAsync(user, Store, UsedCodes))
            .Where(u => now - u.At < Remember.TotalSeconds)
            .ToList();
        if (used.Any(u => u.Code == token))
        {
            return false;
        }

        used.Add((token, now));
        // Dois pedidos com o mesmo código ao mesmo tempo: o concurrency stamp da conta recusa a segunda gravação.
        var saved = await manager.SetAuthenticationTokenAsync(user, Store, UsedCodes, string.Join(';', used.Select(u => $"{u.Code}:{u.At}")));
        return saved.Succeeded;
    }

    private static IEnumerable<(string Code, long At)> Parse(string? value)
    {
        foreach (var item in (value ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = item.Split(':');
            if (parts.Length == 2 && long.TryParse(parts[1], out var at))
            {
                yield return (parts[0], at);
            }
        }
    }
}
