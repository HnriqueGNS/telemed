using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using telemed.Application.Abstractions;
using telemed.Application.Auditing;
using telemed.Application.Doctors;
using telemed.Domain.Common;
using telemed.Domain.Entities;
using telemed.Infrastructure.Identity;
using telemed.Infrastructure.Persistence;

namespace telemed.Infrastructure.Doctors;

public sealed class DoctorService(
    AppDbContext db,
    UserManager<ApplicationUser> users,
    IAuditLog audit,
    ICurrentUser currentUser) : IDoctorService
{
    /// <summary>Teto da lista: uma clínica com mais médicos que isso precisa de busca, que ainda não existe.</summary>
    public const int MaxResults = 500;

    private sealed record Account(Guid Id, string? Email, bool IsActive, bool HasPassword, bool TwoFactorEnabled);

    public async Task<IReadOnlyList<DoctorDetail>> ListAsync(CancellationToken ct = default)
    {
        var doctors = await db.Doctors.OrderBy(d => d.FullName).Take(MaxResults).ToListAsync(ct);
        var accounts = await AccountsAsync(doctors.Select(d => d.UserId).ToList(), ct);
        return doctors.Select(d => Detail(d, accounts.GetValueOrDefault(d.UserId))).ToList();
    }

    public async Task<DoctorDetail?> GetAsync(Guid doctorId, CancellationToken ct = default)
    {
        var doctor = await db.Doctors.FirstOrDefaultAsync(d => d.Id == doctorId, ct);
        if (doctor is null)
        {
            return null;
        }

        var accounts = await AccountsAsync([doctor.UserId], ct);
        return Detail(doctor, accounts.GetValueOrDefault(doctor.UserId));
    }

    public async Task<CreateDoctorResult> CreateAsync(DoctorData data, string email, CancellationToken ct = default)
    {
        if (currentUser.ClinicId is not { } clinicId)
        {
            throw new InvalidOperationException("Cadastro de médico sem clínica no contexto.");
        }

        var check = Validate(data, out var clean);
        if (check != DoctorCheck.Ok)
        {
            return new(check);
        }

        if (await CrmInUseAsync(clean, null, ct))
        {
            return new(DoctorCheck.DuplicateCrm);
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // Conta sem senha: o médico cria a senha pelo convite e configura o 2FA no primeiro acesso.
        var user = new ApplicationUser
        {
            UserName = email.Trim(),
            Email = email.Trim(),
            FullName = clean.FullName,
            ClinicId = clinicId
        };
        var created = await users.CreateAsync(user);
        if (!created.Succeeded)
        {
            return new(DoctorCheck.Ok, EmailError: created.Errors.Any(e => e.Code is "DuplicateEmail" or "DuplicateUserName")
                ? "Este e-mail já tem uma conta no Telemed."
                : "Informe um e-mail válido.");
        }

        await users.AddToRoleAsync(user, Roles.Doctor);

        var doctor = new Doctor
        {
            UserId = user.Id,
            FullName = clean.FullName,
            Crm = clean.Crm,
            CrmState = clean.CrmState,
            Specialty = clean.Specialty
        };
        db.Doctors.Add(doctor);
        audit.Record(AuditActions.DoctorCreated, nameof(Doctor), doctor.Id);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Dois cadastros simultâneos do mesmo CRM/UF: o índice único segura o segundo.
            return new(DoctorCheck.DuplicateCrm);
        }

        await tx.CommitAsync(ct);
        return new(DoctorCheck.Ok, doctor.Id, user.Id);
    }

    public async Task<UpdateDoctorResult> UpdateAsync(Guid doctorId, DoctorData data, string? email, CancellationToken ct = default)
    {
        var doctor = await db.Doctors.FirstOrDefaultAsync(d => d.Id == doctorId, ct);
        var user = doctor is null ? null : await UserOfAsync(doctor.UserId, ct);
        if (doctor is null || user is null)
        {
            return UpdateDoctorResult.NotFound;
        }

        var check = Validate(data, out var clean);
        if (check != DoctorCheck.Ok)
        {
            return check switch
            {
                DoctorCheck.InvalidName => UpdateDoctorResult.InvalidName,
                DoctorCheck.InvalidCrm => UpdateDoctorResult.InvalidCrm,
                DoctorCheck.InvalidCrmState => UpdateDoctorResult.InvalidCrmState,
                _ => UpdateDoctorResult.InvalidSpecialty
            };
        }

        var newEmail = email?.Trim();
        var emailChanged = !string.IsNullOrEmpty(newEmail)
            && !string.Equals(users.NormalizeEmail(newEmail), user.NormalizedEmail, StringComparison.Ordinal);
        if (emailChanged && user.PasswordHash is not null)
        {
            // Com o acesso criado, o e-mail é o login do médico: não muda por aqui (mesma regra dos pacientes).
            return UpdateDoctorResult.EmailLocked;
        }

        var crmChanged = doctor.Crm != clean.Crm || doctor.CrmState != clean.CrmState;
        if (crmChanged && await CrmInUseAsync(clean, doctor.Id, ct))
        {
            return UpdateDoctorResult.DuplicateCrm;
        }

        var fields = new List<string>();
        if (doctor.FullName != clean.FullName)
        {
            doctor.FullName = clean.FullName;
            user.FullName = clean.FullName;
            fields.Add("nome");
        }

        if (crmChanged)
        {
            doctor.Crm = clean.Crm;
            doctor.CrmState = clean.CrmState;
            fields.Add("crm");
        }

        if (doctor.Specialty != clean.Specialty)
        {
            doctor.Specialty = clean.Specialty;
            fields.Add("especialidade");
        }

        if (emailChanged)
        {
            user.Email = newEmail;
            user.UserName = newEmail;
            fields.Add("email");
        }

        if (fields.Count > 0)
        {
            audit.Record(AuditActions.DoctorUpdated, nameof(Doctor), doctor.Id, string.Join(",", fields));
        }

        try
        {
            if (emailChanged)
            {
                // Novo stamp: o convite enviado ao e-mail antigo deixa de valer. Salva o registro junto.
                var result = await users.UpdateSecurityStampAsync(user);
                if (!result.Succeeded)
                {
                    return UpdateDoctorResult.EmailInUse;
                }
            }
            else
            {
                await db.SaveChangesAsync(ct);
            }
        }
        catch (DbUpdateException)
        {
            return UpdateDoctorResult.DuplicateCrm;
        }

        return UpdateDoctorResult.Updated;
    }

    public async Task<SetPricesResult> SetPricesAsync(Guid doctorId, int? telehealthCents, int? inPersonCents, CancellationToken ct = default)
    {
        static bool Valid(int? cents) => cents is null or (>= Doctor.MinPriceCents and <= Doctor.MaxPriceCents);
        if (!Valid(telehealthCents) || !Valid(inPersonCents)) return SetPricesResult.Invalid;

        var doctor = await db.Doctors.FirstOrDefaultAsync(d => d.Id == doctorId, ct);
        if (doctor is null) return SetPricesResult.NotFound;
        if (doctor.TelehealthPriceCents == telehealthCents && doctor.InPersonPriceCents == inPersonCents) return SetPricesResult.Updated;

        doctor.TelehealthPriceCents = telehealthCents;
        doctor.InPersonPriceCents = inPersonCents;
        audit.Record(AuditActions.DoctorPrices, nameof(Doctor), doctor.Id);
        await db.SaveChangesAsync(ct);
        return SetPricesResult.Updated;
    }

    public async Task<DoctorInviteCheck> CheckInviteAsync(Guid doctorId, CancellationToken ct = default)
    {
        var userId = await db.Doctors.Where(d => d.Id == doctorId).Select(d => (Guid?)d.UserId).FirstOrDefaultAsync(ct);
        var user = userId is null ? null : await UserOfAsync(userId.Value, ct);
        return user switch
        {
            null => new(DoctorInviteState.NotFound),
            { IsActive: false } => new(DoctorInviteState.Deactivated),
            { PasswordHash: not null } => new(DoctorInviteState.AlreadyActive),
            _ => new(DoctorInviteState.Pending, user.Id)
        };
    }

    public async Task<SetActiveResult> SetActiveAsync(Guid doctorId, bool active, CancellationToken ct = default)
    {
        var doctor = await db.Doctors.FirstOrDefaultAsync(d => d.Id == doctorId, ct);
        var user = doctor is null ? null : await UserOfAsync(doctor.UserId, ct);
        if (doctor is null || user is null)
        {
            return SetActiveResult.NotFound;
        }

        if (user.Id == currentUser.UserId)
        {
            return SetActiveResult.OwnAccount;
        }

        // Desativar o médico tiraria também o acesso de administração da mesma conta.
        if (await users.IsInRoleAsync(user, Roles.Admin))
        {
            return SetActiveResult.AdminAccount;
        }

        if (user.IsActive == active)
        {
            return SetActiveResult.Done;
        }

        user.IsActive = active;
        audit.Record(active ? AuditActions.DoctorReactivated : AuditActions.DoctorDeactivated, nameof(Doctor), doctor.Id);

        // Renova o stamp (e salva o registro junto): as sessões abertas caem e o convite pendente deixa de valer.
        await users.UpdateSecurityStampAsync(user);
        return SetActiveResult.Done;
    }

    private Task<bool> CrmInUseAsync(DoctorData clean, Guid? exceptId, CancellationToken ct) =>
        db.Doctors.AnyAsync(d => d.Crm == clean.Crm && d.CrmState == clean.CrmState && d.Id != exceptId, ct);

    /// <summary>Contas não têm filtro global: a clínica entra aqui de forma explícita.</summary>
    private Task<ApplicationUser?> UserOfAsync(Guid userId, CancellationToken ct)
    {
        var clinicId = currentUser.ClinicId;
        return db.Users.FirstOrDefaultAsync(u => u.Id == userId && u.ClinicId == clinicId, ct);
    }

    private async Task<Dictionary<Guid, Account>> AccountsAsync(List<Guid> userIds, CancellationToken ct)
    {
        var clinicId = currentUser.ClinicId;
        return await db.Users
            .Where(u => userIds.Contains(u.Id) && u.ClinicId == clinicId)
            .Select(u => new Account(u.Id, u.Email, u.IsActive, u.PasswordHash != null, u.TwoFactorEnabled))
            .ToDictionaryAsync(a => a.Id, ct);
    }

    private static DoctorDetail Detail(Doctor d, Account? account) => new(
        d.Id,
        d.UserId,
        d.FullName,
        account?.Email,
        d.Crm,
        d.CrmState,
        d.Specialty,
        AccessOf(account),
        d.CreatedAt,
        d.TelehealthPriceCents,
        d.InPersonPriceCents);

    private static string AccessOf(Account? account) => account switch
    {
        null or { IsActive: false } => DoctorAccess.Deactivated,
        { HasPassword: false } => DoctorAccess.Invited,
        { TwoFactorEnabled: false } => DoctorAccess.TwoFactorPending,
        _ => DoctorAccess.Active
    };

    /// <summary>Normaliza e valida. clean sai com nome e especialidade sem espaços extras e CRM só com dígitos.</summary>
    private static DoctorCheck Validate(DoctorData data, out DoctorData clean)
    {
        var name = string.Join(' ', (data.FullName ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
        var specialty = string.Join(' ', (data.Specialty ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
        clean = new DoctorData(name, Crm.Normalize(data.Crm), Crm.NormalizeState(data.CrmState), specialty);

        if (name.Length is < 3 or > 150 || name.Split(' ').Length < 2)
        {
            return DoctorCheck.InvalidName;
        }

        if (!Crm.IsValid(clean.Crm))
        {
            return DoctorCheck.InvalidCrm;
        }

        if (!Crm.States.Contains(clean.CrmState))
        {
            return DoctorCheck.InvalidCrmState;
        }

        if (specialty.Length is < 3 or > 80)
        {
            return DoctorCheck.InvalidSpecialty;
        }

        return DoctorCheck.Ok;
    }
}
