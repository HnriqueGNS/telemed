using telemed.Domain.Common;

namespace telemed.Domain.Entities;

/// <summary>
/// Cobrança de uma consulta (spec pagamentos). Nasce no agendamento quando o médico tem valor para o tipo da
/// consulta; uma por consulta. Valores em centavos de real.
/// </summary>
public class Payment : ITenantEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ClinicId { get; set; }
    public Guid AppointmentId { get; set; }
    public Guid PatientId { get; set; }

    /// <summary>Valor a cobrar, já com o desconto.</summary>
    public int AmountCents { get; set; }

    /// <summary>Valor do médico no agendamento.</summary>
    public int OriginalAmountCents { get; set; }

    public string Status { get; set; } = PaymentStatuses.Pending;

    /// <summary>Como foi pago: online ou uma das formas do balcão. Nulo enquanto não foi pago.</summary>
    public string? Method { get; set; }

    /// <summary>Gateway do pagamento online ("mercadopago" ou "dev").</summary>
    public string? Provider { get; set; }

    /// <summary>Id do pagamento no gateway, para conferir avisos e pedir o estorno.</summary>
    public string? ProviderPaymentId { get; set; }

    /// <summary>Motivo do desconto ou da isenção (criptografado).</summary>
    public string? AdjustmentReason { get; set; }

    /// <summary>Última falha do estorno online; limpa quando o estorno dá certo.</summary>
    public DateTime? RefundFailedAt { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? PaidAt { get; set; }
    public DateTime? RefundedAt { get; set; }
}

public static class PaymentStatuses
{
    public const string Pending = "pending";
    public const string Paid = "paid";
    public const string Waived = "waived";
    public const string Cancelled = "cancelled";
    public const string RefundPending = "refund_pending";
    public const string Refunded = "refunded";
}

public static class PaymentMethods
{
    public const string Online = "online";
    public const string Cash = "cash";
    public const string Card = "card";
    public const string Pix = "pix";
    public const string Other = "other";

    /// <summary>Formas que a equipe registra no balcão.</summary>
    public static readonly string[] Manual = [Cash, Card, Pix, Other];
}
