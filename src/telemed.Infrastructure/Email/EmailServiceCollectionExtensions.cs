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
                null or "" => throw new InvalidOperationException("Email:Provider não está configurado."),
                _ => throw new InvalidOperationException($"Provedor de e-mail desconhecido: {provider}.")
            };
        });
        return services;
    }
}
