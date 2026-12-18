namespace telemed.Domain.Entities;

public class Clinic
{
    public Guid Id { get; set; }
    public string Name { get; set; } = default!;
    /// <summary>Só dígitos.</summary>
    public string? Cnpj { get; set; }

    /// <summary>Endereço de atendimento presencial, em uma linha.</summary>
    public string? Address { get; set; }

    /// <summary>Teleconsulta só abre paga, isenta ou sem cobrança (spec pagamentos, decisão 5).</summary>
    public bool RequireTelehealthPrepayment { get; set; }

    /// <summary>Access token da conta Mercado Pago da clínica (criptografado; nunca volta na API).</summary>
    public string? MercadoPagoAccessToken { get; set; }

    /// <summary>Chave secreta dos avisos (webhook) do Mercado Pago (criptografada; nunca volta na API).</summary>
    public string? MercadoPagoWebhookSecret { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}