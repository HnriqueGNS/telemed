using System.ComponentModel.DataAnnotations;

namespace telemed.Api.Contracts;

public record RegisterRequest(
    [Required, StringLength(150, MinimumLength = 3)] string FullName,
    [Required, EmailAddress, StringLength(256)] string Email,
    [Required, StringLength(128)] string Password,
    Guid ClinicId,
    // A ficha nasce com o cadastro: CPF (com ou sem pontos e traço) e data de nascimento.
    [Required, StringLength(14)] string Cpf,
    DateOnly BirthDate,
    // Versão dos termos que a pessoa leu e aceitou na tela de cadastro (GET /api/clinics/{id}/terms/current).
    [Required, StringLength(20)] string TermsVersion);

public record LoginRequest(
    [Required, EmailAddress] string Email,
    [Required] string Password);

public record TwoFactorCodeRequest(
    [Required, StringLength(10, MinimumLength = 6)] string Code);

public record TwoFactorDisableRequest(
    [Required] string Password,
    [Required, StringLength(10, MinimumLength = 6)] string Code);

public record EmailRequest(
    [Required, EmailAddress, StringLength(256)] string Email);

/// <param name="Token">Como veio no link (Base64 URL).</param>
public record ConfirmEmailRequest(
    Guid UserId,
    [Required, StringLength(2048)] string Token);

public record ResetPasswordRequest(
    Guid UserId,
    [Required, StringLength(2048)] string Token,
    [Required, StringLength(128)] string NewPassword);

public record RecoveryCodeRequest(
    [Required, StringLength(20, MinimumLength = 8)] string RecoveryCode);