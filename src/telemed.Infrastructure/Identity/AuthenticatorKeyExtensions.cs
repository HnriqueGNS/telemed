using Microsoft.AspNetCore.Identity;

namespace telemed.Infrastructure.Identity;

public static class AuthenticatorKeyExtensions
{
    /// <summary>
    /// Devolve a chave do app autenticador ainda não confirmada e só cria uma nova quando não existe nenhuma.
    /// Assim, sair e entrar de novo antes de ativar o 2FA não invalida o QR code que a pessoa já escaneou.
    /// Criar a chave troca o security stamp: quando <c>Created</c> for true, renove o cookie da sessão.
    /// </summary>
    public static async Task<(string Key, bool Created)> GetOrCreateAuthenticatorKeyAsync(
        this UserManager<ApplicationUser> users, ApplicationUser user)
    {
        var key = await users.GetAuthenticatorKeyAsync(user);
        if (!string.IsNullOrEmpty(key))
        {
            return (key, false);
        }

        var result = await users.ResetAuthenticatorKeyAsync(user);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException("Não foi possível gerar a chave do autenticador.");
        }

        key = await users.GetAuthenticatorKeyAsync(user);
        return (key!, true);
    }
}
