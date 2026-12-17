using System.Net.Http.Json;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using telemed.Application.Teleconsult;

namespace telemed.Infrastructure.Video;

public sealed class LiveKitOptions
{
    public const string Section = "LiveKit";

    /// <summary>Endereço interno do servidor LiveKit, para a API criar e apagar salas (ex.: http://livekit:7880).</summary>
    public string? ApiUrl { get; set; }
    public string? ApiKey { get; set; }

    /// <summary>Segredo compartilhado com o LiveKit (32 caracteres ou mais).</summary>
    public string? ApiSecret { get; set; }
}

/// <summary>
/// Salas no LiveKit próprio. Os tokens são JWT HS256 assinados pela biblioteca oficial, no formato do LiveKit
/// (grant "video"). A sala só existe entre o Iniciar e o Encerrar: o servidor roda com auto_create desligado.
/// </summary>
public sealed class LiveKitRooms(HttpClient http, IOptions<LiveKitOptions> options, TimeProvider clock) : IVideoRooms
{
    /// <summary>Prazo para entrar; a sessão conectada é renovada pelo próprio LiveKit.</summary>
    public static readonly TimeSpan JoinTtl = TimeSpan.FromMinutes(15);

    private readonly LiveKitOptions _o = options.Value;
    private static readonly JsonWebTokenHandler Handler = new();

    public bool Configured =>
        !string.IsNullOrWhiteSpace(_o.ApiUrl) && !string.IsNullOrWhiteSpace(_o.ApiKey) && (_o.ApiSecret?.Length ?? 0) >= 32;

    public string JoinToken(string room, Guid identity, string displayName) => Sign(identity.ToString(), displayName, JoinTtl,
        new Dictionary<string, object>
        {
            ["room"] = room,
            ["roomJoin"] = true,
            ["canPublish"] = true,
            ["canSubscribe"] = true,
            ["canPublishData"] = false
        });

    public Task CreateRoomAsync(string room, CancellationToken ct = default) =>
        CallAsync("CreateRoom", new { name = room, empty_timeout = 600, max_participants = 2 }, ct);

    public async Task DeleteRoomAsync(string room, CancellationToken ct = default)
    {
        try
        {
            await CallAsync("DeleteRoom", new { room }, ct);
        }
        catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // Já não existe (o LiveKit apaga salas vazias depois do empty_timeout).
        }
    }

    private async Task CallAsync(string method, object body, CancellationToken ct)
    {
        if (!Configured) throw new InvalidOperationException("LiveKit não configurado.");
        var token = Sign("telemed-api", null, TimeSpan.FromMinutes(1), new Dictionary<string, object> { ["roomCreate"] = true });
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{_o.ApiUrl!.TrimEnd('/')}/twirp/livekit.RoomService/{method}")
        {
            Content = JsonContent.Create(body)
        };
        req.Headers.Authorization = new("Bearer", token);
        using var res = await http.SendAsync(req, ct);
        res.EnsureSuccessStatusCode();
    }

    private string Sign(string identity, string? name, TimeSpan ttl, Dictionary<string, object> video)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var claims = new Dictionary<string, object> { ["sub"] = identity, ["video"] = video };
        if (name is not null) claims["name"] = name;
        return Handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = _o.ApiKey,
            Claims = claims,
            IssuedAt = now,
            NotBefore = now.AddSeconds(-5),
            Expires = now.Add(ttl),
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_o.ApiSecret!)), SecurityAlgorithms.HmacSha256)
        });
    }
}
