namespace telemed.Infrastructure.Payments;

/// <summary>Seção "Payments" (spec pagamentos, configuração).</summary>
public sealed class PaymentOptions
{
    public const string Section = "Payments";
    public const string DevProvider = "Dev";
    public const string MercadoPagoProvider = "MercadoPago";

    /// <summary>"Dev" (só em Development/Testing), "MercadoPago" ou vazio (só baixa manual).</summary>
    public string? Provider { get; set; }

    public MercadoPagoOptions MercadoPago { get; set; } = new();
}

/// <summary>As credenciais são de cada clínica e ficam no banco; aqui só o endereço da API.</summary>
public sealed class MercadoPagoOptions
{
    public string BaseUrl { get; set; } = "https://api.mercadopago.com";
}
