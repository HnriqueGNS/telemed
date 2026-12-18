using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using telemed.Application.Abstractions;
using telemed.Application.Auditing;
using telemed.Application.Payments;
using telemed.Domain.Entities;
using telemed.Infrastructure.Email;
using telemed.Infrastructure.Persistence;

namespace telemed.Infrastructure.Payments;

public sealed class PaymentService(
    AppDbContext db,
    IPaymentGateway gateway,
    IAuditLog audit,
    ICurrentUser currentUser,
    TimeProvider clock,
    IOptions<EmailOptions> emailOptions,
    ILogger<PaymentService> logger) : IPaymentService
{
    public const int ReasonMaxLength = 300;

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    // ----- Agenda -----

    public Payment? AddForNewAppointment(Appointment appointment, Doctor doctor)
    {
        if (doctor.PriceFor(appointment.Type) is not { } price) return null;

        var payment = new Payment
        {
            AppointmentId = appointment.Id,
            PatientId = appointment.PatientId,
            AmountCents = price,
            OriginalAmountCents = price,
            CreatedAt = Now,
            UpdatedAt = Now
        };
        db.Payments.Add(payment);
        return payment;
    }

    public async Task OnAppointmentCancelledAsync(Guid appointmentId, CancellationToken ct = default)
    {
        var payment = await db.Payments.FirstOrDefaultAsync(p => p.AppointmentId == appointmentId, ct);
        if (payment is null) return;

        if (payment.Status == PaymentStatuses.Pending) payment.Status = PaymentStatuses.Cancelled;
        else if (payment.Status == PaymentStatuses.Paid) payment.Status = PaymentStatuses.RefundPending;
        else return;

        payment.UpdatedAt = Now;
        if (!await SaveAsync(ct)) return;

        if (payment.Status == PaymentStatuses.RefundPending && payment.Method == PaymentMethods.Online)
        {
            await RefundOnlineAsync(payment, ct);
        }
    }

    public async Task<bool> BlocksTeleconsultAsync(Guid appointmentId, CancellationToken ct = default) =>
        await (from p in db.Payments
               join c in db.Clinics on p.ClinicId equals c.Id
               where p.AppointmentId == appointmentId && p.Status == PaymentStatuses.Pending && c.RequireTelehealthPrepayment
               select p.Id).AnyAsync(ct);

    // ----- Equipe -----

    public async Task<PaymentInfo?> GetForAppointmentAsync(Guid appointmentId, Guid? onlyDoctorUserId, CancellationToken ct = default)
    {
        var query = db.Payments.AsNoTracking().Where(p => p.AppointmentId == appointmentId);
        if (onlyDoctorUserId is { } uid)
        {
            query = query.Where(p => db.Appointments.Any(a => a.Id == p.AppointmentId && db.Doctors.Any(d => d.Id == a.DoctorId && d.UserId == uid)));
        }

        var payment = await query.FirstOrDefaultAsync(ct);
        return payment is null ? null : Info(payment, await CanChargeAsync(payment.ClinicId, ct), withReason: onlyDoctorUserId is null);
    }

    public async Task<PaymentResult> RegisterManualAsync(Guid paymentId, string method, CancellationToken ct = default)
    {
        if (!PaymentMethods.Manual.Contains(method)) return new(PaymentError.Invalid);
        var payment = await db.Payments.FirstOrDefaultAsync(p => p.Id == paymentId, ct);
        if (payment is null) return new(PaymentError.NotFound);
        if (payment.Status != PaymentStatuses.Pending) return new(PaymentError.NotAllowed);

        payment.Status = PaymentStatuses.Paid;
        payment.Method = method;
        payment.PaidAt = Now;
        payment.UpdatedAt = Now;
        audit.Record(AuditActions.PaymentPaid, nameof(Payment), payment.Id, method);
        return await ResultAsync(payment, ct);
    }

    public async Task<PaymentResult> DiscountAsync(Guid paymentId, int amountCents, string reason, CancellationToken ct = default)
    {
        var clean = CleanReason(reason);
        if (clean is null) return new(PaymentError.Invalid);
        var payment = await db.Payments.FirstOrDefaultAsync(p => p.Id == paymentId, ct);
        if (payment is null) return new(PaymentError.NotFound);
        if (payment.Status != PaymentStatuses.Pending) return new(PaymentError.NotAllowed);
        if (amountCents < Doctor.MinPriceCents || amountCents >= payment.AmountCents) return new(PaymentError.Invalid);

        payment.AmountCents = amountCents;
        payment.AdjustmentReason = clean;
        payment.UpdatedAt = Now;
        audit.Record(AuditActions.PaymentDiscounted, nameof(Payment), payment.Id);
        return await ResultAsync(payment, ct);
    }

    public async Task<PaymentResult> WaiveAsync(Guid paymentId, string reason, CancellationToken ct = default)
    {
        var clean = CleanReason(reason);
        if (clean is null) return new(PaymentError.Invalid);
        var payment = await db.Payments.FirstOrDefaultAsync(p => p.Id == paymentId, ct);
        if (payment is null) return new(PaymentError.NotFound);
        if (payment.Status != PaymentStatuses.Pending) return new(PaymentError.NotAllowed);

        payment.Status = PaymentStatuses.Waived;
        payment.AdjustmentReason = clean;
        payment.UpdatedAt = Now;
        audit.Record(AuditActions.PaymentWaived, nameof(Payment), payment.Id);
        return await ResultAsync(payment, ct);
    }

    public async Task<PaymentResult> RefundAsync(Guid paymentId, CancellationToken ct = default)
    {
        var payment = await db.Payments.FirstOrDefaultAsync(p => p.Id == paymentId, ct);
        if (payment is null) return new(PaymentError.NotFound);
        if (payment.Status != PaymentStatuses.RefundPending) return new(PaymentError.NotAllowed);

        if (payment.Method == PaymentMethods.Online)
        {
            if (!await RefundOnlineAsync(payment, ct)) return new(PaymentError.GatewayFailed);
            return new(PaymentError.None, Info(payment, await CanChargeAsync(payment.ClinicId, ct), withReason: true));
        }

        payment.Status = PaymentStatuses.Refunded;
        payment.RefundedAt = Now;
        payment.UpdatedAt = Now;
        audit.Record(AuditActions.PaymentRefunded, nameof(Payment), payment.Id, "manual");
        return await ResultAsync(payment, ct);
    }

    // ----- Paciente -----

    public async Task<PaymentInfo?> GetMineAsync(Guid appointmentId, CancellationToken ct = default)
    {
        var payment = await MineAsync(appointmentId, ct);
        if (payment is null) return null;

        if (payment.Status == PaymentStatuses.Pending && await CanChargeAsync(payment.ClinicId, ct))
        {
            // Volta do checkout: confere no gateway, sem esperar o aviso.
            try
            {
                await SyncAsync(payment.Id, ct);
            }
            catch (PaymentGatewayException e)
            {
                logger.LogWarning("Consulta ao gateway da cobrança {PaymentId} falhou: {Reason}", payment.Id, e.Message);
            }

            payment = await db.Payments.AsNoTracking().FirstAsync(p => p.Id == payment.Id, ct);
        }

        return Info(payment, await CanChargeAsync(payment.ClinicId, ct), withReason: false);
    }

    public async Task<CheckoutResult> CheckoutAsync(Guid appointmentId, CancellationToken ct = default)
    {
        var payment = await MineAsync(appointmentId, ct);
        if (payment is null) return new(PaymentError.NotFound);
        if (payment.Status != PaymentStatuses.Pending) return new(PaymentError.NotAllowed);

        var clinic = await db.Clinics.AsNoTracking().FirstAsync(c => c.Id == payment.ClinicId, ct);
        var account = Account(clinic);
        if (!gateway.IsAvailable || !gateway.CanCharge(account)) return new(PaymentError.Unavailable);

        var baseUrl = emailOptions.Value.LinkBaseUrl?.TrimEnd('/') ?? "";
        var back = $"{baseUrl}/consultas?consulta={appointmentId}&pagamento=";
        var request = new CheckoutRequest(
            payment.Id.ToString(),
            $"Consulta - {clinic.Name}",
            payment.AmountCents,
            back + "ok",
            back + "pendente",
            back + "falhou",
            $"{baseUrl}/api/payments/webhooks/mercadopago/{clinic.Id}");
        try
        {
            return new(PaymentError.None, await gateway.CreateCheckoutAsync(account, request, ct));
        }
        catch (PaymentGatewayException e)
        {
            logger.LogWarning("Checkout da cobrança {PaymentId} falhou: {Reason}", payment.Id, e.Message);
            return new(PaymentError.GatewayFailed);
        }
    }

    // ----- Gateway -----

    public async Task<bool> HandleNotificationAsync(Guid clinicId, GatewayNotification notification, CancellationToken ct = default)
    {
        var clinic = await db.Clinics.AsNoTracking().FirstOrDefaultAsync(c => c.Id == clinicId, ct);
        if (clinic is null || !gateway.IsAvailable) return true;

        var account = Account(clinic);
        if (!gateway.VerifyNotification(account, notification)) return false;
        if (notification.Type != "payment" || string.IsNullOrEmpty(notification.DataId)) return true;

        var found = await gateway.GetPaymentAsync(account, notification.DataId, ct);
        if (found is null) return true;

        using (db.UseClinicScope(clinicId))
        {
            await ApplyAsync(found, account, ct);
        }

        return true;
    }

    public async Task SyncAsync(Guid paymentId, CancellationToken ct = default)
    {
        var payment = await db.Payments.AsNoTracking().FirstOrDefaultAsync(p => p.Id == paymentId, ct);
        if (payment is null || !gateway.IsAvailable) return;

        var clinic = await db.Clinics.AsNoTracking().FirstAsync(c => c.Id == payment.ClinicId, ct);
        var account = Account(clinic);
        if (!gateway.CanCharge(account)) return;

        var found = await gateway.FindByReferenceAsync(account, payment.Id.ToString(), ct);
        foreach (var item in found.OrderBy(p => p.Status == GatewayStatuses.Approved ? 0 : 1))
        {
            await ApplyAsync(item, account, ct);
        }
    }

    /// <summary>
    /// Leva para a cobrança a situação lida no gateway. Só aprovado com a referência, o valor e a moeda certos marca
    /// como paga. Pagamento que chega para uma cobrança cancelada, isenta ou já paga por outro pagamento é devolvido.
    /// </summary>
    private async Task ApplyAsync(GatewayPayment found, GatewayAccount account, CancellationToken ct)
    {
        if (!Guid.TryParse(found.ExternalReference, out var paymentId)) return;
        var payment = await db.Payments.FirstOrDefaultAsync(p => p.Id == paymentId, ct);
        if (payment is null) return;

        if (found.Status == GatewayStatuses.Approved)
        {
            if (payment.ProviderPaymentId == found.Id) return;

            if (found.AmountCents != payment.AmountCents || found.Currency != "BRL")
            {
                // Ex.: desconto dado depois de o paciente abrir o checkout. O dinheiro não fica sem registro: volta ao paciente.
                logger.LogWarning("Pagamento {ProviderPaymentId} não confere com a cobrança {PaymentId}: estornando", found.Id, payment.Id);
                await RefundStrayAsync(account, found.Id, ct);
                return;
            }

            if (payment.Status is PaymentStatuses.Pending or PaymentStatuses.Cancelled or PaymentStatuses.Waived)
            {
                var late = payment.Status != PaymentStatuses.Pending;
                payment.Status = late ? PaymentStatuses.RefundPending : PaymentStatuses.Paid;
                payment.Method = PaymentMethods.Online;
                payment.Provider = gateway.Name;
                payment.ProviderPaymentId = found.Id;
                payment.PaidAt = Now;
                payment.UpdatedAt = Now;
                audit.Record(AuditActions.PaymentPaid, nameof(Payment), payment.Id, PaymentMethods.Online);
                if (!await SaveAsync(ct)) return;
                if (late) await RefundOnlineAsync(payment, ct);
                return;
            }

            // Já paga por outro pagamento (dois checkouts): devolve o que sobrou.
            logger.LogWarning("Pagamento {ProviderPaymentId} em dobro para a cobrança {PaymentId}: estornando", found.Id, payment.Id);
            await RefundStrayAsync(account, found.Id, ct);
            return;
        }

        if (found.Status is GatewayStatuses.Refunded or GatewayStatuses.ChargedBack
            && payment.ProviderPaymentId == found.Id
            && payment.Status is PaymentStatuses.Paid or PaymentStatuses.RefundPending)
        {
            payment.Status = PaymentStatuses.Refunded;
            payment.RefundedAt = Now;
            payment.RefundFailedAt = null;
            payment.UpdatedAt = Now;
            audit.Record(AuditActions.PaymentRefunded, nameof(Payment), payment.Id, PaymentMethods.Online);
            await SaveAsync(ct);
        }
    }

    /// <summary>
    /// Estorna um pagamento do gateway que não virou a cobrança (em dobro ou com valor diferente). A chave de idempotência
    /// evita estorno repetido quando o aviso chega de novo; se falhar, o próximo aviso ou a volta do checkout tenta outra vez.
    /// </summary>
    private async Task RefundStrayAsync(GatewayAccount account, string providerPaymentId, CancellationToken ct)
    {
        try
        {
            await gateway.RefundAsync(account, providerPaymentId, $"refund-{providerPaymentId}", ct);
        }
        catch (PaymentGatewayException e)
        {
            logger.LogWarning("Estorno do pagamento {ProviderPaymentId} falhou: {Reason}", providerPaymentId, e.Message);
        }
    }

    /// <summary>Estorno total no gateway. Falha fica registrada para a equipe tentar de novo.</summary>
    private async Task<bool> RefundOnlineAsync(Payment payment, CancellationToken ct)
    {
        var clinic = await db.Clinics.AsNoTracking().FirstAsync(c => c.Id == payment.ClinicId, ct);
        audit.Record(AuditActions.PaymentRefundRequested, nameof(Payment), payment.Id);
        try
        {
            if (!gateway.IsAvailable || payment.Provider != gateway.Name || payment.ProviderPaymentId is null)
            {
                throw new PaymentGatewayException("O gateway do pagamento não está disponível.");
            }

            await gateway.RefundAsync(Account(clinic), payment.ProviderPaymentId, $"refund-{payment.Id}", ct);
            payment.Status = PaymentStatuses.Refunded;
            payment.RefundedAt = Now;
            payment.RefundFailedAt = null;
            audit.Record(AuditActions.PaymentRefunded, nameof(Payment), payment.Id, PaymentMethods.Online);
        }
        catch (PaymentGatewayException e)
        {
            logger.LogWarning("Estorno da cobrança {PaymentId} falhou: {Reason}", payment.Id, e.Message);
            payment.RefundFailedAt = Now;
            audit.Record(AuditActions.PaymentRefundFailed, nameof(Payment), payment.Id);
        }

        payment.UpdatedAt = Now;
        await SaveAsync(ct);
        return payment.Status == PaymentStatuses.Refunded;
    }

    // ----- Apoio -----

    private async Task<Payment?> MineAsync(Guid appointmentId, CancellationToken ct)
    {
        if (currentUser.UserId is not { } uid) return null;
        return await db.Payments.AsNoTracking()
            .Where(p => p.AppointmentId == appointmentId && db.Patients.Any(x => x.Id == p.PatientId && x.UserId == uid))
            .FirstOrDefaultAsync(ct);
    }

    private async Task<bool> CanChargeAsync(Guid clinicId, CancellationToken ct)
    {
        if (!gateway.IsAvailable) return false;
        var clinic = await db.Clinics.AsNoTracking().FirstAsync(c => c.Id == clinicId, ct);
        return gateway.CanCharge(Account(clinic));
    }

    private static GatewayAccount Account(Clinic clinic) =>
        new(clinic.Id, clinic.MercadoPagoAccessToken, clinic.MercadoPagoWebhookSecret);

    private static string? CleanReason(string? reason)
    {
        var clean = string.Join(' ', (reason ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return clean.Length is >= 1 and <= ReasonMaxLength ? clean : null;
    }

    private PaymentInfo Info(Payment p, bool canCharge, bool withReason) => new(
        p.Id,
        p.AppointmentId,
        p.AmountCents,
        p.OriginalAmountCents,
        p.Status,
        p.Method,
        withReason ? p.AdjustmentReason : null,
        canCharge && p.Status == PaymentStatuses.Pending,
        p.Status == PaymentStatuses.RefundPending && p.RefundFailedAt is not null,
        gateway.IsTest,
        p.CreatedAt,
        p.PaidAt,
        p.RefundedAt);

    private async Task<PaymentResult> ResultAsync(Payment payment, CancellationToken ct) =>
        await SaveAsync(ct)
            ? new(PaymentError.None, Info(payment, await CanChargeAsync(payment.ClinicId, ct), withReason: true))
            : new(PaymentError.Conflict);

    private async Task<bool> SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            // Outro pedido (o aviso do gateway e a volta do checkout, por exemplo) mudou a cobrança antes.
            foreach (var entry in db.ChangeTracker.Entries().ToList()) entry.State = EntityState.Detached;
            return false;
        }
    }
}
