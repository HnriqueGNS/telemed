using Microsoft.EntityFrameworkCore;
using telemed.Application.Abstractions;
using telemed.Application.Auditing;
using telemed.Application.Consents;
using telemed.Domain.Entities;
using telemed.Infrastructure.Persistence;

namespace telemed.Infrastructure.Consents;

public sealed class ConsentService(AppDbContext db, IAuditLog audit, ICurrentUser currentUser) : IConsentService
{
    public async Task<TermsInfo?> GetCurrentTermsAsync(Guid clinicId, CancellationToken ct = default)
    {
        // Leitura pública, antes do login: sem clínica no contexto, o filtro global esconderia tudo.
        // A clínica é filtrada aqui de forma explícita e só os termos (conteúdo público) são lidos.
        var now = DateTime.UtcNow;
        var terms = await db.TermsVersions.IgnoreQueryFilters()
            .Where(t => t.ClinicId == clinicId && t.EffectiveFrom <= now)
            .OrderByDescending(t => t.EffectiveFrom)
            .FirstOrDefaultAsync(ct);
        return terms is null ? null : Map(terms);
    }

    public async Task<ConsentStatusInfo> GetStatusAsync(Guid userId, CancellationToken ct = default)
    {
        var rows = await UserConsents(userId).ToListAsync(ct);
        var current = await CurrentAsync(ct);
        var last = rows.FirstOrDefault();

        var status = last is null ? ConsentStatus.Pending
            : last.RevokedAt is not null ? ConsentStatus.Revoked
            : current is not null && last.Version != current.Version ? ConsentStatus.Outdated
            : ConsentStatus.Active;

        return new ConsentStatusInfo(
            status,
            last?.Version,
            last?.GrantedAt,
            last?.RevokedAt,
            current is null ? null : Map(current),
            rows.Select(r => new ConsentHistoryItem(r.Version, r.GrantedAt, r.RevokedAt)).ToList());
    }

    public async Task<bool> HasActiveConsentAsync(Guid userId, CancellationToken ct = default) =>
        (await GetStatusAsync(userId, ct)).Status == ConsentStatus.Active;

    public async Task<AcceptResult> AcceptAsync(Guid userId, string version, CancellationToken ct = default)
    {
        var current = await CurrentAsync(ct);
        if (current is null)
        {
            return AcceptResult.NoTerms;
        }

        if (!string.Equals(current.Version, version?.Trim(), StringComparison.Ordinal))
        {
            return AcceptResult.VersionMismatch;
        }

        var last = await UserConsents(userId).FirstOrDefaultAsync(ct);
        if (last is { RevokedAt: null } && last.Version == current.Version)
        {
            return AcceptResult.AlreadyActive;
        }

        var consent = new Consent
        {
            UserId = userId,
            Type = ConsentTypes.Terms,
            Version = current.Version,
            GrantedAt = DateTime.UtcNow,
            IpAddress = currentUser.IpAddress
        };
        db.Consents.Add(consent);
        audit.Record(AuditActions.ConsentAccepted, nameof(Consent), consent.Id, "v" + current.Version, userId);
        await db.SaveChangesAsync(ct);
        return AcceptResult.Accepted;
    }

    public async Task<RevokeResult> RevokeAsync(Guid userId, CancellationToken ct = default)
    {
        var last = await UserConsents(userId).FirstOrDefaultAsync(ct);
        if (last is null || last.RevokedAt is not null)
        {
            return RevokeResult.NothingToRevoke;
        }

        last.RevokedAt = DateTime.UtcNow;
        last.RevokedIpAddress = currentUser.IpAddress;
        audit.Record(AuditActions.ConsentRevoked, nameof(Consent), last.Id, "v" + last.Version, userId);
        await db.SaveChangesAsync(ct);
        return RevokeResult.Revoked;
    }

    public async Task<IReadOnlyList<TermsInfo>> ListTermsAsync(CancellationToken ct = default)
    {
        var all = await db.TermsVersions.OrderByDescending(t => t.EffectiveFrom).ToListAsync(ct);
        return all.Select(Map).ToList();
    }

    public async Task<PublishResult> PublishTermsAsync(string version, string content, IReadOnlyList<string> changes, Guid publishedBy, CancellationToken ct = default)
    {
        version = version.Trim();
        if (await db.TermsVersions.AnyAsync(t => t.Version == version, ct))
        {
            return PublishResult.VersionExists;
        }

        var now = DateTime.UtcNow;
        var terms = new TermsVersion
        {
            Version = version,
            Content = content,
            ChangesSummary = changes.Count == 0 ? null : string.Join('\n', changes.Select(c => c.Trim())),
            EffectiveFrom = now,
            PublishedAt = now,
            PublishedByUserId = publishedBy
        };
        db.TermsVersions.Add(terms);
        audit.Record(AuditActions.TermsPublished, nameof(TermsVersion), terms.Id, "v" + version, publishedBy);
        await db.SaveChangesAsync(ct);
        return PublishResult.Published;
    }

    private IQueryable<Consent> UserConsents(Guid userId) =>
        db.Consents
            .Where(c => c.UserId == userId && c.Type == ConsentTypes.Terms)
            .OrderByDescending(c => c.GrantedAt);

    private Task<TermsVersion?> CurrentAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        return db.TermsVersions
            .Where(t => t.EffectiveFrom <= now)
            .OrderByDescending(t => t.EffectiveFrom)
            .FirstOrDefaultAsync(ct);
    }

    private static TermsInfo Map(TermsVersion t) => new(
        t.Id,
        t.Version,
        t.Content,
        string.IsNullOrEmpty(t.ChangesSummary) ? [] : t.ChangesSummary.Split('\n'),
        t.EffectiveFrom,
        t.PublishedAt);
}
