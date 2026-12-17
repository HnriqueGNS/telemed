using telemed.Domain.Common;

namespace telemed.Domain.Entities;

/// <summary>Consulta. Horários em UTC. Sem campo livre: o motivo e o motivo do cancelamento vêm de listas fixas.</summary>
public class Appointment : ITenantEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ClinicId { get; set; }
    public Guid PatientId { get; set; }
    public Guid DoctorId { get; set; }
    public DateTime StartsAt { get; set; }
    public DateTime EndsAt { get; set; }
    public string Type { get; set; } = default!;
    public string Reason { get; set; } = default!;

    /// <summary>Token de concorrência: duas ações ao mesmo tempo na mesma consulta, só a primeira grava.</summary>
    public string Status { get; set; } = default!;
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public string? CancelReason { get; set; }
    public DateTime? CancelledAt { get; set; }
    public DateTime? ReminderSentAt { get; set; }

    /// <summary>Teleconsulta: último aviso da tela do paciente na sala de espera.</summary>
    public DateTime? PatientWaitingAt { get; set; }

    /// <summary>Teleconsulta: quando o médico iniciou a chamada (a sala de vídeo passa a existir).</summary>
    public DateTime? CallStartedAt { get; set; }

    /// <summary>Teleconsulta: quando o médico encerrou (a sala de vídeo é apagada).</summary>
    public DateTime? CallEndedAt { get; set; }

    public bool IsActive => Status is AppointmentStatuses.AwaitingConfirmation or AppointmentStatuses.Confirmed;
}

public static class AppointmentStatuses
{
    public const string AwaitingConfirmation = "awaiting_confirmation";
    public const string Confirmed = "confirmed";
    public const string Completed = "completed";
    public const string NoShow = "no_show";
    public const string Cancelled = "cancelled";
}

public static class AppointmentTypes
{
    public const string Telehealth = "telehealth";
    public const string InPerson = "in_person";
    public static readonly string[] All = [Telehealth, InPerson];
}

public static class AppointmentReasons
{
    public const string FirstVisit = "first_visit";
    public const string FollowUp = "follow_up";
    public static readonly string[] All = [FirstVisit, FollowUp];
}

/// <summary>Motivos de cancelamento (lista fixa, sem texto livre).</summary>
public static class CancelReasons
{
    public static readonly string[] All = ["schedule_conflict", "feeling_better", "will_reschedule", "clinic_request", "doctor_unavailable", "other"];
}
