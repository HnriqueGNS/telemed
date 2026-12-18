namespace telemed.Application.Doctors;

/// <summary>
/// Médicos da clínica do contexto atual (Etapa 3, spec medicos-e-clinica). O médico entra por convite pessoal
/// e configura o 2FA no primeiro acesso; o admin pode desativar e reativar o acesso.
/// </summary>
public interface IDoctorService
{
    /// <summary>Todos os médicos da clínica, em ordem de nome (inclusive os desativados).</summary>
    Task<IReadOnlyList<DoctorDetail>> ListAsync(CancellationToken ct = default);

    Task<DoctorDetail?> GetAsync(Guid doctorId, CancellationToken ct = default);

    /// <summary>Cadastro pela recepção ou pelo admin: cria a conta sem senha (convite pendente) e o registro.</summary>
    Task<CreateDoctorResult> CreateAsync(DoctorData data, string email, CancellationToken ct = default);

    /// <summary>Correção. O e-mail só muda enquanto o convite está pendente.</summary>
    Task<UpdateDoctorResult> UpdateAsync(Guid doctorId, DoctorData data, string? email, CancellationToken ct = default);

    /// <summary>Conta do médico, para reenviar o convite.</summary>
    Task<DoctorInviteCheck> CheckInviteAsync(Guid doctorId, CancellationToken ct = default);

    /// <summary>
    /// Desativa ou reativa o acesso. Desativar renova o security stamp: as sessões abertas caem em até 1 minuto
    /// e o convite pendente deixa de valer. O registro e a auditoria ficam.
    /// </summary>
    Task<SetActiveResult> SetActiveAsync(Guid doctorId, bool active, CancellationToken ct = default);

    /// <summary>Só o admin (spec pagamentos). Sem valor, o tipo não é cobrado; não muda cobranças existentes.</summary>
    Task<SetPricesResult> SetPricesAsync(Guid doctorId, int? telehealthCents, int? inPersonCents, CancellationToken ct = default);
}

public enum SetPricesResult { Updated, NotFound, Invalid }

/// <summary>Dados do registro. Crm pode vir com pontos; CrmState é a UF do conselho.</summary>
public sealed record DoctorData(string FullName, string Crm, string CrmState, string Specialty);

public enum DoctorCheck { Ok, InvalidName, InvalidCrm, InvalidCrmState, InvalidSpecialty, DuplicateCrm }

public sealed record CreateDoctorResult(DoctorCheck Check, Guid? DoctorId = null, Guid? UserId = null, string? EmailError = null);

public enum UpdateDoctorResult
{
    Updated, NotFound, EmailLocked, EmailInUse, InvalidName, InvalidCrm, InvalidCrmState, InvalidSpecialty, DuplicateCrm
}

public enum DoctorInviteState { Pending, AlreadyActive, Deactivated, NotFound }

public sealed record DoctorInviteCheck(DoctorInviteState State, Guid? UserId = null);

public enum SetActiveResult { Done, NotFound, OwnAccount, AdminAccount }

/// <summary>Situação do acesso do médico.</summary>
public static class DoctorAccess
{
    /// <summary>Convite enviado, senha ainda não criada.</summary>
    public const string Invited = "invited";
    /// <summary>Senha criada, 2FA ainda não configurado: sem acesso a dados clínicos.</summary>
    public const string TwoFactorPending = "twofa_pending";
    public const string Active = "active";
    /// <summary>Acesso desativado pelo admin.</summary>
    public const string Deactivated = "deactivated";
}

public sealed record DoctorDetail(
    Guid Id,
    Guid UserId,
    string FullName,
    string? Email,
    string Crm,
    string CrmState,
    string Specialty,
    string Access,
    DateTime CreatedAt,
    int? TelehealthPriceCents = null,
    int? InPersonPriceCents = null);
