using telemed.Domain.Entities;

namespace telemed.Application.Payments;

/// <summary>Cobranças das consultas da clínica do contexto atual (spec pagamentos).</summary>
public interface IPaymentService
{
    /// <summary>No agendamento: cria a cobrança no contexto, sem gravar, se o médico tem valor para o tipo.</summary>
    Payment? AddForNewAppointment(Appointment appointment, Doctor doctor);

    /// <summary>Depois de gravado o cancelamento: a pagar vira cancelada; paga vira a devolver e o estorno online é pedido.</summary>
    Task OnAppointmentCancelledAsync(Guid appointmentId, CancellationToken ct = default);

    /// <summary>Se a sala da teleconsulta deve ficar fechada por falta de pagamento.</summary>
    Task<bool> BlocksTeleconsultAsync(Guid appointmentId, CancellationToken ct = default);

    // ----- Equipe -----

    /// <param name="onlyDoctorUserId">Médico: só as consultas dele, e sem o motivo dos ajustes.</param>
    Task<PaymentInfo?> GetForAppointmentAsync(Guid appointmentId, Guid? onlyDoctorUserId, CancellationToken ct = default);

    Task<PaymentResult> RegisterManualAsync(Guid paymentId, string method, CancellationToken ct = default);
    Task<PaymentResult> DiscountAsync(Guid paymentId, int amountCents, string reason, CancellationToken ct = default);
    Task<PaymentResult> WaiveAsync(Guid paymentId, string reason, CancellationToken ct = default);

    /// <summary>A devolver: registra a devolução no balcão ou tenta o estorno online de novo.</summary>
    Task<PaymentResult> RefundAsync(Guid paymentId, CancellationToken ct = default);

    // ----- Paciente -----

    /// <summary>Cobrança da própria consulta; se estiver a pagar, consulta o gateway antes.</summary>
    Task<PaymentInfo?> GetMineAsync(Guid appointmentId, CancellationToken ct = default);

    Task<CheckoutResult> CheckoutAsync(Guid appointmentId, CancellationToken ct = default);

    // ----- Gateway -----

    /// <summary>Aviso do gateway para a clínica. Falso só quando a assinatura não confere.</summary>
    Task<bool> HandleNotificationAsync(Guid clinicId, GatewayNotification notification, CancellationToken ct = default);

    /// <summary>Atualiza a cobrança pela situação lida no gateway (checkout de teste e volta do checkout).</summary>
    Task SyncAsync(Guid paymentId, CancellationToken ct = default);
}

public enum PaymentError { None, NotFound, Invalid, NotAllowed, Unavailable, GatewayFailed, Conflict }

public sealed record PaymentResult(PaymentError Error, PaymentInfo? Payment = null);

public sealed record CheckoutResult(PaymentError Error, string? CheckoutUrl = null);

/// <param name="Reason">Motivo do desconto ou da isenção; nulo para o médico.</param>
/// <param name="CanPayOnline">A clínica recebe online e a cobrança pode ser paga agora.</param>
/// <param name="RefundFailed">O último estorno online falhou: a equipe pode tentar de novo.</param>
public sealed record PaymentInfo(
    Guid Id,
    Guid AppointmentId,
    int AmountCents,
    int OriginalAmountCents,
    string Status,
    string? Method,
    string? Reason,
    bool CanPayOnline,
    bool RefundFailed,
    bool TestGateway,
    DateTime CreatedAt,
    DateTime? PaidAt,
    DateTime? RefundedAt);
