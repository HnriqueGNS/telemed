using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using telemed.Application.Auditing;
using telemed.Domain.Common;
using telemed.Domain.Entities;
using telemed.Infrastructure.Identity;
using telemed.Infrastructure.Persistence;

namespace telemed.Api.Services;

/// <summary>
/// Comandos de quem opera o servidor, rodados pela própria API em vez de subir o servidor HTTP:
/// <code>
/// dotnet telemed.Api.dll criar-clinica --nome "Clínica X" [--cnpj 00.000.000/0000-00] --admin-nome "Nome Sobrenome" --admin-email admin@exemplo.com.br
/// dotnet telemed.Api.dll convidar-admin --clinica &lt;id&gt; --nome "Nome Sobrenome" --email admin@exemplo.com.br
/// </code>
/// O admin recebe o convite por e-mail, cria a senha e configura o 2FA no primeiro acesso. A saída não mostra
/// o link nem o token: eles só vão por e-mail. Sem endpoint HTTP: criar clínica exige acesso ao servidor.
/// </summary>
public static class OperatorCommands
{
    public const string CreateClinic = "criar-clinica";
    public const string InviteAdmin = "convidar-admin";

    public static bool IsCommand(string[] args) => args.Length > 0 && args[0] is CreateClinic or InviteAdmin;

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, TextWriter output)
    {
        var options = ParseOptions(args.Skip(1).ToArray());
        if (options is null)
        {
            await output.WriteLineAsync("Opções inválidas: use --opcao valor.");
            await output.WriteLineAsync(Usage);
            return 2;
        }

        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        try
        {
            return args[0] == CreateClinic
                ? await CreateClinicAsync(sp, options, output)
                : await InviteAdminAsync(sp, options, output);
        }
        catch (ArgumentException ex)
        {
            await output.WriteLineAsync(ex.Message);
            await output.WriteLineAsync(Usage);
            return 2;
        }
    }

    private const string Usage = """
        Uso:
          criar-clinica --nome "Clínica X" [--cnpj 00.000.000/0000-00] --admin-nome "Nome Sobrenome" --admin-email admin@exemplo.com.br
          convidar-admin --clinica <id da clínica> --nome "Nome Sobrenome" --email admin@exemplo.com.br
        """;

    private static async Task<int> CreateClinicAsync(IServiceProvider sp, Dictionary<string, string> o, TextWriter output)
    {
        var name = Required(o, "nome").Trim();
        if (name.Length is < 3 or > 120)
        {
            throw new ArgumentException("--nome: informe o nome da clínica (3 a 120 caracteres).");
        }

        string? cnpj = null;
        if (o.TryGetValue("cnpj", out var cnpjText) && !string.IsNullOrWhiteSpace(cnpjText))
        {
            cnpj = Cnpj.Normalize(cnpjText);
            if (!Cnpj.IsValid(cnpj))
            {
                throw new ArgumentException("--cnpj: CNPJ inválido.");
            }
        }

        var (adminName, adminEmail) = (AdminName(Required(o, "admin-nome")), AdminEmail(Required(o, "admin-email")));

        var db = sp.GetRequiredService<AppDbContext>();
        var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
        if (await users.FindByEmailAsync(adminEmail) is not null)
        {
            await output.WriteLineAsync("Este e-mail já tem uma conta no Telemed. Use outro e-mail para o admin.");
            return 1;
        }

        var clinic = new Clinic { Id = Guid.CreateVersion7(), Name = name, Cnpj = cnpj };
        ApplicationUser admin;
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            db.Clinics.Add(clinic);
            await db.SaveChangesAsync();

            admin = new ApplicationUser { UserName = adminEmail, Email = adminEmail, FullName = adminName, ClinicId = clinic.Id };
            var created = await users.CreateAsync(admin);
            if (!created.Succeeded)
            {
                await output.WriteLineAsync("Não foi possível criar a conta do admin: " + string.Join(" ", created.Errors.Select(e => e.Description)));
                return 1;
            }

            await users.AddToRoleAsync(admin, Roles.Admin);
            using (db.UseClinicScope(clinic.Id))
            {
                sp.GetRequiredService<IAuditLog>().Record(AuditActions.ClinicCreated, nameof(Clinic), clinic.Id, "operador");
                await db.SaveChangesAsync();
            }

            await tx.CommitAsync();
        }

        await output.WriteLineAsync($"Clínica criada: {clinic.Id}");
        if (!await SendInviteAsync(sp, db, admin, clinic.Id))
        {
            await output.WriteLineAsync(EmailFailed);
            return 1;
        }

        await output.WriteLineAsync("Convite enviado ao admin por e-mail. O link vale 7 dias; para reenviar, use convidar-admin.");
        return 0;
    }

    /// <summary>Convida um novo admin para a clínica ou reenvia o convite a um admin que ainda não criou a senha.</summary>
    private static async Task<int> InviteAdminAsync(IServiceProvider sp, Dictionary<string, string> o, TextWriter output)
    {
        if (!Guid.TryParse(Required(o, "clinica"), out var clinicId))
        {
            throw new ArgumentException("--clinica: informe o id da clínica.");
        }

        var email = AdminEmail(Required(o, "email"));
        var db = sp.GetRequiredService<AppDbContext>();
        var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
        if (!await db.Clinics.AnyAsync(c => c.Id == clinicId))
        {
            await output.WriteLineAsync("Clínica não encontrada.");
            return 1;
        }

        var admin = await users.FindByEmailAsync(email);
        if (admin is not null)
        {
            // Reenvio: só para um admin desta clínica que ainda não criou a senha.
            if (admin.ClinicId != clinicId || !admin.IsActive || admin.PasswordHash is not null || !await users.IsInRoleAsync(admin, Roles.Admin))
            {
                await output.WriteLineAsync("Este e-mail já tem uma conta ativa ou de outro perfil. Use outro e-mail.");
                return 1;
            }
        }
        else
        {
            admin = new ApplicationUser { UserName = email, Email = email, FullName = AdminName(Required(o, "nome")), ClinicId = clinicId };
            await using var tx = await db.Database.BeginTransactionAsync();
            var created = await users.CreateAsync(admin);
            if (!created.Succeeded)
            {
                await output.WriteLineAsync("Não foi possível criar a conta do admin: " + string.Join(" ", created.Errors.Select(e => e.Description)));
                return 1;
            }

            await users.AddToRoleAsync(admin, Roles.Admin);
            await tx.CommitAsync();
        }

        if (!await SendInviteAsync(sp, db, admin, clinicId))
        {
            await output.WriteLineAsync(EmailFailed);
            return 1;
        }

        await output.WriteLineAsync("Convite enviado ao admin por e-mail. O link vale 7 dias.");
        return 0;
    }

    private const string EmailFailed =
        "O e-mail do convite NÃO foi enviado (veja o erro acima). Confira a configuração do SMTP e reenvie com convidar-admin.";

    private static async Task<bool> SendInviteAsync(IServiceProvider sp, AppDbContext db, ApplicationUser admin, Guid clinicId)
    {
        var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
        var token = await users.GenerateUserTokenAsync(admin, InviteTokenProvider.ProviderName, InviteTokenProvider.Purpose);
        if (!await sp.GetRequiredService<AccountEmails>().SendAdminInviteAsync(admin, token))
        {
            return false;
        }

        using (db.UseClinicScope(clinicId))
        {
            sp.GetRequiredService<IAuditLog>().Record(AuditActions.InviteSent, "User", admin.Id, "operador");
            await db.SaveChangesAsync();
        }

        return true;
    }

    private static string AdminName(string value)
    {
        var name = string.Join(' ', value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (name.Length is < 3 or > 150 || !name.Contains(' '))
        {
            throw new ArgumentException("Nome do admin: informe nome e sobrenome.");
        }

        return name;
    }

    private static string AdminEmail(string value)
    {
        var email = value.Trim();
        if (email.Length > 254 || !System.Net.Mail.MailAddress.TryCreate(email, out var parsed) || parsed.Address != email)
        {
            throw new ArgumentException("E-mail do admin inválido.");
        }

        return email;
    }

    private static string Required(Dictionary<string, string> o, string key) =>
        o.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : throw new ArgumentException($"Falta --{key}.");

    private static Dictionary<string, string>? ParseOptions(string[] args)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i += 2)
        {
            if (!args[i].StartsWith("--") || i + 1 >= args.Length || result.ContainsKey(args[i][2..]))
            {
                return null;
            }

            result[args[i][2..]] = args[i + 1];
        }

        return result;
    }
}
