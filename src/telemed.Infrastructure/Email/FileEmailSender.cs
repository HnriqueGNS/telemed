using System.Text;
using Microsoft.Extensions.Logging;
using telemed.Application.Email;

namespace telemed.Infrastructure.Email;

/// <summary>
/// Provedor de teste: grava cada mensagem em um arquivo .txt. O log registra só o tipo e o nome do arquivo,
/// nunca o destinatário nem o link.
/// </summary>
public sealed class FileEmailSender(string directory, ILogger<FileEmailSender> logger) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken ct = default)
    {
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{message.Kind}-{Guid.NewGuid():N}.txt");
        var content = new StringBuilder()
            .AppendLine($"Para: {message.To}")
            .AppendLine($"Assunto: {message.Subject}")
            .AppendLine()
            .AppendLine(message.TextBody)
            .ToString();
        await File.WriteAllTextAsync(file, content, ct);
        logger.LogInformation("E-mail de teste ({Kind}) gravado em {File}", message.Kind, Path.GetFileName(file));
    }
}
