using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using MimeKit;
using telemed.Application.Email;

namespace telemed.Infrastructure.Email;

/// <summary>
/// Envio por SMTP, para qualquer provedor (Email:Smtp). Abre uma conexão por mensagem: o volume é de e-mails
/// de conta, baixo. Host e FromAddress foram conferidos na subida (EmailServiceCollectionExtensions). O log registra só o tipo da mensagem, nunca o destinatário nem o link.
/// </summary>
public sealed class SmtpEmailSender(SmtpOptions options, ILogger<SmtpEmailSender> logger) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken ct = default)
    {
        var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress(options.FromName, options.FromAddress!));
        mime.To.Add(MailboxAddress.Parse(message.To));
        mime.Subject = message.Subject;
        mime.Body = new TextPart("plain") { Text = message.TextBody };

        using var client = new SmtpClient { Timeout = (int)TimeSpan.FromSeconds(30).TotalMilliseconds };
        await client.ConnectAsync(options.Host!, options.Port, options.Security switch
        {
            SmtpSecurity.SslOnConnect => SecureSocketOptions.SslOnConnect,
            SmtpSecurity.None => SecureSocketOptions.None,
            _ => SecureSocketOptions.StartTls
        }, ct);

        if (!string.IsNullOrEmpty(options.Username))
        {
            await client.AuthenticateAsync(options.Username, options.Password ?? "", ct);
        }

        await client.SendAsync(new SendRequest(mime), ct);
        await client.DisconnectAsync(true, ct);
        logger.LogInformation("E-mail {Kind} enviado por SMTP", message.Kind);
    }
}
