using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using telemed.Application.Email;

namespace telemed.Infrastructure.Email;

public static class EmailServiceCollectionExtensions
{
    public static IServiceCollection AddTelemedEmail(this IServiceCollection services, IConfiguration config, IHostEnvironment env)
    {
        services.Configure<EmailOptions>(config.GetSection(EmailOptions.Section));
        services.AddSingleton<IEmailSender>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<EmailOptions>>().Value;
            var provider = string.IsNullOrWhiteSpace(options.Provider) && env.IsDevelopment() ? "File" : options.Provider;

            if (string.IsNullOrWhiteSpace(options.LinkBaseUrl) || !Uri.TryCreate(options.LinkBaseUrl, UriKind.Absolute, out _))
            {
                throw new InvalidOperationException("Email:LinkBaseUrl não está configurado com o endereço do front-end.");
            }

            return provider switch
            {
                "File" => new FileEmailSender(
                    string.IsNullOrWhiteSpace(options.PickupDirectory)
                        ? Path.Combine(Path.GetTempPath(), "telemed-emails")
                        : options.PickupDirectory,
                    sp.GetRequiredService<ILogger<FileEmailSender>>()),
                "Smtp" => new SmtpEmailSender(ValidSmtp(options.Smtp, env), sp.GetRequiredService<ILogger<SmtpEmailSender>>()),
                null or "" => throw new InvalidOperationException("Email:Provider não está configurado."),
                _ => throw new InvalidOperationException($"Provedor de e-mail desconhecido: {provider}.")
            };
        });
        return services;
    }

    /// <summary>Falha na subida, e não no primeiro envio, se o SMTP estiver incompleto ou sem TLS fora de Development.</summary>
    private static SmtpOptions ValidSmtp(SmtpOptions smtp, IHostEnvironment env)
    {
        if (string.IsNullOrWhiteSpace(smtp.Host) || string.IsNullOrWhiteSpace(smtp.FromAddress) || smtp.Port is < 1 or > 65535)
        {
            throw new InvalidOperationException("Email:Smtp precisa de Host, Port e FromAddress.");
        }

        if (!MimeKit.MailboxAddress.TryParse(smtp.FromAddress, out _))
        {
            throw new InvalidOperationException("Email:Smtp:FromAddress não é um e-mail válido.");
        }

        if (smtp.Security == SmtpSecurity.None && !env.IsDevelopment())
        {
            throw new InvalidOperationException("Email:Smtp:Security = None só é aceito em Development.");
        }

        return smtp;
    }
}
