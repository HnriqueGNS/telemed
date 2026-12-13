using Microsoft.EntityFrameworkCore;
using telemed.Application.Abstractions;
using telemed.Application.Auditing;
using telemed.Domain.Entities;
using telemed.Infrastructure.Persistence;

namespace telemed.Infrastructure.Auditing;

public sealed class AuditLog(AppDbContext db, ICurrentUser currentUser) : IAuditLog
{
    public void Record(string action, string? targetType = null, Guid? targetId = null, string? data = null, Guid? actorUserId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        if (data is { Length: > 200 })
        {
            throw new ArgumentException("O complemento da auditoria deve ser curto (até 200 caracteres).", nameof(data));
        }

        // ClinicId é preenchido no SaveChanges com a clínica do contexto (falha fechada se não houver).
        db.AuditEntries.Add(new AuditEntry
        {
            Action = action,
            TargetType = targetType,
            TargetId = targetId,
            Data = data,
            ActorUserId = actorUserId ?? currentUser.UserId,
            IpAddress = currentUser.IpAddress,
            OccurredAt = DateTime.UtcNow
        });
    }

    public async Task<IReadOnlyList<AuditEntryInfo>> ListAsync(int limit, CancellationToken ct = default) =>
        await db.AuditEntries
            .OrderByDescending(a => a.OccurredAt)
            .Take(Math.Clamp(limit, 1, 200))
            .Select(a => new AuditEntryInfo(a.Id, a.OccurredAt, a.Action, a.ActorUserId, a.TargetType, a.TargetId, a.Data, a.IpAddress))
            .ToListAsync(ct);
}
