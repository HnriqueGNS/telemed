using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using telemed.Application.Email;
using telemed.Infrastructure.Email;
using telemed.Infrastructure.Identity;

namespace telemed.Api.Services;

/// <summary>
/// Mensagens de conta (confirmação de e-mail e redefinição de senha). O texto é genérico de propósito:
/// sem nome da pessoa, da clínica, dado de saúde ou CPF.
/// </summary>
public sealed class AccountEmails(IEmailSender sender, IOptions<EmailOptions> options, ILogger<AccountEmails> logger)
{
    public Task SendEmailConfirmationAsync(ApplicationUser user, string token, CancellationToken ct = default) =>
        SendAsync(user, "email-confirmation", "Confirme seu e-mail no Telemed", Link("confirmar-email", user, token), """
            Olá,

            Recebemos um cadastro no Telemed com este e-mail. Para ativar a conta, abra o link abaixo:

            {0}

            O link vale por 24 horas. Se você não fez este cadastro, ignore esta mensagem.
            """, ct);

    public Task SendPasswordResetAsync(ApplicationUser user, string token, CancellationToken ct = default) =>
        SendAsync(user, "password-reset", "Redefinição de senha do Telemed", Link("redefinir-senha", user, token), """
            Olá,

            Recebemos um pedido para redefinir a senha da sua conta no Telemed. Para criar uma nova senha, abra o link abaixo:

            {0}

            O link vale por 30 minutos e pode ser usado uma única vez. A verificação em duas etapas continua valendo.
            Se você não fez este pedido, ignore esta mensagem: sua senha atual continua a mesma.
            """, ct);

    /// <summary>Tokens do Identity têm "+" e "/": vão no link em Base64 URL e voltam por DecodeToken.</summary>
    public static string EncodeToken(string token) => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));

    public static string? DecodeToken(string encoded)
    {
        try
        {
            return Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(encoded));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private string Link(string path, ApplicationUser user, string token)
    {
        var baseUrl = options.Value.LinkBaseUrl!.TrimEnd('/');
        return $"{baseUrl}/{path}?u={user.Id}&t={EncodeToken(token)}";
    }

    private async Task SendAsync(ApplicationUser user, string kind, string subject, string link, string template, CancellationToken ct)
    {
        try
        {
            await sender.SendAsync(new EmailMessage(user.Email!, subject, string.Format(template, link), kind), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Sem destinatário nem link no log. A pessoa pode pedir o reenvio.
            logger.LogError(ex, "Falha ao enviar o e-mail {Kind}", kind);
        }
    }
}
