using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using telemed.Application.Abstractions;
using telemed.Application.Email;
using telemed.Application.Teleconsult;
using telemed.Infrastructure.Persistence;
using telemed.Infrastructure.Security;

namespace telemed.Api.Tests;

/// <summary>
/// Sobe a API real (Program.cs) em memória, com SQLite no lugar do PostgreSQL, ambiente "Testing"
/// (o mesmo pipeline de produção: HSTS, HTTPS e cookie Secure) e host https://api.telemed.test.
/// </summary>
public sealed class TelemedApiFactory : WebApplicationFactory<Program>
{
    public const string Host = "https://api.telemed.test";
    public const string FrontOrigin = "https://app.telemed.test";

    // O modelo do EF é cacheado por tipo de DbContext junto com o conversor de criptografia:
    // todas as instâncias da API nos testes precisam usar as mesmas chaves.
    private static readonly string EncryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private static readonly string HmacKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private readonly SqliteConnection _connection;
    private readonly bool _ownsConnection;
    private readonly Dictionary<string, string?> _settings;

    /// <summary>Simula o IP de quem abre a conexão (o cliente ou o proxy).</summary>
    public IPAddress? RemoteIp { get; init; }

    public SqliteConnection Connection => _connection;

    /// <summary>E-mails "enviados" pela API, no lugar do provedor de arquivo.</summary>
    public CaixaDeEmails Emails { get; } = new();

    /// <summary>Servidor de vídeo falso, no lugar do LiveKit.</summary>
    public SalasDeVideoFalsas Rooms { get; } = new();

    /// <summary>Troca de serviços própria de um teste (por exemplo, um gateway de pagamento falso).</summary>
    public Action<IServiceCollection>? ExtraServices { get; init; }

    public TelemedApiFactory(Dictionary<string, string?>? settings = null, SqliteConnection? sharedConnection = null)
    {
        _settings = new Dictionary<string, string?>
        {
            ["Encryption:Key"] = EncryptionKey,
            ["Encryption:HmacKey"] = HmacKey,
            ["ConnectionStrings:Default"] = "Host=nao-usado",
            ["RateLimiting:Auth:PermitLimit"] = "1000",
            ["Cors:AllowedOrigins:0"] = FrontOrigin,
            ["https_port"] = "443",
            ["Email:Provider"] = "File",
            ["Email:LinkBaseUrl"] = FrontOrigin,
            // O lembrete roda por chamada direta nos testes (AppointmentReminderService.RunOnceAsync).
            ["Reminders:Enabled"] = "false"
        };
        foreach (var (key, value) in settings ?? [])
        {
            _settings[key] = value;
        }

        _ownsConnection = sharedConnection is null;
        _connection = sharedConnection ?? new SqliteConnection("DataSource=:memory:");
        if (_connection.State != System.Data.ConnectionState.Open)
        {
            _connection.Open();
        }

        // O Program.cs usa o banco ao subir (perfis): o schema precisa existir antes do host.
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;
        using var db = new AppDbContext(options, new SemUsuario(), CreateEncryptor());
        db.Database.EnsureCreated();
    }

    public static IFieldEncryptor CreateEncryptor() =>
        new AesGcmFieldEncryptor(Options.Create(new EncryptionOptions { Key = EncryptionKey, HmacKey = HmacKey }));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        foreach (var (key, value) in _settings)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services =>
        {
            var npgsql = services.Where(d =>
                d.ServiceType == typeof(DbContextOptions<AppDbContext>) ||
                d.ServiceType == typeof(DbContextOptions) ||
                d.ServiceType == typeof(IDbContextOptionsConfiguration<AppDbContext>)).ToList();
            foreach (var descriptor in npgsql)
            {
                services.Remove(descriptor);
            }
            services.AddDbContext<AppDbContext>(o => o.UseSqlite(_connection));

            services.RemoveAll<IEmailSender>();
            services.AddSingleton<IEmailSender>(Emails);

            services.RemoveAll<IVideoRooms>();
            services.AddSingleton<IVideoRooms>(Rooms);

            if (RemoteIp is not null)
            {
                services.AddSingleton<IStartupFilter>(new RemoteIpStartupFilter(RemoteIp));
            }

            ExtraServices?.Invoke(services);
        });
    }

    public HttpClient CreateApiClient(string baseAddress = Host, bool handleCookies = true) =>
        CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri(baseAddress),
            AllowAutoRedirect = false,
            HandleCookies = handleCookies
        });

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && _ownsConnection)
        {
            _connection.Dispose();
        }
    }

    private sealed class SemUsuario : ICurrentUser
    {
        public Guid? UserId => null;
        public Guid? ClinicId => null;
        public string? IpAddress => null;
    }

    private sealed class RemoteIpStartupFilter(IPAddress ip) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((HttpContext ctx, Func<Task> nextMiddleware) =>
            {
                ctx.Connection.RemoteIpAddress = ip;
                return nextMiddleware();
            });
            next(app);
        };
    }
}

/// <summary>Guarda as mensagens em memória para os testes lerem o link.</summary>
public sealed class CaixaDeEmails : IEmailSender
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<EmailMessage> _mensagens = new();

    public IReadOnlyList<EmailMessage> Todas => _mensagens.ToList();

    public IReadOnlyList<EmailMessage> Para(string email) =>
        _mensagens.Where(m => string.Equals(m.To, email, StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>Simula o provedor fora do ar: o envio lança exceção.</summary>
    public bool Falhar { get; set; }

    public Task SendAsync(EmailMessage message, CancellationToken ct = default)
    {
        if (Falhar) throw new IOException("Provedor de e-mail indisponível (teste).");
        _mensagens.Enqueue(message);
        return Task.CompletedTask;
    }
}
