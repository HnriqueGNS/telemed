namespace telemed.Application.Consents;

/// <summary>
/// Termos da clínica e consentimento do paciente (spec docs/specs/telas-do-paciente.md, decisões 3 e 4).
/// Tudo, exceto GetCurrentTermsAsync, opera na clínica do contexto atual.
/// </summary>
public interface IConsentService
{
    /// <summary>Versão vigente dos termos de uma clínica, para leitura pública (tela de cadastro).</summary>
    Task<TermsInfo?> GetCurrentTermsAsync(Guid clinicId, CancellationToken ct = default);

    Task<ConsentStatusInfo> GetStatusAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Usar antes de agendar, remarcar ou entrar em teleconsulta (decisão 4).</summary>
    Task<bool> HasActiveConsentAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Aceita a versão vigente. version precisa ser a que a pessoa leu: se mudou, nada é gravado.</summary>
    Task<AcceptResult> AcceptAsync(Guid userId, string version, CancellationToken ct = default);

    /// <summary>Revoga o consentimento mais recente. As consultas marcadas não são canceladas (decisão 3).</summary>
    Task<RevokeResult> RevokeAsync(Guid userId, CancellationToken ct = default);

    Task<IReadOnlyList<TermsInfo>> ListTermsAsync(CancellationToken ct = default);

    Task<PublishResult> PublishTermsAsync(string version, string content, IReadOnlyList<string> changes, Guid publishedBy, CancellationToken ct = default);
}

public enum ConsentStatus
{
    /// <summary>Nunca aceitou.</summary>
    Pending,
    /// <summary>Aceitou a versão vigente.</summary>
    Active,
    /// <summary>Aceitou uma versão anterior à vigente.</summary>
    Outdated,
    /// <summary>Revogou o último aceite.</summary>
    Revoked
}

public enum AcceptResult { Accepted, AlreadyActive, VersionMismatch, NoTerms }

public enum RevokeResult { Revoked, NothingToRevoke }

public enum PublishResult { Published, VersionExists }

public sealed record TermsInfo(
    Guid Id,
    string Version,
    string Content,
    IReadOnlyList<string> Changes,
    DateTime EffectiveFrom,
    DateTime PublishedAt);

public sealed record ConsentHistoryItem(string Version, DateTime GrantedAt, DateTime? RevokedAt);

public sealed record ConsentStatusInfo(
    ConsentStatus Status,
    string? AcceptedVersion,
    DateTime? AcceptedAt,
    DateTime? RevokedAt,
    TermsInfo? CurrentTerms,
    IReadOnlyList<ConsentHistoryItem> History);
