using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using telemed.Application.Email;
using telemed.Domain.Entities;
using telemed.Infrastructure.Email;
using telemed.Infrastructure.Identity;

namespace telemed.Api.Services;

/// <summary>
/// Mensagens de conta (confirmação de e-mail, redefinição de senha e resposta aos pedidos do titular). O texto é genérico de propósito:
/// sem nome da pessoa, da clínica, dado de saúde ou CPF.
/// </summary>
public sealed class AccountEmails(IEmailSender sender, IOptions<EmailOptions> options, ILogger<AccountEmails> logger)
{
    public Task<bool> SendEmailConfirmationAsync(ApplicationUser user, string token, CancellationToken ct = default) =>
        SendAsync(user.Email!, "email-confirmation", "Confirme seu e-mail no Telemed", Link("confirmar-email", user, token), """
            Olá,

            Recebemos um cadastro no Telemed com este e-mail. Para ativar a conta, abra o link abaixo:

            {0}

            O link vale por 24 horas. Se você não fez este cadastro, ignore esta mensagem.
            """, ct);

    public Task<bool> SendPasswordResetAsync(ApplicationUser user, string token, CancellationToken ct = default) =>
        SendAsync(user.Email!, "password-reset", "Redefinição de senha do Telemed", Link("redefinir-senha", user, token), """
            Olá,

            Recebemos um pedido para redefinir a senha da sua conta no Telemed. Para criar uma nova senha, abra o link abaixo:

            {0}

            O link vale por 30 minutos e pode ser usado uma única vez. A verificação em duas etapas continua valendo.
            Se você não fez este pedido, ignore esta mensagem: sua senha atual continua a mesma.
            """, ct);

    /// <summary>
    /// Convite pessoal do paciente cadastrado pela recepção. Sem dados da ficha: só o link para criar a senha.
    /// </summary>
    public Task<bool> SendPatientInviteAsync(ApplicationUser user, string token, CancellationToken ct = default) =>
        SendAsync(user.Email!, "patient-invite", "Seu acesso ao Telemed", Link("convite", user, token), $$"""
            Olá,

            A sua clínica cadastrou você no Telemed. Para criar a sua senha e ler os termos de uso, abra o link abaixo:

            {0}

            O link vale por {{InviteTokenProvider.LifespanDays}} dias e pode ser usado uma única vez. Se você não esperava este convite, ignore esta mensagem.
            """, ct);

    /// <summary>Convite pessoal do médico. Avisa que o 2FA é obrigatório no primeiro acesso.</summary>
    public Task<bool> SendDoctorInviteAsync(ApplicationUser user, string token, CancellationToken ct = default) =>
        SendAsync(user.Email!, "doctor-invite", "Seu acesso de médico ao Telemed", Link("convite", user, token), $$"""
            Olá,

            A sua clínica cadastrou você como médico no Telemed. Para criar a sua senha, abra o link abaixo:

            {0}

            No primeiro acesso, você vai configurar a verificação em duas etapas com um aplicativo autenticador no celular. Ela é obrigatória para quem acessa dados clínicos.

            O link vale por {{InviteTokenProvider.LifespanDays}} dias e pode ser usado uma única vez. Se você não esperava este convite, ignore esta mensagem.
            """, ct);

    /// <summary>Convite do admin da clínica, enviado pelo comando do operador. Avisa do 2FA obrigatório.</summary>
    public Task<bool> SendAdminInviteAsync(ApplicationUser user, string token, CancellationToken ct = default) =>
        SendAsync(user.Email!, "admin-invite", "Seu acesso de administração ao Telemed", Link("convite", user, token), $$"""
            Olá,

            Você foi cadastrado como administrador de uma clínica no Telemed. Para criar a sua senha, abra o link abaixo:

            {0}

            No primeiro acesso, você vai configurar a verificação em duas etapas com um aplicativo autenticador no celular. Ela é obrigatória para a administração.

            O link vale por {{InviteTokenProvider.LifespanDays}} dias e pode ser usado uma única vez. Se você não esperava este convite, ignore esta mensagem.
            """, ct);

    /// <summary>
    /// Consulta marcada ou remarcada pela clínica: pede a confirmação. Só dia, hora e tipo; nunca médico,
    /// especialidade, motivo ou nome da clínica.
    /// </summary>
    public Task<bool> SendAppointmentScheduledAsync(ApplicationUser user, DateTime startsAtUtc, string type, CancellationToken ct = default) =>
        SendAsync(user.Email!, "appointment-scheduled", "Você tem uma consulta marcada no Telemed", ConsultasLink(), $$"""
            Olá,

            A sua clínica marcou {{TypeLabel(type)}} para você em {{When(startsAtUtc)}} (horário de Brasília).

            Para confirmar a presença, remarcar ou cancelar, entre na sua conta:

            {0}
            """, ct);

