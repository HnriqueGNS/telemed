using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using telemed.Application.Abstractions;
using telemed.Application.Auditing;
using telemed.Application.Clinics;
using telemed.Application.Payments;
using telemed.Domain.Common;
using telemed.Domain.Entities;
using telemed.Infrastructure.Email;
using telemed.Infrastructure.Persistence;

namespace telemed.Infrastructure.Clinics;

public sealed class ClinicService(
    AppDbContext db,
    IAuditLog audit,
    ICurrentUser currentUser,
    IPaymentGateway gateway,
    IOptions<EmailOptions> emailOptions) : IClinicService
{
    public async Task<ClinicDetail?> GetAsync(CancellationToken ct = default)
    {
        var clinic = await CurrentAsync(ct);
        if (clinic is null)
        {
            return null;
        }

        // Doctors e Patients já vêm filtrados pela clínica do contexto; as contas, não.
        var activeDoctors = await db.Doctors
            .Join(db.Users.Where(u => u.ClinicId == clinic.Id && u.IsActive), d => d.UserId, u => u.Id, (d, _) => d.Id)
            .CountAsync(ct);
        var patients = await db.Patients.CountAsync(ct);

        return new ClinicDetail(
            clinic.Id,
            clinic.Name,
            clinic.Cnpj is null ? null : Cnpj.Format(clinic.Cnpj),
            clinic.Address,
            activeDoctors,
            patients);
    }

    public async Task<UpdateClinicResult> UpdateAsync(ClinicData data, CancellationToken ct = default)
    {
        var clinic = await CurrentAsync(ct);
        if (clinic is null)
        {
            return UpdateClinicResult.NotFound;
        }

        var name = string.Join(' ', (data.Name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (name.Length is < 3 or > 120)
        {
            return UpdateClinicResult.InvalidName;
        }

        var cnpj = string.IsNullOrWhiteSpace(data.Cnpj) ? null : Cnpj.Normalize(data.Cnpj);
        if (cnpj is not null && !Cnpj.IsValid(cnpj))
        {
            return UpdateClinicResult.InvalidCnpj;
        }

        var address = string.IsNullOrWhiteSpace(data.Address)
            ? null
            : string.Join(' ', data.Address.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (address is { Length: < 5 or > 200 })
        {
            return UpdateClinicResult.InvalidAddress;
        }

        var fields = new List<string>();
        if (clinic.Name != name)
        {
            clinic.Name = name;
            fields.Add("nome");
        }

        if (clinic.Cnpj != cnpj)
        {
            clinic.Cnpj = cnpj;
            fields.Add("cnpj");
        }

        if (clinic.Address != address)
        {
            clinic.Address = address;
            fields.Add("endereco");
        }

        if (fields.Count > 0)
        {
            audit.Record(AuditActions.ClinicUpdated, nameof(Clinic), clinic.Id, string.Join(",", fields));
            await db.SaveChangesAsync(ct);
        }

        return UpdateClinicResult.Updated;
    }

    public async Task<PaymentSettings?> GetPaymentSettingsAsync(CancellationToken ct = default)
    {
        var clinic = await CurrentAsync(ct);
        return clinic is null ? null : Settings(clinic);
    }

    public async Task<UpdatePaymentSettingsResult> UpdatePaymentSettingsAsync(PaymentSettingsData data, CancellationToken ct = default)
    {
        var clinic = await CurrentAsync(ct);
        if (clinic is null) return UpdatePaymentSettingsResult.NotFound;

        var token = data.AccessToken?.Trim();
        var secret = data.WebhookSecret?.Trim();
        var replacing = !string.IsNullOrEmpty(token) || !string.IsNullOrEmpty(secret);
        if (replacing && (data.RemoveCredentials || !Credential(token) || !Credential(secret))) return UpdatePaymentSettingsResult.Invalid;

        if (replacing)
        {
            if (!gateway.IsAvailable) return UpdatePaymentSettingsResult.GatewayUnavailable;
            try
            {
                if (!await gateway.ValidateAccessTokenAsync(token!, ct)) return UpdatePaymentSettingsResult.InvalidToken;
            }
            catch (PaymentGatewayException)
            {
                return UpdatePaymentSettingsResult.GatewayFailed;
            }
        }

        var fields = new List<string>();
        if (clinic.RequireTelehealthPrepayment != data.RequireTelehealthPrepayment)
        {
            clinic.RequireTelehealthPrepayment = data.RequireTelehealthPrepayment;
            fields.Add("regra");
        }

        if (replacing)
        {
            clinic.MercadoPagoAccessToken = token;
            clinic.MercadoPagoWebhookSecret = secret;
            fields.Add("credenciais");
        }
        else if (data.RemoveCredentials && clinic.MercadoPagoAccessToken is not null)
        {
            clinic.MercadoPagoAccessToken = null;
            clinic.MercadoPagoWebhookSecret = null;
            fields.Add("credenciais_removidas");
        }

        if (fields.Count > 0)
        {
            audit.Record(AuditActions.ClinicPaymentSettings, nameof(Clinic), clinic.Id, string.Join(",", fields));
            await db.SaveChangesAsync(ct);
        }

        return UpdatePaymentSettingsResult.Updated;
    }

    private static bool Credential(string? value) =>
        value is { Length: >= 10 and <= 300 } && !value.Any(char.IsWhiteSpace);

    private PaymentSettings Settings(Clinic clinic) => new(
        clinic.RequireTelehealthPrepayment,
        clinic.MercadoPagoAccessToken is not null,
        gateway.IsAvailable,
        gateway.IsTest,
        $"{emailOptions.Value.LinkBaseUrl?.TrimEnd('/')}/api/payments/webhooks/mercadopago/{clinic.Id}");

    /// <summary>Clinic não é ITenantEntity (é o próprio tenant): o filtro pela clínica da sessão é explícito.</summary>
    private Task<Clinic?> CurrentAsync(CancellationToken ct)
    {
        var clinicId = currentUser.ClinicId;
        return clinicId is null ? Task.FromResult<Clinic?>(null) : db.Clinics.FirstOrDefaultAsync(c => c.Id == clinicId, ct);
    }
}
