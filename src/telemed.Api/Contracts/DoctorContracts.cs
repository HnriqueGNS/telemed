using System.ComponentModel.DataAnnotations;
using telemed.Application.Clinics;
using telemed.Application.Doctors;

namespace telemed.Api.Contracts;

/// <summary>Cadastro pela recepção ou pelo admin. Crm só com números; CrmState é a UF do conselho.</summary>
public record CreateDoctorRequest(
    [Required, StringLength(150)] string FullName,
    [Required, StringLength(12)] string Crm,
    [Required, StringLength(2)] string CrmState,
    [Required, StringLength(80)] string Specialty,
    [Required, EmailAddress, StringLength(256)] string Email,
    bool SendInvite = true);

/// <summary>Correção. Email sem valor mantém o atual; só muda enquanto o convite estiver pendente.</summary>
public record UpdateDoctorRequest(
    [Required, StringLength(150)] string FullName,
    [Required, StringLength(12)] string Crm,
    [Required, StringLength(2)] string CrmState,
    [Required, StringLength(80)] string Specialty,
    [EmailAddress, StringLength(256)] string? Email);

/// <summary>access: invited, twofa_pending, active ou deactivated.</summary>
public record DoctorResponse(
    Guid Id,
    string FullName,
    string? Email,
    string Crm,
    string CrmState,
    string Specialty,
    string Access,
    DateTime CreatedAt,
    int? TelehealthPriceCents,
    int? InPersonPriceCents)
{
    public static DoctorResponse From(DoctorDetail d) =>
        new(d.Id, d.FullName, d.Email, d.Crm, d.CrmState, d.Specialty, d.Access, d.CreatedAt, d.TelehealthPriceCents, d.InPersonPriceCents);
}

/// <summary>Valores em centavos; nulo tira a cobrança do tipo (spec pagamentos).</summary>
public record DoctorPricesRequest(int? TelehealthCents, int? InPersonCents);

/// <summary>Só o admin. Cnpj e Address vazios apagam o valor.</summary>
public record UpdateClinicRequest(
    [Required, StringLength(120)] string Name,
    [StringLength(18)] string? Cnpj,
    [StringLength(200)] string? Address);

public record ClinicResponse(Guid Id, string Name, string? Cnpj, string? Address, int ActiveDoctors, int Patients)
{
    public static ClinicResponse From(ClinicDetail c) => new(c.Id, c.Name, c.Cnpj, c.Address, c.ActiveDoctors, c.Patients);
}
