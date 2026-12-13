namespace telemed.Infrastructure.Email;

public sealed class EmailOptions
{
    public const string Section = "Email";

    /// <summary>
    /// Provedor de envio. Hoje só existe "File" (grava cada mensagem em um arquivo, para desenvolvimento).
    /// Fora de Development a configuração é obrigatória: a API não sobe sem ela.
    /// </summary>
    public string? Provider { get; set; }

    /// <summary>Pasta do provedor "File". Padrão: pasta temporária do sistema, em telemed-emails.</summary>
    public string? PickupDirectory { get; set; }

    /// <summary>Endereço do front-end usado nos links dos e-mails (ex.: https://app.exemplo.com.br).</summary>
    public string? LinkBaseUrl { get; set; }
}
