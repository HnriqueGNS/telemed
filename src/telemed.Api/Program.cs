using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Serilog;
using telemed.Api.Configuration;
using telemed.Api.Services;
using telemed.Application.Abstractions;
using telemed.Application.Agenda;
using telemed.Application.Auditing;
using telemed.Application.Consents;
using telemed.Application.Clinics;
using telemed.Application.Doctors;
using telemed.Application.Patients;
using telemed.Application.Privacy;
using telemed.Domain.Entities;
using telemed.Infrastructure.Agenda;
using telemed.Infrastructure.Auditing;
using telemed.Infrastructure.Consents;
using telemed.Infrastructure.Email;
using telemed.Infrastructure.Video;
using telemed.Application.Teleconsult;
using telemed.Application.ClinicalRecords;
using telemed.Infrastructure.ClinicalRecords;
using telemed.Application.Documents;
using telemed.Infrastructure.Documents;
using telemed.Infrastructure.Identity;
using telemed.Infrastructure.Clinics;
using telemed.Infrastructure.Doctors;
using telemed.Infrastructure.Patients;
using telemed.Infrastructure.Payments;
using telemed.Infrastructure.Persistence;
using telemed.Infrastructure.Privacy;
using telemed.Infrastructure.Security;

// Comando do operador (criar-clinica, convidar-admin): as opções dele não viram configuração do host.
var command = OperatorCommands.IsCommand(args) ? args : null;
var builder = WebApplication.CreateBuilder(command is null ? args : []);

builder.Host.UseSerilog((ctx, cfg) => cfg
    .ReadFrom.Configuration(ctx.Configuration)
    .WriteTo.Console());

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, CurrentUser>();

builder.Services.Configure<EncryptionOptions>(
    builder.Configuration.GetSection(EncryptionOptions.Section));

builder.Services.AddSingleton<IFieldEncryptor, AesGcmFieldEncryptor>();

builder.Services.AddDbContext<AppDbContext>(o =>
    o.UseNpgsql(builder.Configuration.GetConnectionString("Default")));

builder.Services.AddScoped<IUserConfirmation<ApplicationUser>, PatientEmailConfirmation>();
builder.Services.AddTelemedEmail(builder.Configuration, builder.Environment);
builder.Services.AddScoped<AccountEmails>();

builder.Services.AddScoped<IAuditLog, AuditLog>();
builder.Services.AddScoped<IConsentService, ConsentService>();
builder.Services.AddScoped<IDataSubjectRequestService, DataSubjectRequestService>();
builder.Services.AddScoped<IPatientService, PatientService>();
builder.Services.AddScoped<IDoctorService, DoctorService>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<IScheduleService, ScheduleService>();
builder.Services.AddScoped<IAppointmentService, AppointmentService>();
builder.Services.Configure<LiveKitOptions>(builder.Configuration.GetSection(LiveKitOptions.Section));
builder.Services.AddHttpClient<IVideoRooms, LiveKitRooms>(c => c.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddScoped<ITeleconsultService, TeleconsultService>();
builder.Services.AddScoped<IClinicalRecordService, ClinicalRecordService>();
builder.Services.AddTelemedSignature(builder.Configuration, builder.Environment);
builder.Services.AddScoped<IMedicalDocumentService, MedicalDocumentService>();
builder.Services.AddTelemedPayments(builder.Configuration, builder.Environment);
builder.Services.AddSingleton<AppointmentReminderService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<AppointmentReminderService>());
builder.Services.AddScoped<IClinicService, ClinicService>();

// Chaves do cookie de sessão no banco, cifradas com a chave dos campos sensíveis: sobrevivem a reinícios
// e a novos containers, e valem para todas as instâncias da API.
builder.Services.AddDataProtection()
    .SetApplicationName("telemed")
    .PersistKeysToDbContext<AppDbContext>();
builder.Services.AddOptions<KeyManagementOptions>()
    .Configure<IFieldEncryptor>((o, encryptor) => o.XmlEncryptor = new FieldEncryptorXmlEncryptor(encryptor));

builder.Services
    .AddIdentity<ApplicationUser, IdentityRole<Guid>>(o =>
    {
        o.Password.RequiredLength = 10;
        o.Lockout.MaxFailedAccessAttempts = 5;
        o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        o.User.RequireUniqueEmail = true;
        // A regra de quem precisa confirmar o e-mail (só o paciente) fica em PatientEmailConfirmation.
        o.SignIn.RequireConfirmedAccount = true;
        o.Tokens.PasswordResetTokenProvider = PasswordResetTokenProvider.ProviderName;
    })
    .AddEntityFrameworkStores<AppDbContext>()
    .AddDefaultTokenProviders()
    .AddTokenProvider<SingleUseAuthenticatorTokenProvider>(TokenOptions.DefaultAuthenticatorProvider)
    .AddTokenProvider<PasswordResetTokenProvider>(PasswordResetTokenProvider.ProviderName)
    .AddTokenProvider<InviteTokenProvider>(InviteTokenProvider.ProviderName)
    .AddSignInManager<AppSignInManager>()
    .AddClaimsPrincipalFactory<AppClaimsPrincipalFactory>();

