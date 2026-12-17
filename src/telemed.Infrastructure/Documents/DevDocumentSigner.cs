using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.WebUtilities;
using telemed.Application.Documents;

namespace telemed.Infrastructure.Documents;

/// <summary>
/// Assinador de desenvolvimento: simula a ida e a volta do PSC (com PKCE de verdade) e assina com um certificado
/// autoassinado gerado na subida. Sem valor ICP-Brasil; a API só o aceita em Development.
/// </summary>
/// <remarks>
/// Não é IDisposable de propósito: o assinador escopado (IDocumentSigner) devolve esta instância única, e o contêiner
/// descartaria a chave ao fim de cada requisição.
/// </remarks>
public sealed class DevDocumentSigner : IDocumentSigner
{
    public const string SubjectName = "Assinatura de teste do Telemed (sem valor ICP-Brasil)";
    public const string CodePrefix = "dev.";

    private readonly RSA _key = RSA.Create(2048);
    private readonly byte[] _certificate;

    public DevDocumentSigner()
    {
        var request = new CertificateRequest($"CN={SubjectName}", _key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, true));
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        _certificate = cert.Export(X509ContentType.Cert);
    }

    public bool IsTest => true;

    /// <summary>Página de desenvolvimento que volta direto para o callback, autorizando.</summary>
    public string AuthorizeUrl(string state, string codeChallenge) =>
        QueryHelpers.AddQueryString("/api/documents/signature/dev-authorize", new Dictionary<string, string?>
        {
            ["state"] = state,
            ["code_challenge"] = codeChallenge
        });

    /// <summary>O código é "dev." + code_challenge: confere o PKCE como o PSC faria.</summary>
    public Task<ISignerSession> OpenAsync(string code, string codeVerifier, CancellationToken ct = default)
    {
        var expected = CodePrefix + Pkce.Challenge(codeVerifier);
        if (!CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(code), System.Text.Encoding.ASCII.GetBytes(expected)))
        {
            throw new SignerException("Código de autorização inválido.");
        }

        return Task.FromResult<ISignerSession>(new Session(_key, _certificate));
    }

    private sealed class Session(RSA key, byte[] certificate) : ISignerSession
    {
        public byte[] Certificate => certificate;
        public IReadOnlyList<byte[]> Chain => [];

        public Task<byte[]> SignSha256Async(byte[] hash, CancellationToken ct = default) =>
            Task.FromResult(key.SignHash(hash, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }
}

/// <summary>PKCE S256 (RFC 7636).</summary>
public static class Pkce
{
    public static string NewVerifier() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    public static string Challenge(string verifier) =>
        WebEncoders.Base64UrlEncode(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(verifier)));
}
