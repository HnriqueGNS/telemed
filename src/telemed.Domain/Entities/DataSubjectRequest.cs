using telemed.Domain.Common;

namespace telemed.Domain.Entities;

/// <summary>
/// Pedido do titular (LGPD, art. 18) feito pelo paciente: cópia ou exclusão dos dados.
/// Vira pendência para o admin da clínica, com prazo de 15 dias (spec telas-do-paciente, decisão 7).
/// </summary>
public class DataSubjectRequest : ITenantEntity
{
    public const int DeadlineDays = 15;

    /// <summary>Dias em que a cópia fica disponível para download depois de liberada.</summary>
    public const int ExportAvailableDays = 7;

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ClinicId { get; set; }

    /// <summary>Conta do paciente que fez o pedido.</summary>
    public Guid UserId { get; set; }

    /// <summary>Um valor de DataSubjectRequestTypes.</summary>
    public string Type { get; set; } = default!;

    /// <summary>Um valor de DataSubjectRequestStatuses.</summary>
    public string Status { get; set; } = DataSubjectRequestStatuses.Open;

    public DateTime RequestedAt { get; set; } = DateTime.UtcNow;
    public DateTime DueAt { get; set; }
    public DateTime? ResolvedAt { get; set; }
    public Guid? ResolvedByUserId { get; set; }

    /// <summary>Motivo da recusa escrito pelo admin, mostrado ao paciente. Gravado cifrado; nunca vai para a auditoria.</summary>
    public string? RefusalReason { get; set; }

    /// <summary>Até quando o paciente pode baixar a cópia (pedidos de cópia atendidos).</summary>
    public DateTime? ExportAvailableUntil { get; set; }
}

/// <summary>Os valores são gravados no banco: não renomeie.</summary>
public static class DataSubjectRequestTypes
{
    public const string Copy = "copy";
    public const string Deletion = "deletion";

    public static bool IsValid(string? type) => type is Copy or Deletion;
}

/// <summary>Os valores são gravados no banco: não renomeie.</summary>
public static class DataSubjectRequestStatuses
{
    public const string Open = "open";
    public const string Completed = "completed";
    public const string Refused = "refused";
}
