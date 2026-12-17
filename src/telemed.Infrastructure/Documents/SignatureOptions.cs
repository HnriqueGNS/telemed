namespace telemed.Infrastructure.Documents;

/// <summary>Assinatura dos documentos médicos (spec documentos, "Configuração da assinatura").</summary>
public sealed class SignatureOptions
{
    public const string Section = "Signature";
    public const string DevProvider = "Dev";
    public const string PscProvider = "Psc";

    /// <summary>"Psc" (PSC com a API padrão do ITI) ou "Dev" (só em Development, sem valor ICP-Brasil).</summary>
    public string? Provider { get; set; }

    public PscOptions Psc { get; set; } = new();
}

public sealed class PscOptions
{
    /// <summary>Endereço da API do PSC (ex.: https://certificado.vidaas.com.br).</summary>
    public string? BaseUrl { get; set; }
    public string? ClientId { get; set; }

    /// <summary>Segredo: só por variável de ambiente ou user-secrets, nunca no appsettings versionado.</summary>
    public string? ClientSecret { get; set; }

    /// <summary>URL pública de /api/documents/signature/callback, cadastrada no PSC.</summary>
    public string? RedirectUri { get; set; }

    /// <summary>Escopo da autorização: uma assinatura por autorização.</summary>
    public string Scope { get; set; } = "single_signature";
}
