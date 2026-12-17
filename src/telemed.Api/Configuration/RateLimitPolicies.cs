namespace telemed.Api.Configuration;

public static class RateLimitPolicies
{
    /// <summary>Ações que recebem senha ou código (login, 2FA, cadastro): limitadas por IP contra força bruta.</summary>
    public const string Auth = "auth";

    /// <summary>Verificação pública de documentos: limitada por IP contra a varredura de códigos.</summary>
    public const string PublicVerification = "public-verification";
}

public class AuthRateLimitOptions
{
    public const string Section = "RateLimiting:Auth";
    public int PermitLimit { get; set; } = 10;
    public int WindowSeconds { get; set; } = 60;
}
