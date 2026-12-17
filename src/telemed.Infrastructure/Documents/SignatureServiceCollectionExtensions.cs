using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using telemed.Application.Documents;

namespace telemed.Infrastructure.Documents;

public static class SignatureServiceCollectionExtensions
{
    /// <summary>
    /// Escolhe o assinador por Signature:Provider. Sem provedor: em Development e nos testes, o de desenvolvimento;
    /// fora deles, a emissão fica indisponível (a API sobe, mas não emite documentos). "Psc" incompleto impede a subida.
    /// </summary>
    public static IServiceCollection AddTelemedSignature(this IServiceCollection services, IConfiguration config, IHostEnvironment env)
    {
        services.Configure<SignatureOptions>(config.GetSection(SignatureOptions.Section));
        services.AddHttpClient<PscDocumentSigner>(c => c.Timeout = TimeSpan.FromSeconds(30));
        services.AddSingleton<DevDocumentSigner>();
        services.AddScoped<IDocumentSigner>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<SignatureOptions>>().Value;
            var devAllowed = env.IsDevelopment() || env.IsEnvironment("Testing");
            var provider = string.IsNullOrWhiteSpace(options.Provider) && devAllowed ? SignatureOptions.DevProvider : options.Provider;
            return provider switch
            {
                SignatureOptions.DevProvider when devAllowed => sp.GetRequiredService<DevDocumentSigner>(),
                SignatureOptions.DevProvider => throw new InvalidOperationException("Signature:Provider \"Dev\" só é aceito em Development."),
                SignatureOptions.PscProvider => ValidPsc(options.Psc, devAllowed) ? sp.GetRequiredService<PscDocumentSigner>() : throw new InvalidOperationException(
                    "Signature:Psc precisa de BaseUrl e RedirectUri (https), ClientId e ClientSecret."),
                null or "" => new UnavailableSigner(),
                _ => throw new InvalidOperationException($"Provedor de assinatura desconhecido: {provider}.")
            };
        });
        return services;
    }

    private static bool ValidPsc(PscOptions psc, bool devAllowed) =>
        IsUrl(psc.BaseUrl, devAllowed) && IsUrl(psc.RedirectUri, devAllowed)
        && !string.IsNullOrWhiteSpace(psc.ClientId) && !string.IsNullOrWhiteSpace(psc.ClientSecret);

    private static bool IsUrl(string? value, bool allowHttp) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || (allowHttp && uri.Scheme == Uri.UriSchemeHttp));

    /// <summary>Sem PSC configurado: a emissão responde 503 com uma mensagem clara.</summary>
    private sealed class UnavailableSigner : IDocumentSigner
    {
        public bool IsAvailable => false;
        public bool IsTest => false;
        public string AuthorizeUrl(string state, string codeChallenge) => throw new SignerException("Assinatura digital não configurada.");
        public Task<ISignerSession> OpenAsync(string code, string codeVerifier, CancellationToken ct = default) =>
            throw new SignerException("Assinatura digital não configurada.");
    }
}
