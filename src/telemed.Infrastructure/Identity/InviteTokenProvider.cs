using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace telemed.Infrastructure.Identity;

/// <summary>
/// Token do convite pessoal (conta criada pela recepção, sem senha): vale 7 dias. É de uso único porque
/// criar a senha renova o security stamp, que faz parte do token; trocar o e-mail do convite também o invalida.
/// </summary>
public sealed class InviteTokenProvider(
    IDataProtectionProvider dataProtectionProvider,
    IOptions<InviteTokenProviderOptions> options,
    ILogger<DataProtectorTokenProvider<ApplicationUser>> logger)
    : DataProtectorTokenProvider<ApplicationUser>(dataProtectionProvider, options, logger)
{
    public const string ProviderName = "Invite";
    public const string Purpose = "Invite";
    public const int LifespanDays = 7;
    public static readonly TimeSpan Lifespan = TimeSpan.FromDays(LifespanDays);
}

public sealed class InviteTokenProviderOptions : DataProtectionTokenProviderOptions
{
    public InviteTokenProviderOptions()
    {
        Name = InviteTokenProvider.ProviderName;
        TokenLifespan = InviteTokenProvider.Lifespan;
    }
}
