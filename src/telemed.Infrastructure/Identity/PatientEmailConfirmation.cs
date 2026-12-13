using Microsoft.AspNetCore.Identity;

namespace telemed.Infrastructure.Identity;

/// <summary>
/// O paciente só entra depois de confirmar o e-mail. Contas da equipe são criadas pela clínica e não passam
/// por esta regra (spec telas-do-paciente, Etapa 2).
/// </summary>
public sealed class PatientEmailConfirmation : IUserConfirmation<ApplicationUser>
{
    public async Task<bool> IsConfirmedAsync(UserManager<ApplicationUser> manager, ApplicationUser user) =>
        await manager.IsEmailConfirmedAsync(user) || !await manager.IsInRoleAsync(user, Roles.Patient);
}
