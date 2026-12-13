using System.ComponentModel.DataAnnotations;
using telemed.Application.Auditing;
using telemed.Application.Consents;

namespace telemed.Api.Contracts;

public record AcceptConsentRequest(
    [Required, StringLength(20)] string Version);

public record PublishTermsRequest(
    [Required, RegularExpression(@"^\d{1,3}(\.\d{1,3}){0,2}$", ErrorMessage = "Use o formato 1.0 ou 1.0.1.")] string Version,
    [Required, StringLength(100_000, MinimumLength = 20)] string Content,
    [MaxLength(10)] string[]? Changes);

public record TermsResponse(string Version, string Content, IReadOnlyList<string> Changes, DateTime EffectiveFrom)
{
    public static TermsResponse From(TermsInfo t) => new(t.Version, t.Content, t.Changes, t.EffectiveFrom);
}

public record ConsentHistoryResponse(string Version, DateTime GrantedAt, DateTime? RevokedAt);

public record ConsentStatusResponse(
    string Status,
    string? AcceptedVersion,
    DateTime? AcceptedAt,
    DateTime? RevokedAt,
    TermsResponse? CurrentTerms,
    IReadOnlyList<ConsentHistoryResponse> History)
{
    public static ConsentStatusResponse From(ConsentStatusInfo s) => new(
        s.Status switch
        {
            ConsentStatus.Active => "active",
            ConsentStatus.Outdated => "outdated",
            ConsentStatus.Revoked => "revoked",
            _ => "pending"
        },
        s.AcceptedVersion,
        s.AcceptedAt,
        s.RevokedAt,
        s.CurrentTerms is null ? null : TermsResponse.From(s.CurrentTerms),
        s.History.Select(h => new ConsentHistoryResponse(h.Version, h.GrantedAt, h.RevokedAt)).ToList());
}

public record AuditEntryResponse(
    DateTime OccurredAt,
    string Action,
    Guid? ActorUserId,
    string? TargetType,
    Guid? TargetId,
    string? Data,
    string? IpAddress)
{
    public static AuditEntryResponse From(AuditEntryInfo a) =>
        new(a.OccurredAt, a.Action, a.ActorUserId, a.TargetType, a.TargetId, a.Data, a.IpAddress);
}
