namespace telemed.Application.Clinics;

/// <summary>Dados cadastrais da clínica do contexto atual (Etapa 3, spec medicos-e-clinica).</summary>
public interface IClinicService
{
    Task<ClinicDetail?> GetAsync(CancellationToken ct = default);

    /// <summary>Só o admin. Grava na auditoria os campos alterados, sem os valores.</summary>
    Task<UpdateClinicResult> UpdateAsync(ClinicData data, CancellationToken ct = default);
}

/// <summary>Cnpj e Address opcionais; Cnpj pode vir formatado.</summary>
public sealed record ClinicData(string Name, string? Cnpj, string? Address);

public enum UpdateClinicResult { Updated, NotFound, InvalidName, InvalidCnpj, InvalidAddress }

/// <summary>Cnpj formatado (00.000.000/0000-00). Contagens para o cartão "Equipe e acesso".</summary>
public sealed record ClinicDetail(Guid Id, string Name, string? Cnpj, string? Address, int ActiveDoctors, int Patients);
