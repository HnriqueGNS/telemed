using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using telemed.Api.Configuration;
using telemed.Api.Contracts;
using telemed.Api.Services;
using telemed.Application.Abstractions;
using telemed.Application.Auditing;
using telemed.Application.Consents;
using telemed.Application.Patients;
using telemed.Infrastructure.Identity;
using telemed.Infrastructure.Persistence;

namespace telemed.Api.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController(
    UserManager<ApplicationUser> users,
    SignInManager<ApplicationUser> signIn,
    AppDbContext db,
    IConsentService consents,
    IPatientService patients,
    IAuditLog audit,
    AccountEmails emails,
    ICurrentUser currentUser,
    ILogger<AuthController> logger) : ControllerBase
{
    private const string Issuer = "Telemed";

    private static string CleanCode(string code) => code.Replace(" ", "").Replace("-", "");

    private static string FormatKey(string key) => string.Join(' ', key.Chunk(4).Select(c => new string(c))).ToLowerInvariant();

    private static string BuildUri(string email, string key) =>
        $"otpauth://totp/{Uri.EscapeDataString(Issuer)}:{Uri.EscapeDataString(email)}" +
        $"?secret={key}&issuer={Uri.EscapeDataString(Issuer)}&digits=6";

    [EnableRateLimiting(RateLimitPolicies.Auth)]
    [HttpPost("register")]
    public async Task<IActionResult> Register(RegisterRequest req)
    {
        if (!await db.Clinics.AnyAsync(c => c.Id == req.ClinicId))
            return BadRequest(new { error = "Clínica inválida." });

        // O cadastro só existe com o aceite da versão vigente dos termos da clínica (spec telas-do-paciente).
        var terms = await consents.GetCurrentTermsAsync(req.ClinicId);
        if (terms is null)
            return BadRequest(new { error = "A clínica ainda não publicou os termos de uso. Procure a clínica." });

        if (terms.Version != req.TermsVersion.Trim())
            return Conflict(new { error = "Os termos foram atualizados. Leia e aceite a versão atual.", currentVersion = terms.Version });

        // Conta, perfil e aceite entram juntos: sem o aceite gravado, a conta não fica criada.
        await using var tx = await db.Database.BeginTransactionAsync();

        var user = new ApplicationUser
        {
            UserName = req.Email,
            Email = req.Email,
            FullName = req.FullName.Trim(),
            ClinicId = req.ClinicId
        };

        var result = await users.CreateAsync(user, req.Password);
        if (!result.Succeeded)
            return BadRequest(new { errors = result.Errors.Select(e => e.Description) });

        await users.AddToRoleAsync(user, Roles.Patient);

        AcceptResult accepted;
        using (db.UseClinicScope(req.ClinicId))
        {
            // A ficha entra no mesmo SaveChanges do aceite.
            var ficha = await patients.AddForNewUserAsync(user.Id, new PatientData(req.FullName, req.Cpf, req.BirthDate, null));
            if (ficha != PatientCheck.Ok)
            {
                return RegisterError(ficha);
            }

            try
            {
                accepted = await consents.AcceptAsync(user.Id, terms.Version);
            }
            catch (DbUpdateException)
            {
                // Dois cadastros com o mesmo CPF ao mesmo tempo: o índice único segura o segundo.
                return RegisterError(PatientCheck.DuplicateCpf);
            }
        }

        if (accepted != AcceptResult.Accepted)
        {
            // Os termos mudaram entre a leitura e o aceite: desfaz a conta.
            return Conflict(new { error = "Os termos foram atualizados. Leia e aceite a versão atual." });
        }

        await tx.CommitAsync();

        // Depois do commit: uma falha no envio não desfaz a conta, e a pessoa pode pedir o reenvio.
        await emails.SendEmailConfirmationAsync(user, await users.GenerateEmailConfirmationTokenAsync(user));
        return StatusCode(StatusCodes.Status201Created, new { user.Id });
    }

    [EnableRateLimiting(RateLimitPolicies.Auth)]
    [HttpPost("login")]
    public async Task<IActionResult> Login(LoginRequest req)
    {
        var user = await users.FindByEmailAsync(req.Email);
        if (user is null || !user.IsActive)
        {
            return Unauthorized(new { error = "Credenciais inválidas." });
        }

        var result = await signIn.PasswordSignInAsync(
            user, req.Password, isPersistent: false, lockoutOnFailure: true);

        if (result.Succeeded)
        {
            var roles = await users.GetRolesAsync(user);
            var mustSetUp = !user.TwoFactorEnabled && roles.Any(r => SecurityPolicies.TwoFactorRoles.Contains(r));
            return Ok(new { requiresTwoFactor = false, requiresTwoFactorSetup = mustSetUp });
        }

        if (result.RequiresTwoFactor)
        {
             return Ok(new { requiresTwoFactor = true });
        }

        if (result.IsLockedOut)
        {  
            return StatusCode(StatusCodes.Status423Locked,
                new { error = "Conta temporariamente bloqueada. Tente mais tarde." });
        }

        if (result.IsNotAllowed && !await users.IsEmailConfirmedAsync(user))
        {
            // O Identity recusa antes de conferir a senha e o bloqueio. Só revela que falta confirmar o e-mail
            // para quem acertou a senha fora do bloqueio; um erro conta para o bloqueio, como no login normal.
            if (await users.IsLockedOutAsync(user))
            {
                return StatusCode(StatusCodes.Status423Locked,
                    new { error = "Conta temporariamente bloqueada. Tente mais tarde." });
            }

            if (await users.CheckPasswordAsync(user, req.Password))
            {
                return StatusCode(StatusCodes.Status403Forbidden, new
                {
                    error = "Confirme seu e-mail para entrar. Enviamos um link para a sua caixa de entrada.",
                    requiresEmailConfirmation = true
                });
            }

            await users.AccessFailedAsync(user);
        }

        return Unauthorized(new { error = "Credenciais inválidas." });
    }

    private const string NeutralEmailMessage =
        "Se houver uma conta com este e-mail, enviaremos as instruções em instantes. Confira também a caixa de spam.";

    private const string InvalidLinkMessage = "Este link é inválido ou expirou. Peça um novo link.";

    /// <summary>Reenvia o link de confirmação. Responde igual exista a conta ou não.</summary>
    [EnableRateLimiting(RateLimitPolicies.Auth)]
    [HttpPost("email/resend")]
    public async Task<IActionResult> ResendConfirmation(EmailRequest req)
    {
        var user = await users.FindByEmailAsync(req.Email);
        if (user is { IsActive: true } && !await users.IsEmailConfirmedAsync(user))
        {
            await emails.SendEmailConfirmationAsync(user, await users.GenerateEmailConfirmationTokenAsync(user));
        }

        return Accepted(new { message = NeutralEmailMessage });
    }

    [EnableRateLimiting(RateLimitPolicies.Auth)]
    [HttpPost("email/confirm")]
    public async Task<IActionResult> ConfirmEmail(ConfirmEmailRequest req)
    {
        var user = await users.FindByIdAsync(req.UserId.ToString());
        var token = AccountEmails.DecodeToken(req.Token);
        if (user is null || token is null)
        {
            return BadRequest(new { error = InvalidLinkMessage, invalidLink = true });
        }

        if (await users.IsEmailConfirmedAsync(user))
        {
            return Ok(new { ok = true });
        }

        var result = await users.ConfirmEmailAsync(user, token);
        if (!result.Succeeded)
        {
            return BadRequest(new { error = InvalidLinkMessage, invalidLink = true });
        }

        await AuditForUserAsync(user, AuditActions.EmailConfirmed);
        return Ok(new { ok = true });
    }

    private ObjectResult RegisterError(PatientCheck check) => check switch
    {
        PatientCheck.InvalidName => BadRequest(new { error = "Informe nome e sobrenome.", field = "fullName" }),
        PatientCheck.InvalidCpf => BadRequest(new { error = "CPF inválido.", field = "cpf" }),
        PatientCheck.InvalidBirthDate => BadRequest(new { error = "Informe uma data de nascimento válida.", field = "birthDate" }),
        // Sem confirmar que o CPF é paciente da clínica para quem não está logado.
        _ => Conflict(new { error = "Não foi possível concluir o cadastro com estes dados. Se você já é paciente da clínica, fale com a recepção." })
    };

    /// <summary>
    /// Confere o link do convite antes de mostrar o formulário. Responde igual para link inválido, vencido,
    /// já usado ou de conta excluída ou desativada. kind: "patient" (aceita os termos), "doctor" ou "admin"
    /// (configuram o 2FA no primeiro acesso).
    /// </summary>
    [EnableRateLimiting(RateLimitPolicies.Auth)]
    [HttpPost("invite/check")]
    public async Task<IActionResult> CheckInvite(InviteLinkRequest req)
    {
        var (user, kind) = await InvitedUserAsync(req.UserId, req.Token);
        if (user is null)
        {
            return BadRequest(new { error = InvalidInviteMessage, invalidLink = true });
        }

        return Ok(new { firstName = user.FullName.Split(' ')[0], user.Email, user.ClinicId, kind = kind.ToString().ToLowerInvariant() });
    }

    /// <summary>
    /// Primeiro acesso pelo convite: cria a senha, confirma o e-mail (o link chegou nele) e, para o paciente,
    /// grava o aceite da versão vigente, tudo junto. O médico e o admin não aceitam os termos do paciente: eles
    /// configuram o 2FA ao entrar. Criar a senha renova o security stamp: o link não vale de novo.
    /// </summary>
    [EnableRateLimiting(RateLimitPolicies.Auth)]
    [HttpPost("invite/accept")]
    public async Task<IActionResult> AcceptInvite(AcceptInviteRequest req)
    {
        var (user, kind) = await InvitedUserAsync(req.UserId, req.Token);
        if (user is null)
        {
            return BadRequest(new { error = InvalidInviteMessage, invalidLink = true });
        }

        var clinicId = user.ClinicId!.Value;
        if (currentUser.ClinicId is { } logada && logada != clinicId)
        {
            return Conflict(new { error = "Este navegador está com outra conta aberta. Saia dela e abra o convite de novo." });
        }

        if (kind != InviteKind.Patient)
        {
            return await AcceptStaffInviteAsync(user, clinicId, req.Password);
        }

        var terms = await consents.GetCurrentTermsAsync(clinicId);
        if (terms is null)
        {
            return BadRequest(new { error = "A clínica ainda não publicou os termos de uso. Procure a clínica." });
        }

        if (terms.Version != req.TermsVersion?.Trim())
        {
            return Conflict(new { error = "Os termos foram atualizados. Leia e aceite a versão atual.", currentVersion = terms.Version });
        }

        await using var tx = await db.Database.BeginTransactionAsync();

        user.EmailConfirmed = true;
        var result = await users.AddPasswordAsync(user, req.Password);
        if (!result.Succeeded)
        {
            return result.Errors.Any(e => e.Code == "UserAlreadyHasPassword")
                ? BadRequest(new { error = InvalidInviteMessage, invalidLink = true })
                : BadRequest(new { error = "A senha não atende aos requisitos." });
        }

        AcceptResult accepted;
        using (db.UseClinicScope(clinicId))
        {
            audit.Record(AuditActions.InviteAccepted, "User", user.Id, actorUserId: user.Id);
            accepted = await consents.AcceptAsync(user.Id, terms.Version);
        }

        if (accepted is not (AcceptResult.Accepted or AcceptResult.AlreadyActive))
        {
            return Conflict(new { error = "Os termos foram atualizados. Leia e aceite a versão atual." });
        }

        await tx.CommitAsync();
        return Ok(new { ok = true });
    }

    private const string InvalidInviteMessage =
        "Este convite não vale mais: ele venceu ou já foi usado. Se ainda não criou o acesso, peça um novo convite à recepção.";

    private async Task<IActionResult> AcceptStaffInviteAsync(ApplicationUser user, Guid clinicId, string password)
    {
        await using var tx = await db.Database.BeginTransactionAsync();

        user.EmailConfirmed = true;
        var result = await users.AddPasswordAsync(user, password);
        if (!result.Succeeded)
        {
            return result.Errors.Any(e => e.Code == "UserAlreadyHasPassword")
                ? BadRequest(new { error = InvalidInviteMessage, invalidLink = true })
                : BadRequest(new { error = "A senha não atende aos requisitos." });
        }

        using (db.UseClinicScope(clinicId))
        {
            audit.Record(AuditActions.InviteAccepted, "User", user.Id, actorUserId: user.Id);
            await db.SaveChangesAsync();
        }

        await tx.CommitAsync();
        return Ok(new { ok = true });
    }

    private enum InviteKind { Patient, Doctor, Admin }

    /// <summary>
    /// Conta convidada (sem senha, ativa, de paciente, médico ou admin) cujo token confere. kind diz qual
    /// primeiro acesso segue.
    /// </summary>
    private async Task<(ApplicationUser? User, InviteKind Kind)> InvitedUserAsync(Guid userId, string encodedToken)
    {
        var user = await users.FindByIdAsync(userId.ToString());
        var token = AccountEmails.DecodeToken(encodedToken);
        if (user is not { IsActive: true, PasswordHash: null, ClinicId: not null } || token is null)
        {
            return (null, default);
        }

        InviteKind? kind = await users.IsInRoleAsync(user, Roles.Admin) ? InviteKind.Admin
            : await users.IsInRoleAsync(user, Roles.Doctor) ? InviteKind.Doctor
            : await users.IsInRoleAsync(user, Roles.Patient) ? InviteKind.Patient
            : null;
        if (kind is null)
        {
            return (null, default);
        }

        return await users.VerifyUserTokenAsync(user, InviteTokenProvider.ProviderName, InviteTokenProvider.Purpose, token)
            ? (user, kind.Value)
            : (null, default);
    }

    /// <summary>"Esqueci minha senha": envia o link de 30 min. Responde igual exista a conta ou não.</summary>
    [EnableRateLimiting(RateLimitPolicies.Auth)]
    [HttpPost("password/forgot")]
    public async Task<IActionResult> ForgotPassword(EmailRequest req)
    {
        var user = await users.FindByEmailAsync(req.Email);
        if (user is { IsActive: true })
        {
            await emails.SendPasswordResetAsync(user, await users.GeneratePasswordResetTokenAsync(user));
            await AuditForUserAsync(user, AuditActions.PasswordResetRequested);
        }

        return Accepted(new { message = NeutralEmailMessage });
    }

    /// <summary>
    /// Troca a senha pelo link. Renova o security stamp (as outras sessões caem em até 1 minuto e o link
    /// não vale de novo) e não mexe no 2FA (decisão 6 da spec).
    /// </summary>
    [EnableRateLimiting(RateLimitPolicies.Auth)]
    [HttpPost("password/reset")]
    public async Task<IActionResult> ResetPassword(ResetPasswordRequest req)
    {
        var user = await users.FindByIdAsync(req.UserId.ToString());
        var token = AccountEmails.DecodeToken(req.Token);
        if (user is not { IsActive: true } || token is null)
        {
            return BadRequest(new { error = InvalidLinkMessage, invalidLink = true });
        }

        var result = await users.ResetPasswordAsync(user, token, req.NewPassword);
        if (!result.Succeeded)
        {
            return result.Errors.Any(e => e.Code == "InvalidToken")
                ? BadRequest(new { error = InvalidLinkMessage, invalidLink = true })
                : BadRequest(new { error = "A nova senha não atende aos requisitos." });
        }

        // Quem abriu o link recebido por e-mail provou que controla a caixa de entrada.
        if (!user.EmailConfirmed)
        {
            user.EmailConfirmed = true;
        }

        // Um bloqueio por senhas erradas não deve impedir o acesso com a senha nova.
        user.AccessFailedCount = 0;
        user.LockoutEnd = null;
        await users.UpdateAsync(user);

        await AuditForUserAsync(user, AuditActions.PasswordReset);
        return Ok(new { ok = true });
    }

    /// <summary>Auditoria de ações sem login: a clínica vem da conta, não do cookie.</summary>
    private async Task AuditForUserAsync(ApplicationUser user, string action)
    {
        if (user.ClinicId is not { } clinicId)
        {
            return;
        }

        // Quem abre o link logado em outra clínica não pode abrir o escopo desta: a ação vale, sem o registro.
        if (currentUser.ClinicId is { } logada && logada != clinicId)
        {
            logger.LogWarning("Ação {Action} sem auditoria: sessão de outra clínica no navegador", action);
            return;
        }

        using (db.UseClinicScope(clinicId))
        {
            audit.Record(action, "User", user.Id, actorUserId: user.Id);
            await db.SaveChangesAsync();
        }
    }

    [EnableRateLimiting(RateLimitPolicies.Auth)]
    [HttpPost("login-2fa")]
    public async Task<IActionResult> LoginTwoFactor(TwoFactorCodeRequest req)
    {
        var result = await signIn.TwoFactorAuthenticatorSignInAsync(CleanCode(req.Code), isPersistent: false, rememberClient: false);

        if (result.Succeeded)
        {
            return Ok(new { ok = true });
        }

        if (result.IsLockedOut)
        {
            return StatusCode(StatusCodes.Status423Locked, new { error = "Conta temporariamente bloqueada. Tente novamente mais tarde."  });
        }

        return Unauthorized(new { error = "Código inválido." });
    }

    [EnableRateLimiting(RateLimitPolicies.Auth)]
    [HttpPost("login-2fa-recovery")]
    public async Task<IActionResult> LoginRecovery(RecoveryCodeRequest req)
    {
        var result = await signIn.TwoFactorRecoveryCodeSignInAsync(req.RecoveryCode.Replace(" ", ""));

        if (result.Succeeded)
        {
            return Ok(new { ok = true });
        }

        if (result.IsLockedOut)
        {
            return StatusCode(StatusCodes.Status423Locked, new { error = "Conta temporariamente bloqueada. Tente novamente mais tarde." });
        }

        return Unauthorized(new { error = "Código de recuperação inválido." });
    }

    [Authorize]
    [HttpPost("logout")]
    public async Task<IActionResult> Logout()
    {
        await signIn.SignOutAsync();
        return NoContent();
    }

    [Authorize]
    [HttpGet("me")]
    public async Task<IActionResult> Me()
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Unauthorized();

        var roles = await users.GetRolesAsync(user);
        return Ok(new
        {
            user.Id,
            user.Email,
            user.FullName,
            user.ClinicId,
            roles,
            twoFactorEnabled = user.TwoFactorEnabled
        });
    }

    [Authorize]
    [HttpPost("2fa/setup")]
    public async Task<IActionResult> TwoFactorSetup()
    {
        var user = await users.GetUserAsync(User);

        if(user is null)
        {
            return Unauthorized();
        }

        if (user.TwoFactorEnabled)
        {
            return Conflict(new {error = "O 2FA já está ativo." });
        }

        // Reaproveita a chave pendente: um QR code já escaneado continua valendo se a pessoa sair e entrar de novo.
        var (key, created) = await users.GetOrCreateAuthenticatorKeyAsync(user);
        if (created)
        {
            // Criar a chave troca o security stamp; sem renovar o cookie, a sessão cairia na próxima revalidação
            // (a cada 1 minuto) e o 2fa/enable responderia 401.
            await signIn.RefreshSignInAsync(user);
        }

        return Ok(new
        {
            sharedKey = FormatKey(key),
            otpauthUri = BuildUri(user.Email!, key)
        });
    }

    [Authorize]
    [EnableRateLimiting(RateLimitPolicies.Auth)]
    [HttpPost("2fa/enable")]
    public async Task<IActionResult> TwoFactorEnable(TwoFactorCodeRequest req)
    {
        var user = await users.GetUserAsync(User);

        if(user is null)
        {
            return Unauthorized();
        }

        if (user.TwoFactorEnabled)
        {
            return Conflict(new { error = "O 2FA já está ativo" });
        }

        var valid = await users.VerifyTwoFactorTokenAsync(user, TokenOptions.DefaultAuthenticatorProvider, CleanCode(req.Code));

        if (!valid)
        {
            return BadRequest(new { error = "Código inválido." });
        }

        await users.SetTwoFactorEnabledAsync(user, true);

        var codes = await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10);
        await signIn.RefreshSignInAsync(user);
        return Ok(new { recoveryCodes = codes });
    }
    [Authorize]
    [EnableRateLimiting(RateLimitPolicies.Auth)]
    [HttpPost("2fa/disable")]
    public async Task<IActionResult> TwoFactorDisable(TwoFactorDisableRequest req)
    {
        var user = await users.GetUserAsync(User);

        if(user is null)
        {
            return Unauthorized();
        }

        var roles = await users.GetRolesAsync(user);

        if(roles.Any(r => SecurityPolicies.TwoFactorRoles.Contains(r)))
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "O 2FA é obrigatório para o seu perfil." });
        }

        if(!await users.CheckPasswordAsync(user, req.Password))
        {
            return BadRequest(new { error = "Senha incorreta." });
        }

        var valid = await users.VerifyTwoFactorTokenAsync(user, TokenOptions.DefaultAuthenticatorProvider, CleanCode(req.Code));
        if (!valid)
        {
            return BadRequest(new { error = "Código inválido." });
        }

        await users.SetTwoFactorEnabledAsync(user, false);
        await users.ResetAuthenticatorKeyAsync(user);
        await signIn.RefreshSignInAsync(user);

        return NoContent();
    }
}
