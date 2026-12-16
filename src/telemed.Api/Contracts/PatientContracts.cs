using System.ComponentModel.DataAnnotations;
using telemed.Application.Consents;
using telemed.Application.Patients;

namespace telemed.Api.Contracts;

/// <summary>Query: parte do nome ou o CPF inteiro (com ou sem pontos). Pending: só sem o consentimento vigente.</summary>
public record SearchPatientsRequest([StringLength(150, ErrorMessage = "Busca longa demais.")] string? Query, bool Pending = false);

/// <summary>Cadastro pela recepção. O CPF pode vir com pontos e traço.</summary>
public record CreatePatientRequest(
    [Required, StringLength(150)] string FullName,
    [Required, StringLength(14)] string Cpf,
    DateOnly BirthDate,
    [StringLength(20)] string? Phone,
    [Required, EmailAddress, StringLength(256)] string Email,
    bool SendInvite = true);

/// <summary>
/// Correção pela recepção. Cpf e Email sem valor mantêm os atuais (a tela não recebe o CPF inteiro para
/// preencher o formulário). Email só muda enquanto o convite estiver pendente.
/// </summary>
public record UpdatePatientRequest(
    [Required, StringLength(150)] string FullName,
    [StringLength(14)] string? Cpf,
    DateOnly BirthDate,
    [StringLength(20)] string? Phone,
    [EmailAddress, StringLength(256)] string? Email);

public record PatientConsentResponse(string Status, string? Version, DateTime? At)
{
    public static PatientConsentResponse From(PatientConsentInfo c) => new(StatusName(c.Status), c.Version, c.At);

    public static string StatusName(ConsentStatus status) => status switch
    {
        ConsentStatus.Active => "active",
        ConsentStatus.Outdated => "outdated",
        ConsentStatus.Revoked => "revoked",
        _ => "pending"
    };
}

public record PatientListItemResponse(
    Guid Id, string FullName, string? Email, string CpfMasked, DateOnly BirthDate, string Access, PatientConsentResponse Consent)
{
    public static PatientListItemResponse From(PatientListItem p) =>
        new(p.Id, p.FullName, p.Email, p.CpfMasked, p.BirthDate, p.Access, PatientConsentResponse.From(p.Consent));
}

public record PatientPageResponse(IEnumerable<PatientListItemResponse> Items, int Total, int ConsentPending, string? CurrentTermsVersion);

public record PatientResponse(
    Guid Id,
    string FullName,
    string? Email,
    string CpfMasked,
    DateOnly BirthDate,
    string? Phone,
    string Access,
    PatientConsentResponse Consent,
    string? CurrentTermsVersion,
    DateTime CreatedAt)
{
    public static PatientResponse From(PatientDetail p) => new(
        p.Id, p.FullName, p.Email, p.CpfMasked, p.BirthDate, p.Phone, p.Access,
        PatientConsentResponse.From(p.Consent), p.CurrentTermsVersion, p.CreatedAt);
}

public record InviteLinkRequest([Required] Guid UserId, [Required, StringLength(2048)] string Token);

/// <summary>
/// Primeiro acesso pelo convite: cria a senha e, para o paciente, aceita a versão dos termos que leu
/// (obrigatória para ele; o médico não envia).
/// </summary>
public record AcceptInviteRequest(
    [Required] Guid UserId,
    [Required, StringLength(2048)] string Token,
    [Required, StringLength(128)] string Password,
    [StringLength(20)] string? TermsVersion);