// Revalida o cookie contra o banco a cada minuto: usuário desativado ou com security stamp
// alterado perde a sessão em até 1 minuto (o padrão do Identity é 30 minutos).
builder.Services.Configure<SecurityStampValidatorOptions>(o =>
    o.ValidationInterval = TimeSpan.FromMinutes(1));

builder.Services.ConfigureApplicationCookie(o =>
{
    o.Cookie.Name = "telemed.auth";
    o.Cookie.HttpOnly = true;
    o.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;
    // Lax, não Strict: a volta do certificador (signature/callback) começa no site dele e precisa chegar com a sessão.
    // POST, PUT e DELETE vindos de outro site continuam sem cookie.
    o.Cookie.SameSite = SameSiteMode.Lax;
    o.ExpireTimeSpan = TimeSpan.FromMinutes(30);
    o.SlidingExpiration = true;
    o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
    o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
});

builder.Services.AddTelemedForwardedHeaders();
builder.Services.AddTelemedRateLimiting();
builder.Services.AddTelemedCors();

builder.Services.AddAuthorization(o => o.AddPolicy(SecurityPolicies.ClinicalAccess, p => p
    .RequireAuthenticatedUser()
    .RequireAssertion(ctx =>
        !SecurityPolicies.TwoFactorRoles.Any(ctx.User.IsInRole)
        || ctx.User.HasClaim("two_factor", "true"))));

builder.Services.AddHealthChecks()
    .AddDbContextCheck<AppDbContext>("database");

builder.Services.AddControllers();
builder.Services.AddOpenApi();

var app = builder.Build();

// Falha na subida se as chaves de criptografia não estiverem configuradas.
app.Services.GetRequiredService<IFieldEncryptor>();
// Idem para o envio de e-mail (provedor e endereço dos links).
app.Services.GetRequiredService<telemed.Application.Email.IEmailSender>();
// Idem para a assinatura dos documentos com o PSC incompleto (sem PSC, a emissão só fica indisponível).
using (var signatureScope = app.Services.CreateScope())
{
    signatureScope.ServiceProvider.GetRequiredService<IDocumentSigner>();
}

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

    // Para containers: aplica as migrations pendentes ao subir. Desligado por padrão.
    if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
    {
        await db.Database.MigrateAsync();
    }

    var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
    foreach (var role in Roles.All)
        if (!await roleManager.RoleExistsAsync(role))
            await roleManager.CreateAsync(new IdentityRole<Guid>(role));

    if (app.Environment.IsDevelopment())
    {
        var demoId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        if (!await db.Clinics.AnyAsync(c => c.Id == demoId))
        {
            db.Clinics.Add(new Clinic { Id = demoId, Name = "Clínica Demo" });
            await db.SaveChangesAsync();
        }

        // Sem termos publicados não há cadastro de paciente: a clínica demo ganha um texto de exemplo.
        using (db.UseClinicScope(demoId))
        {
            if (!await db.TermsVersions.AnyAsync())
            {
                db.TermsVersions.Add(new TermsVersion
                {
                    Version = "1.0",
                    Content = "Texto de exemplo para desenvolvimento. Substitua pelos Termos de Uso e pela Política de Privacidade aprovados pela clínica."
                });
                await db.SaveChangesAsync();
            }
        }
    }
}

if (command is not null)
{
    Environment.ExitCode = await OperatorCommands.RunAsync(app.Services, command, Console.Out);
    return;
}

// Primeiro de tudo: o IP e o esquema reais do cliente valem para o restante do pipeline.
app.UseForwardedHeaders();
app.UseSecurityHeaders();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}
else
{
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.UseCors();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

// Responde 503 se o banco não estiver acessível; não expõe detalhes do erro.
app.MapHealthChecks("/health", new HealthCheckOptions
{
    ResponseWriter = (ctx, report) => ctx.Response.WriteAsJsonAsync(
        new { status = report.Status == HealthStatus.Healthy ? "ok" : "unhealthy" })
});

app.Run();

// Para o WebApplicationFactory dos testes de integração.
public partial class Program;
