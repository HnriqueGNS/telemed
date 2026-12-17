using System.Collections.Concurrent;
using telemed.Application.Teleconsult;

namespace telemed.Api.Tests;

/// <summary>Registra as salas criadas e apagadas; o token é um texto que diz a sala e a pessoa.</summary>
public sealed class SalasDeVideoFalsas : IVideoRooms
{
    public bool Configured { get; set; } = true;
    public ConcurrentBag<string> Criadas { get; } = [];
    public ConcurrentBag<string> Apagadas { get; } = [];

    public Task CreateRoomAsync(string room, CancellationToken ct = default)
    {
        Criadas.Add(room);
        return Task.CompletedTask;
    }

    public Task DeleteRoomAsync(string room, CancellationToken ct = default)
    {
        Apagadas.Add(room);
        return Task.CompletedTask;
    }

    public string JoinToken(string room, Guid identity, string displayName) => $"token:{room}:{identity}";
}
