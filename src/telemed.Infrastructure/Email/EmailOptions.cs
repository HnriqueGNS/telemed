namespace telemed.Infrastructure.Email;

public sealed class EmailOptions
{
    public const string Section = "Email";

    /// <summary>
    /// Provedor de envio: "Smtp" (produção, configurado em Email:Smtp) ou "File" (grava cada mensagem em um
    /// arquivo, para desenvolvimento). Fora de Development a configuração é obrigatória: a API não sobe sem ela.
    /// </summary>
    public string? Provider { get; set; }

    /// <summary>Pasta do provedor "File". Padrão: pasta temporária do sistema, em telemed-emails.</summary>
    public string? PickupDirectory { get; set; }

    /// <summary>Endereço do front-end usado nos links dos e-mails (ex.: https://app.exemplo.com.br).</summary>
    public string? LinkBaseUrl { get; set; }

    public SmtpOptions Smtp { get; set; } = new();
}

public enum SmtpSecurity
{
    /// <summary>Conecta sem TLS e exige STARTTLS (porta 587). Padrão.</summary>
    StartTls,

    /// <summary>TLS desde a conexão (porta 465).</summary>
    SslOnConnect,

    /// <summary>Sem TLS. Só aceito em Development, para um servidor de teste local.</summary>
    None
}

public sealed class SmtpOptions
{
    public string? Host { get; set; }
    public int Port { get; set; } = 587;
    public SmtpSecurity Security { get; set; } = SmtpSecurity.StartTls;
    public string? Username { get; set; }

    /// <summary>Segredo: só por variável de ambiente ou user-secrets, nunca no appsettings versionado.</summary>
    public string? Password { get; set; }

    /// <summary>Remetente (ex.: nao-responda@seudominio.com.br). O domínio precisa de SPF, DKIM e DMARC.</summary>
    public string? FromAddress { get; set; }

    public string FromName { get; set; } = "Telemed";
}
