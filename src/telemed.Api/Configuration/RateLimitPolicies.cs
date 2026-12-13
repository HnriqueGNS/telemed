namespace telemed.Api.Configuration;

public static class RateLimitPolicies
{
    /// <summary>Ações que recebem senha ou código (login, 2FA, cadastro): limitadas por IP contra força bruta.</summary>
    public const string Auth = "auth";
}

public class AuthRateLimitOptions
{
    public const string Section = "RateLimiting:Auth";
    public int PermitLimit { get; set; } = 10;
    public int WindowSeconds { get; set; } = 60;
}
