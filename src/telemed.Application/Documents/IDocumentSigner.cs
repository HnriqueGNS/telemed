namespace telemed.Application.Documents;

/// <summary>
/// Assinador em nuvem do médico (PSC credenciado pelo ITI). O Telemed nunca recebe a chave: manda o hash e recebe a assinatura.
/// </summary>
public interface IDocumentSigner
{
    /// <summary>Falso quando nenhum PSC foi configurado: a emissão fica indisponível.</summary>
    bool IsAvailable => true;

    /// <summary>Assinatura de desenvolvimento, sem valor ICP-Brasil.</summary>
    bool IsTest { get; }

    /// <summary>URL de autorização do PSC (OAuth 2.0 com PKCE S256).</summary>
    string AuthorizeUrl(string state, string codeChallenge);

    /// <summary>Troca o código de autorização pela sessão de assinatura, com o certificado do médico.</summary>
    Task<ISignerSession> OpenAsync(string code, string codeVerifier, CancellationToken ct = default);
}

public interface ISignerSession
{
    /// <summary>Certificado do signatário (DER).</summary>
    byte[] Certificate { get; }

    /// <summary>Certificados intermediários devolvidos pelo PSC (DER), se houver.</summary>
    IReadOnlyList<byte[]> Chain { get; }

    /// <summary>Assina um hash SHA-256 (RSA PKCS#1 v1.5) com a chave do médico, no PSC.</summary>
    Task<byte[]> SignSha256Async(byte[] hash, CancellationToken ct = default);
}

/// <summary>Falha do PSC (recusa, código inválido, indisponível). A mensagem não tem dado do documento.</summary>
public sealed class SignerException(string message, Exception? inner = null) : Exception(message, inner);
