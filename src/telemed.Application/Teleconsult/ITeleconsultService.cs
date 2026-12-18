namespace telemed.Application.Teleconsult;

/// <summary>Sala da teleconsulta (spec teleconsulta). Sem gravação; o médico admite e encerra.</summary>
public interface ITeleconsultService
{
    /// <summary>Situação da sala para o médico da consulta (null se a consulta não for dele).</summary>
    Task<RoomResult> GetForDoctorAsync(Guid appointmentId, CancellationToken ct = default);

    /// <summary>Cria a sala, se ainda não existir, e devolve o token do médico.</summary>
    Task<RoomResult> StartAsync(Guid appointmentId, CancellationToken ct = default);

    /// <summary>Fecha a sala e grava o desfecho (completed ou no_show).</summary>
    Task<RoomResult> EndAsync(Guid appointmentId, string status, CancellationToken ct = default);

    /// <summary>Paciente entra ou continua na sala de espera; recebe o token quando o médico já iniciou.</summary>
    Task<RoomResult> PatientWaitAsync(Guid appointmentId, CancellationToken ct = default);
}

/// <summary>Servidor de vídeo (LiveKit). As salas só existem entre o Iniciar e o Encerrar do médico.</summary>
public interface IVideoRooms
{
    bool Configured { get; }
    Task CreateRoomAsync(string room, CancellationToken ct = default);
    Task DeleteRoomAsync(string room, CancellationToken ct = default);
    string JoinToken(string room, Guid identity, string displayName);
}

public static class RoomStates
{
    public const string NotOpen = "not_open";
    public const string Waiting = "waiting";
    public const string InCall = "in_call";
    public const string Ended = "ended";

    /// <summary>Passou da janela sem ser encerrada: o desfecho ainda pode ser registrado.</summary>
    public const string Closed = "closed";
}

public enum RoomError
{
    None,
    NotFound,
    NotTelehealth,
    NotActive,
    OutsideWindow,
    ConsentRequired,
    NotStarted,
    TooEarly,
    InvalidOutcome,
    Unavailable,
    Conflict,
    /// <summary>A clínica exige o pagamento antes da teleconsulta e a cobrança está a pagar (spec pagamentos).</summary>
    PaymentRequired
}

/// <param name="Token">Só quando a pessoa pode entrar na chamada.</param>
/// <param name="PatientWaiting">Para o médico: o paciente está na sala de espera agora.</param>
public sealed record RoomInfo(
    Guid AppointmentId,
    string State,
    DateTime OpensAt,
    DateTime ClosesAt,
    DateTime StartsAt,
    string PatientName,
    string DoctorName,
    bool PatientWaiting,
    string? Token,
    string Status,
    Guid PatientId);

public sealed record RoomResult(RoomError Error, RoomInfo? Room = null)
{
    public bool Ok => Error == RoomError.None;
}
