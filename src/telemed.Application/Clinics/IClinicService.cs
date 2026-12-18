namespace telemed.Application.Clinics;

/// <summary>Dados cadastrais da clínica do contexto atual (Etapa 3, spec medicos-e-clinica).</summary>
public interface IClinicService
{
    Task<ClinicDetail?> GetAsync(CancellationToken ct = default);

    /// <summary>Só o admin. Grava na auditoria os campos alterados, sem os valores.</summary>
    Task<UpdateClinicResult> UpdateAsync(ClinicData data, CancellationToken ct = default);

    /// <summary>Só o admin (spec pagamentos). As credenciais nunca voltam: só se estão configuradas.</summary>
    Task<PaymentSettings?> GetPaymentSettingsAsync(CancellationToken ct = default);

    /// <summary>Credenciais novas são testadas no gateway antes de gravar; gravadas criptografadas.</summary>
    Task<UpdatePaymentSettingsResult> UpdatePaymentSettingsAsync(PaymentSettingsData data, CancellationToken ct = default);
}

/// <param name="AccessToken">Com WebhookSecret, troca as credenciais. Os dois vazios mantêm as atuais.</param>
/// <param name="RemoveCredentials">Apaga as credenciais: a clínica passa a receber só no balcão.</param>
public sealed record PaymentSettingsData(bool RequireTelehealthPrepayment, string? AccessToken, string? WebhookSecret, bool RemoveCredentials);

/// <param name="OnlineAvailable">O servidor tem gateway configurado.</param>
/// <param name="WebhookUrl">Para o admin cadastrar no Mercado Pago.</param>
public sealed record PaymentSettings(bool RequireTelehealthPrepayment, bool HasCredentials, bool OnlineAvailable, bool TestGateway, string WebhookUrl);

public enum UpdatePaymentSettingsResult { Updated, NotFound, Invalid, InvalidToken, GatewayUnavailable, GatewayFailed }

/// <summary>Cnpj e Address opcionais; Cnpj pode vir formatado.</summary>
public sealed record ClinicData(string Name, string? Cnpj, string? Address);

public enum UpdateClinicResult { Updated, NotFound, InvalidName, InvalidCnpj, InvalidAddress }

/// <summary>Cnpj formatado (00.000.000/0000-00). Contagens para o cartão "Equipe e acesso".</summary>
public sealed record ClinicDetail(Guid Id, string Name, string? Cnpj, string? Address, int ActiveDoctors, int Patients);
