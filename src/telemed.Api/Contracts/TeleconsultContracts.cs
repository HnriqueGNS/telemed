using System.ComponentModel.DataAnnotations;
using telemed.Application.Teleconsult;

namespace telemed.Api.Contracts;

public record EndRoomRequest([Required] string Status);

/// <param name="Token">Token do LiveKit, só quando a pessoa pode entrar na chamada. A sinalização é em /rtc do próprio domínio.</param>
public record RoomResponse(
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
    Guid PatientId)
{
    public static RoomResponse From(RoomInfo r) => new(r.AppointmentId, r.State, AgendaJson.Utc(r.OpensAt), AgendaJson.Utc(r.ClosesAt),
        AgendaJson.Utc(r.StartsAt), r.PatientName, r.DoctorName, r.PatientWaiting, r.Token, r.Status, r.PatientId);
}
