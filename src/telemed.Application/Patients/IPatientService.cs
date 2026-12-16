using telemed.Application.Consents;

namespace telemed.Application.Patients;

/// <summary>
/// Ficha do paciente na clínica do contexto atual (Etapa 3 da spec telas-do-paciente). A ficha nasce junto
/// com a conta: pelo cadastro do link da clínica ou pela recepção, com convite pessoal para criar a senha.
/// </summary>
public interface IPatientService
{
    /// <summary>
    /// Lista da equipe. query com 11 dígitos busca o CPF inteiro (índice cego); outro texto busca no nome.
    /// O CPF vem mascarado.
    /// </summary>
    Task<PatientPage> ListAsync(string? query, bool onlyConsentPending, CancellationToken ct = default);

    Task<PatientDetail?> GetAsync(Guid patientId, CancellationToken ct = default);

    /// <summary>A ficha do próprio paciente logado.</summary>
    Task<PatientDetail?> GetByUserAsync(Guid userId, CancellationToken ct = default);

    /// <summary>CPF completo para a equipe. Grava a visualização na auditoria.</summary>
    Task<string?> RevealCpfAsync(Guid patientId, CancellationToken ct = default);

    /// <summary>Cadastro pela recepção: cria a conta sem senha (convite pendente) e a ficha.</summary>
    Task<CreatePatientResult> CreateAsync(PatientData data, string email, CancellationToken ct = default);

    /// <summary>
    /// Ficha de uma conta que acabou de ser criada pelo cadastro do link da clínica. Grava no contexto,
    /// sem SaveChanges: quem chama salva junto com a conta.
    /// </summary>
    Task<PatientCheck> AddForNewUserAsync(Guid userId, PatientData data, CancellationToken ct = default);

    /// <summary>Correção pela recepção. Cpf vazio mantém o atual. O e-mail só muda enquanto o convite está pendente.</summary>
    Task<UpdatePatientResult> UpdateAsync(Guid patientId, PatientData data, string? email, CancellationToken ct = default);

    /// <summary>Conta do paciente, para reenviar o convite. Null se o acesso já foi criado ou a conta foi excluída.</summary>
    Task<InviteCheck> CheckInviteAsync(Guid patientId, CancellationToken ct = default);
}

/// <summary>Dados da ficha. Cpf pode vir com pontos e traço.</summary>
public sealed record PatientData(string FullName, string Cpf, DateOnly BirthDate, string? Phone);

public enum PatientCheck { Ok, InvalidName, InvalidCpf, InvalidBirthDate, InvalidPhone, DuplicateCpf }

public sealed record CreatePatientResult(PatientCheck Check, Guid? PatientId = null, Guid? UserId = null, string? EmailError = null);

public enum UpdatePatientResult { Updated, NotFound, AccountDeleted, EmailLocked, EmailInUse, InvalidName, InvalidCpf, InvalidBirthDate, InvalidPhone, DuplicateCpf }

public enum InviteState { Pending, AlreadyActive, AccountDeleted, NotFound }

public sealed record InviteCheck(InviteState State, Guid? UserId = null);

/// <summary>Situação do acesso do paciente.</summary>
public static class PatientAccess
{
    /// <summary>Convite enviado, senha ainda não criada.</summary>
    public const string Invited = "invited";
    /// <summary>Cadastrou-se pelo link e ainda não confirmou o e-mail.</summary>
    public const string Unconfirmed = "unconfirmed";
    public const string Active = "active";
    /// <summary>Conta excluída a pedido do titular: a ficha fica guardada.</summary>
    public const string Deleted = "deleted";
}

public sealed record PatientConsentInfo(ConsentStatus Status, string? Version, DateTime? At);

public sealed record PatientListItem(
    Guid Id,
    string FullName,
    string? Email,
    string CpfMasked,
    DateOnly BirthDate,
    string Access,
    PatientConsentInfo Consent);

public sealed record PatientPage(IReadOnlyList<PatientListItem> Items, int Total, int ConsentPending, string? CurrentTermsVersion);

public sealed record PatientDetail(
    Guid Id,
    Guid UserId,
    string FullName,
    string? Email,
    string CpfMasked,
    DateOnly BirthDate,
    string? Phone,
    string Access,
    PatientConsentInfo Consent,
    string? CurrentTermsVersion,
    DateTime CreatedAt);
