using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using telemed.Application.Documents;

namespace telemed.Infrastructure.Documents;

/// <summary>
/// PSC com a API padrão do ITI para prestadores de serviço de confiança (OAuth 2.0 com PKCE; rotas /v0/oauth/*).
/// Uma autorização por assinatura (escopo single_signature). O hash vai ao PSC, a assinatura volta (formato RAW).
/// Precisa ser homologado com o PSC contratado (spec documentos, pendências).
/// </summary>
public sealed class PscDocumentSigner(HttpClient http, IOptions<SignatureOptions> options) : IDocumentSigner
{
    /// <summary>OID do SHA-256, usado pelo PSC para montar o DigestInfo.</summary>
    private const string Sha256Oid = "2.16.840.1.101.3.4.2.1";

    private PscOptions Psc => options.Value.Psc;
    private string BaseUrl => Psc.BaseUrl!.TrimEnd('/');

    public bool IsTest => false;

    public string AuthorizeUrl(string state, string codeChallenge) =>
        QueryHelpers.AddQueryString($"{BaseUrl}/v0/oauth/authorize", new Dictionary<string, string?>
        {
            ["response_type"] = "code",
            ["client_id"] = Psc.ClientId,
            ["redirect_uri"] = Psc.RedirectUri,
            ["scope"] = Psc.Scope,
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256",
            ["state"] = state
        });

    public async Task<ISignerSession> OpenAsync(string code, string codeVerifier, CancellationToken ct = default)
    {
        using var tokenResponse = await SendAsync(new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/v0/oauth/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = Psc.ClientId!,
                ["client_secret"] = Psc.ClientSecret!,
                ["code"] = code,
                ["redirect_uri"] = Psc.RedirectUri!,
                ["code_verifier"] = codeVerifier
            })
        }, ct);
        var token = Read(tokenResponse, "access_token");

        var discovery = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/v0/oauth/certificate-discovery");
        discovery.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var certificates = await SendAsync(discovery, ct);
        if (!certificates.RootElement.TryGetProperty("certificates", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)
        {
            throw new SignerException("O PSC não devolveu o certificado.");
        }

        var first = list[0];
        var alias = first.GetProperty("alias").GetString() ?? throw new SignerException("O PSC não devolveu o certificado.");
        var der = Pem(first.GetProperty("certificate").GetString());
        return new Session(this, token, alias, der);
    }

    private async Task<byte[]> SignAsync(string token, string alias, byte[] hash, CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/v0/oauth/signature")
        {
            Content = JsonContent.Create(new
            {
                certificate_alias = alias,
                hashes = new[]
                {
                    new { id = "1", alias = "documento", hash = Convert.ToBase64String(hash), hash_algorithm = Sha256Oid, signature_format = "RAW" }
                }
            })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await SendAsync(request, ct);
        if (!response.RootElement.TryGetProperty("signatures", out var signatures) || signatures.ValueKind != JsonValueKind.Array || signatures.GetArrayLength() == 0)
        {
            throw new SignerException("O PSC não devolveu a assinatura.");
        }

        var raw = signatures[0].GetProperty("raw_signature").GetString();
        return Convert.FromBase64String(raw ?? throw new SignerException("O PSC não devolveu a assinatura."));
    }

    /// <summary>Erros do PSC viram SignerException sem o corpo da resposta (que pode trazer dados do médico).</summary>
    private async Task<JsonDocument> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using (request)
        {
            HttpResponseMessage response;
            try
            {
                response = await http.SendAsync(request, ct);
            }
            catch (HttpRequestException e)
            {
                throw new SignerException("O PSC não respondeu.", e);
            }
            catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
            {
                throw new SignerException("O PSC não respondeu a tempo.", e);
            }

            using (response)
            {
                if (!response.IsSuccessStatusCode)
                {
                    throw new SignerException($"O PSC recusou o pedido (HTTP {(int)response.StatusCode}).");
                }

                try
                {
                    return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                }
                catch (JsonException e)
                {
                    throw new SignerException("Resposta do PSC em formato inesperado.", e);
                }
            }
        }
    }

    private static string Read(JsonDocument json, string property) =>
        json.RootElement.TryGetProperty(property, out var value) && value.GetString() is { Length: > 0 } text
            ? text
            : throw new SignerException("Resposta do PSC sem " + property + ".");

    /// <summary>O certificado vem em Base64 (DER), às vezes dentro de um PEM.</summary>
    private static byte[] Pem(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new SignerException("O PSC não devolveu o certificado.");
        var body = string.Concat(value.Split('\n').Where(l => !l.StartsWith("-----", StringComparison.Ordinal)).Select(l => l.Trim()));
        try
        {
            return Convert.FromBase64String(body);
        }
        catch (FormatException e)
        {
            throw new SignerException("Certificado do PSC em formato inesperado.", e);
        }
    }

    private sealed class Session(PscDocumentSigner owner, string token, string alias, byte[] certificate) : ISignerSession
    {
        public byte[] Certificate => certificate;
        public IReadOnlyList<byte[]> Chain => [];
        public Task<byte[]> SignSha256Async(byte[] hash, CancellationToken ct = default) => owner.SignAsync(token, alias, hash, ct);
    }
}