    /// <summary>Consulta cancelada pela clínica. Sem o motivo do cancelamento.</summary>
    public Task<bool> SendAppointmentCancelledAsync(ApplicationUser user, DateTime startsAtUtc, string type, CancellationToken ct = default) =>
        SendAsync(user.Email!, "appointment-cancelled", "Uma consulta sua foi cancelada no Telemed", ConsultasLink(), $$"""
            Olá,

            A sua clínica cancelou {{TypeLabel(type)}} que estava marcada para {{When(startsAtUtc)}} (horário de Brasília).

            Para marcar outro horário, entre na sua conta ou fale com a clínica:

            {0}
            """, ct);

    /// <summary>Lembrete 24 h antes, com as mesmas restrições de conteúdo.</summary>
    public Task<bool> SendAppointmentReminderAsync(string to, DateTime startsAtUtc, string type, CancellationToken ct = default) =>
        SendAsync(to, "appointment-reminder", "Lembrete da sua consulta no Telemed", ConsultasLink(), $$"""
            Olá,

            Lembrete: você tem {{TypeLabel(type)}} em {{When(startsAtUtc)}} (horário de Brasília).

            Os detalhes estão na sua conta, em Minhas consultas:

            {0}

            Se não puder comparecer, fale com a clínica.
            """, ct);

    /// <summary>Documento novo na conta. Não diz qual (receita, atestado ou exames) nem quem emitiu.</summary>
    public Task<bool> SendDocumentAvailableAsync(string to, CancellationToken ct = default) =>
        SendAsync(to, "document-available", "Você tem um novo documento no Telemed", $"{options.Value.LinkBaseUrl!.TrimEnd('/')}/documentos", """
            Olá,

            A sua clínica emitiu um novo documento para você. Para ver e baixar, entre na sua conta, em Meus documentos:

            {0}

            Por segurança, o documento não vai anexado a este e-mail.
            """, ct);

    private string ConsultasLink() => $"{options.Value.LinkBaseUrl!.TrimEnd('/')}/consultas";

    private static string TypeLabel(string type) => type == AppointmentTypes.Telehealth ? "uma teleconsulta" : "uma consulta presencial";

    private static string When(DateTime startsAtUtc)
    {
        var local = ClinicTime.ToLocal(startsAtUtc);
        return local.ToString("dddd, dd/MM/yyyy 'às' HH:mm", System.Globalization.CultureInfo.GetCultureInfo("pt-BR"));
    }

    /// <summary>
    /// Aviso de que o pedido do titular foi respondido. Nunca leva os dados nem o motivo da recusa:
    /// a pessoa entra na conta para ver (ou, na exclusão, só recebe a confirmação).
    /// </summary>
    public Task<bool> SendDataRequestAnsweredAsync(string to, string type, string status, CancellationToken ct = default)
    {
        var entrar = $"{options.Value.LinkBaseUrl!.TrimEnd('/')}/acesso";
        if (status == DataSubjectRequestStatuses.Refused)
        {
            return SendAsync(to, "data-request-refused", "Resposta ao seu pedido no Telemed", entrar, """
                Olá,

                A clínica respondeu ao seu pedido sobre os seus dados. Para ver a resposta, entre na sua conta,
                em Privacidade e termos:

                {0}
                """, ct);
        }

        if (type == DataSubjectRequestTypes.Copy)
        {
            return SendAsync(to, "data-copy-ready", "Sua cópia dos dados está pronta no Telemed", entrar, $$"""
                Olá,

                Seu pedido de cópia dos dados foi atendido. Para baixar o arquivo, entre na sua conta,
                em Privacidade e termos:

                {0}

                O arquivo fica disponível por {{DataSubjectRequest.ExportAvailableDays}} dias. Por segurança, ele não vai anexado a este e-mail.
                """, ct);
        }

        return SendAsync(to, "account-deleted", "Sua conta no Telemed foi excluída", "", """
            Olá,

            Seu pedido de exclusão foi atendido: a conta foi encerrada e o e-mail, a senha e o telefone foram apagados.
            Os registros de atendimento ficam guardados pelo prazo exigido por lei, com acesso restrito.

            Esta é a última mensagem que você recebe do Telemed neste endereço.
            """, ct);
    }

    /// <summary>Tokens do Identity têm "+" e "/": vão no link em Base64 URL e voltam por DecodeToken.</summary>
    public static string EncodeToken(string token) => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));

    public static string? DecodeToken(string encoded)
    {
        try
        {
            return Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(encoded));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private string Link(string path, ApplicationUser user, string token)
    {
        var baseUrl = options.Value.LinkBaseUrl!.TrimEnd('/');
        return $"{baseUrl}/{path}?u={user.Id}&t={EncodeToken(token)}";
    }

    /// <summary>Devolve false se o envio falhou (já registrado no log); o fluxo HTTP segue, e o comando do operador avisa.</summary>
    private async Task<bool> SendAsync(string to, string kind, string subject, string link, string template, CancellationToken ct)
    {
        try
        {
            await sender.SendAsync(new EmailMessage(to, subject, string.Format(template, link), kind), ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Sem destinatário nem link no log. A pessoa pode pedir o reenvio.
            logger.LogError(ex, "Falha ao enviar o e-mail {Kind}", kind);
            return false;
        }
    }
}
