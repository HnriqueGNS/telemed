using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using telemed.Application.Abstractions;
using telemed.Application.Auditing;
using telemed.Application.Consents;
using telemed.Application.Patients;
using telemed.Domain.Common;
using telemed.Domain.Entities;
using telemed.Infrastructure.Identity;
using telemed.Infrastructure.Persistence;

namespace telemed.Infrastructure.Patients;

public sealed class PatientService(
    AppDbContext db,
    UserManager<ApplicationUser> users,
    IFieldEncryptor encryptor,
    IAuditLog audit,
    ICurrentUser currentUser) : IPatientService
{
    /// <summary>Teto da busca: acima disso, a equipe refina pelo nome ou pelo CPF.</summary>
    public const int MaxResults = 200;

    private const int MaxScanned = 2000;

    private sealed record Account(Guid Id, string? Email, bool IsActive, bool EmailConfirmed, bool HasPassword);

    private sealed record ConsentRow(Guid UserId, string Version, DateTime GrantedAt, DateTime? RevokedAt);

    public async Task<PatientPage> ListAsync(string? query, bool onlyConsentPending, CancellationToken ct = default)
    {
        var patients = db.Patients.AsQueryable();
        var text = query?.Trim() ?? "";
        var digits = Cpf.Normalize(text);

        // CPF só pelo número inteiro: o campo é criptografado e a busca usa o índice cego (HMAC).
        if (digits.Length == 11 && text.All(c => char.IsAsciiDigit(c) || c is '.' or '-' or ' '))
        {
            var hash = encryptor.BlindIndex(digits);
            patients = patients.Where(p => p.CpfHash == hash);
        }
        else if (text.Length > 0)
        {
            var lower = text.ToLower();
            patients = patients.Where(p => p.FullName.ToLower().Contains(lower));
        }

        var rows = await patients
            .OrderBy(p => p.FullName)
            .Take(MaxScanned)
            .Select(p => new { p.Id, p.UserId, p.FullName, p.Cpf, p.BirthDate })
            .ToListAsync(ct);

        var userIds = rows.Select(r => r.UserId).ToList();
        var accounts = await AccountsAsync(userIds, ct);
        var consents = await ConsentsAsync(userIds, ct);
        var current = await CurrentTermsVersionAsync(ct);

        var items = rows.Select(r =>
        {
            accounts.TryGetValue(r.UserId, out var account);
            return new PatientListItem(
                r.Id,
                r.FullName,
                account is { IsActive: true } ? account.Email : null,
                Cpf.Mask(r.Cpf),
                r.BirthDate,
                AccessOf(account),
                ConsentOf(consents, r.UserId, current));
        }).ToList();

        var pending = items.Count(i => i.Consent.Status != ConsentStatus.Active && i.Access != PatientAccess.Deleted);
        var filtered = onlyConsentPending
            ? items.Where(i => i.Consent.Status != ConsentStatus.Active && i.Access != PatientAccess.Deleted).ToList()
            : items;

        return new PatientPage(filtered.Take(MaxResults).ToList(), filtered.Count, pending, current);
    }

    public async Task<PatientDetail?> GetAsync(Guid patientId, CancellationToken ct = default)
    {
        var patient = await db.Patients.AsNoTracking().FirstOrDefaultAsync(p => p.Id == patientId, ct);
        return patient is null ? null : await DetailAsync(patient, ct);
    }

    public async Task<PatientDetail?> GetByUserAsync(Guid userId, CancellationToken ct = default)
    {
        var patient = await db.Patients.AsNoTracking().FirstOrDefaultAsync(p => p.UserId == userId, ct);
        return patient is null ? null : await DetailAsync(patient, ct);
    }

    public async Task<string?> RevealCpfAsync(Guid patientId, CancellationToken ct = default)
    {
        var patient = await db.Patients.AsNoTracking()
            .Where(p => p.Id == patientId)
            .Select(p => new { p.Id, p.Cpf })
            .FirstOrDefaultAsync(ct);
        if (patient is null)
        {
            return null;
        }

        // O registro é gravado antes de devolver o número: sem auditoria, sem CPF.
        audit.Record(AuditActions.PatientCpfViewed, nameof(Patient), patient.Id);
        await db.SaveChangesAsync(ct);
        return patient.Cpf;
    }

    public async Task<CreatePatientResult> CreateAsync(PatientData data, string email, CancellationToken ct = default)
    {
        if (currentUser.ClinicId is not { } clinicId)
        {
            throw new InvalidOperationException("Cadastro de paciente sem clínica no contexto.");
        }

        var check = Validate(data, out var clean);
        if (check != PatientCheck.Ok)
        {
            return new(check);
        }

        var hash = encryptor.BlindIndex(clean.Cpf);
        if (await db.Patients.AnyAsync(p => p.CpfHash == hash, ct))
        {
            return new(PatientCheck.DuplicateCpf);
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // Conta sem senha: o paciente cria a senha e aceita os termos pelo convite.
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
            return new(PatientCheck.Ok, EmailError: created.Errors.Any(e => e.Code is "DuplicateEmail" or "DuplicateUserName")
                ? "Este e-mail já tem uma conta no Telemed."
                : "Informe um e-mail válido.");
        }

        await users.AddToRoleAsync(user, Roles.Patient);

        var patient = NewPatient(user.Id, clean, hash);
        db.Patients.Add(patient);
        audit.Record(AuditActions.PatientCreated, nameof(Patient), patient.Id);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Duas recepções cadastrando o mesmo CPF ao mesmo tempo: o índice único segura o segundo.
            return new(PatientCheck.DuplicateCpf);
        }

        await tx.CommitAsync(ct);
        return new(PatientCheck.Ok, patient.Id, user.Id);
    }

    public async Task<PatientCheck> AddForNewUserAsync(Guid userId, PatientData data, CancellationToken ct = default)
    {
        var check = Validate(data, out var clean);
        if (check != PatientCheck.Ok)
        {
            return check;
        }

        var hash = encryptor.BlindIndex(clean.Cpf);
        if (await db.Patients.AnyAsync(p => p.CpfHash == hash, ct))
        {
            return PatientCheck.DuplicateCpf;
        }

        var patient = NewPatient(userId, clean, hash);
        db.Patients.Add(patient);
        audit.Record(AuditActions.PatientCreated, nameof(Patient), patient.Id, actorUserId: userId);
        return PatientCheck.Ok;
    }

    public async Task<UpdatePatientResult> UpdateAsync(Guid patientId, PatientData data, string? email, CancellationToken ct = default)
    {
        var patient = await db.Patients.FirstOrDefaultAsync(p => p.Id == patientId, ct);
        if (patient is null)
        {
            return UpdatePatientResult.NotFound;
        }

        var user = await UserOfAsync(patient.UserId, ct);
        if (user is not { IsActive: true })
        {
            return UpdatePatientResult.AccountDeleted;
        }

        // CPF em branco: mantém o atual.
        if (string.IsNullOrWhiteSpace(data.Cpf))
        {
            data = data with { Cpf = patient.Cpf };
        }

        var check = Validate(data, out var clean);
        if (check != PatientCheck.Ok)
        {
            return check switch
            {
                PatientCheck.InvalidName => UpdatePatientResult.InvalidName,
                PatientCheck.InvalidCpf => UpdatePatientResult.InvalidCpf,
                PatientCheck.InvalidBirthDate => UpdatePatientResult.InvalidBirthDate,
                _ => UpdatePatientResult.InvalidPhone
            };
        }

        var newEmail = email?.Trim();
        var emailChanged = !string.IsNullOrEmpty(newEmail)
            && !string.Equals(users.NormalizeEmail(newEmail), user.NormalizedEmail, StringComparison.Ordinal);
        if (emailChanged && user.PasswordHash is not null)
        {
            // Com o acesso criado, o e-mail é o login da pessoa: a troca fica para o próprio paciente (spec, pendências).
            return UpdatePatientResult.EmailLocked;
        }

        var hash = encryptor.BlindIndex(clean.Cpf);
        if (hash != patient.CpfHash)
        {
            if (await db.Patients.AnyAsync(p => p.CpfHash == hash && p.Id != patient.Id, ct))
            {
                return UpdatePatientResult.DuplicateCpf;
            }

            patient.Cpf = clean.Cpf;
            patient.CpfHash = hash;
            audit.Record(AuditActions.PatientCpfCorrected, nameof(Patient), patient.Id);
        }

        var fields = new List<string>();
        if (patient.FullName != clean.FullName)
        {
            patient.FullName = clean.FullName;
            user.FullName = clean.FullName;
            fields.Add("nome");
        }

        if (patient.BirthDate != clean.BirthDate)
        {
            patient.BirthDate = clean.BirthDate;
            fields.Add("nascimento");
        }

        if (patient.Phone != clean.Phone)
        {
            patient.Phone = clean.Phone;
            fields.Add("telefone");
        }

        if (emailChanged)
        {
            user.Email = newEmail;
            user.UserName = newEmail;
            fields.Add("email");
        }

        if (fields.Count > 0)
        {
            audit.Record(AuditActions.PatientUpdated, nameof(Patient), patient.Id, string.Join(",", fields));
        }

        try
        {
            if (emailChanged)
            {
                // Novo stamp: o convite enviado ao e-mail antigo deixa de valer. Salva a ficha junto.
                var result = await users.UpdateSecurityStampAsync(user);
                if (!result.Succeeded)
                {
                    return UpdatePatientResult.EmailInUse;
                }
            }
            else
            {
                await db.SaveChangesAsync(ct);
            }
        }
        catch (DbUpdateException)
        {
            return UpdatePatientResult.DuplicateCpf;
        }

        return UpdatePatientResult.Updated;
    }

    public async Task<InviteCheck> CheckInviteAsync(Guid patientId, CancellationToken ct = default)
    {
        var userId = await db.Patients.Where(p => p.Id == patientId).Select(p => (Guid?)p.UserId).FirstOrDefaultAsync(ct);
        if (userId is null)
        {
            return new(InviteState.NotFound);
        }

        var user = await UserOfAsync(userId.Value, ct);
        return user switch
        {
            null or { IsActive: false } => new(InviteState.AccountDeleted),
            { PasswordHash: not null } => new(InviteState.AlreadyActive),
            _ => new(InviteState.Pending, user.Id)
        };
    }

    private async Task<PatientDetail> DetailAsync(Patient patient, CancellationToken ct)
    {
        var accounts = await AccountsAsync([patient.UserId], ct);
        var consents = await ConsentsAsync([patient.UserId], ct);
        var current = await CurrentTermsVersionAsync(ct);
        accounts.TryGetValue(patient.UserId, out var account);

        return new PatientDetail(
            patient.Id,
            patient.UserId,
            patient.FullName,
            account is { IsActive: true } ? account.Email : null,
            Cpf.Mask(patient.Cpf),
            patient.BirthDate,
            patient.Phone,
            AccessOf(account),
            ConsentOf(consents, patient.UserId, current),
            current,
            patient.CreatedAt);
    }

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
            .Select(u => new Account(u.Id, u.Email, u.IsActive, u.EmailConfirmed, u.PasswordHash != null))
            .ToDictionaryAsync(a => a.Id, ct);
    }

    private async Task<ILookup<Guid, ConsentRow>> ConsentsAsync(List<Guid> userIds, CancellationToken ct)
    {
        var rows = await db.Consents
            .Where(c => userIds.Contains(c.UserId) && c.Type == ConsentTypes.Terms)
            .Select(c => new ConsentRow(c.UserId, c.Version, c.GrantedAt, c.RevokedAt))
            .ToListAsync(ct);
        return rows.ToLookup(r => r.UserId);
    }

    private Task<string?> CurrentTermsVersionAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        return db.TermsVersions
            .Where(t => t.EffectiveFrom <= now)
            .OrderByDescending(t => t.EffectiveFrom)
            .Select(t => t.Version)
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>Mesma regra de ConsentService.GetStatusAsync, calculada para vários pacientes de uma vez.</summary>
    private static PatientConsentInfo ConsentOf(ILookup<Guid, ConsentRow> consents, Guid userId, string? current)
    {
        var last = consents[userId].OrderByDescending(c => c.GrantedAt).FirstOrDefault();
        if (last is null)
        {
            return new(ConsentStatus.Pending, null, null);
        }

        if (last.RevokedAt is not null)
        {
            return new(ConsentStatus.Revoked, last.Version, last.RevokedAt);
        }

        var status = current is not null && last.Version != current ? ConsentStatus.Outdated : ConsentStatus.Active;
        return new(status, last.Version, last.GrantedAt);
    }

    private static string AccessOf(Account? account) => account switch
    {
        null or { IsActive: false } => PatientAccess.Deleted,
        { HasPassword: false } => PatientAccess.Invited,
        { EmailConfirmed: false } => PatientAccess.Unconfirmed,
        _ => PatientAccess.Active
    };

    private static Patient NewPatient(Guid userId, PatientData clean, string hash) => new()
    {
        UserId = userId,
        FullName = clean.FullName,
        Cpf = clean.Cpf,
        CpfHash = hash,
        BirthDate = clean.BirthDate,
        Phone = clean.Phone
    };

    /// <summary>Normaliza e valida. clean sai com o nome sem espaços extras e CPF e telefone só com dígitos.</summary>
    private static PatientCheck Validate(PatientData data, out PatientData clean)
    {
        var name = string.Join(' ', (data.FullName ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
        var cpf = Cpf.Normalize(data.Cpf);
        var phone = string.IsNullOrWhiteSpace(data.Phone) ? null : new string(data.Phone.Where(char.IsAsciiDigit).ToArray());
        clean = new PatientData(name, cpf, data.BirthDate, phone);

        if (name.Length is < 3 or > 150 || name.Split(' ').Length < 2)
        {
            return PatientCheck.InvalidName;
        }

        if (!Cpf.IsValid(cpf))
        {
            return PatientCheck.InvalidCpf;
        }

        // Dia de hoje no horário de Brasília: um bebê nascido hoje à noite ainda é cadastrável.
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(-3));
        if (data.BirthDate < new DateOnly(1900, 1, 1) || data.BirthDate > today)
        {
            return PatientCheck.InvalidBirthDate;
        }

        if (phone is not null && phone.Length is < 10 or > 11)
        {
            return PatientCheck.InvalidPhone;
        }

        return PatientCheck.Ok;
    }
}
