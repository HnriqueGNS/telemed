using Microsoft.EntityFrameworkCore;
using telemed.Application.Auditing;
using telemed.Domain.Entities;
using telemed.Infrastructure.Persistence;

namespace telemed.Api.Services;

/// <summary>
/// Lembrete por e-mail 24 h antes da consulta (spec agenda). Roda sem usuário logado: lê entre clínicas com
/// IgnoreQueryFilters e abre o escopo da clínica de cada consulta para auditar. Cada lembrete é reservado com um
/// UPDATE condicional, então sai uma vez só, mesmo com mais de uma instância da API.
/// </summary>
public sealed class AppointmentReminderService(IServiceScopeFactory scopes, TimeProvider clock, IConfiguration config, ILogger<AppointmentReminderService> logger)
    : BackgroundService
{
    public static readonly TimeSpan Lead = TimeSpan.FromHours(24);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue("Reminders:Enabled", true)) return;

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(30, config.GetValue("Reminders:IntervalSeconds", 300))));
        do
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Falha na rodada de lembretes de consulta");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Uma rodada: devolve quantos lembretes saíram.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var emails = scope.ServiceProvider.GetRequiredService<AccountEmails>();
        var audit = scope.ServiceProvider.GetRequiredService<IAuditLog>();

        var now = clock.GetUtcNow().UtcDateTime;
        var limit = now + Lead;
        var due = await db.Appointments.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.ReminderSentAt == null
                        && (a.Status == AppointmentStatuses.AwaitingConfirmation || a.Status == AppointmentStatuses.Confirmed)
                        && a.StartsAt > now && a.StartsAt <= limit)
            .Select(a => new { a.Id, a.ClinicId, a.PatientId, a.StartsAt, a.Type, a.CreatedAt, a.UpdatedAt })
            .ToListAsync(ct);

        var sent = 0;
        // Marcada (ou remarcada) já dentro das 24 h: o paciente acabou de ver o horário, não precisa de lembrete.
        foreach (var a in due.Where(a => a.StartsAt - a.UpdatedAt > Lead && a.StartsAt - a.CreatedAt > Lead))
        {
            var claimed = await db.Appointments.IgnoreQueryFilters()
                .Where(x => x.Id == a.Id && x.ReminderSentAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.ReminderSentAt, now), ct);
            if (claimed == 0) continue;

            var email = await (from p in db.Patients.IgnoreQueryFilters()
                               join u in db.Users on p.UserId equals u.Id
                               where p.Id == a.PatientId && u.IsActive && u.EmailConfirmed && u.PasswordHash != null
                               select u.Email).FirstOrDefaultAsync(ct);
            if (email is null) continue;

            if (!await emails.SendAppointmentReminderAsync(email, a.StartsAt, a.Type, ct))
            {
                // Falhou o envio: libera para a próxima rodada.
                await db.Appointments.IgnoreQueryFilters().Where(x => x.Id == a.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.ReminderSentAt, (DateTime?)null), ct);
                continue;
            }

            using (db.UseClinicScope(a.ClinicId))
            {
                audit.Record(AuditActions.AppointmentReminderSent, nameof(Appointment), a.Id);
                await db.SaveChangesAsync(ct);
            }

            sent++;
        }

        if (sent > 0) logger.LogInformation("{Count} lembrete(s) de consulta enviado(s)", sent);
        return sent;
    }
}
