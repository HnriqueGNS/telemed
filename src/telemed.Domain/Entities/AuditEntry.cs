using telemed.Domain.Common;

namespace telemed.Domain.Entities;

/// <summary>
/// Registro da trilha de auditoria. Só pode ser incluído: o AppDbContext recusa alterar ou apagar.
/// Nunca guarde dado de saúde, CPF ou texto livre do usuário em Data.
/// </summary>
public class AuditEntry : ITenantEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ClinicId { get; set; }

    /// <summary>Quem fez a ação (usuário logado ou recém-cadastrado). Nulo para ações do sistema.</summary>
    public Guid? ActorUserId { get; set; }

    /// <summary>Identificador estável da ação, por exemplo "consent.accepted".</summary>
    public string Action { get; set; } = default!;

    public string? TargetType { get; set; }
    public Guid? TargetId { get; set; }

    /// <summary>Complemento curto e não sensível, por exemplo a versão dos termos.</summary>
    public string? Data { get; set; }

    public string? IpAddress { get; set; }
    public DateTime OccurredAt { get; set; } = DateTime.UtcNow;
}
