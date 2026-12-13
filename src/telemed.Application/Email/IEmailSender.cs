namespace telemed.Application.Email;

/// <summary>
/// Envio de e-mail transacional. As mensagens nunca levam dado de saúde, motivo de consulta, CPF
/// nem o nome da clínica (que pode revelar a especialidade).
/// </summary>
public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken ct = default);
}

/// <param name="Kind">Tipo da mensagem para logs (ex.: "email-confirmation"); nunca o conteúdo.</param>
public sealed record EmailMessage(string To, string Subject, string TextBody, string Kind);
