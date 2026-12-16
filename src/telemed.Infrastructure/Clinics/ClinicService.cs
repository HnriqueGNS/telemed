using Microsoft.EntityFrameworkCore;
using telemed.Application.Abstractions;
using telemed.Application.Auditing;
using telemed.Application.Clinics;
using telemed.Domain.Common;
using telemed.Domain.Entities;
using telemed.Infrastructure.Persistence;

namespace telemed.Infrastructure.Clinics;

public sealed class ClinicService(AppDbContext db, IAuditLog audit, ICurrentUser currentUser) : IClinicService
{
    public async Task<ClinicDetail?> GetAsync(CancellationToken ct = default)
    {
        var clinic = await CurrentAsync(ct);
        if (clinic is null)
        {
            return null;
        }

        // Doctors e Patients já vêm filtrados pela clínica do contexto; as contas, não.
        var activeDoctors = await db.Doctors
            .Join(db.Users.Where(u => u.ClinicId == clinic.Id && u.IsActive), d => d.UserId, u => u.Id, (d, _) => d.Id)
            .CountAsync(ct);
        var patients = await db.Patients.CountAsync(ct);

        return new ClinicDetail(
            clinic.Id,
            clinic.Name,
            clinic.Cnpj is null ? null : Cnpj.Format(clinic.Cnpj),
            clinic.Address,
            activeDoctors,
            patients);
    }

    public async Task<UpdateClinicResult> UpdateAsync(ClinicData data, CancellationToken ct = default)
    {
        var clinic = await CurrentAsync(ct);
        if (clinic is null)
        {
            return UpdateClinicResult.NotFound;
        }

        var name = string.Join(' ', (data.Name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (name.Length is < 3 or > 120)
        {
            return UpdateClinicResult.InvalidName;
        }

        var cnpj = string.IsNullOrWhiteSpace(data.Cnpj) ? null : Cnpj.Normalize(data.Cnpj);
        if (cnpj is not null && !Cnpj.IsValid(cnpj))
        {
            return UpdateClinicResult.InvalidCnpj;
        }

        var address = string.IsNullOrWhiteSpace(data.Address)
            ? null
            : string.Join(' ', data.Address.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (address is { Length: < 5 or > 200 })
        {
            return UpdateClinicResult.InvalidAddress;
        }

        var fields = new List<string>();
        if (clinic.Name != name)
        {
            clinic.Name = name;
            fields.Add("nome");
        }

        if (clinic.Cnpj != cnpj)
        {
            clinic.Cnpj = cnpj;
            fields.Add("cnpj");
        }

        if (clinic.Address != address)
        {
            clinic.Address = address;
            fields.Add("endereco");
        }

        if (fields.Count > 0)
        {
            audit.Record(AuditActions.ClinicUpdated, nameof(Clinic), clinic.Id, string.Join(",", fields));
            await db.SaveChangesAsync(ct);
        }

        return UpdateClinicResult.Updated;
    }

    /// <summary>Clinic não é ITenantEntity (é o próprio tenant): o filtro pela clínica da sessão é explícito.</summary>
    private Task<Clinic?> CurrentAsync(CancellationToken ct)
    {
        var clinicId = currentUser.ClinicId;
        return clinicId is null ? Task.FromResult<Clinic?>(null) : db.Clinics.FirstOrDefaultAsync(c => c.Id == clinicId, ct);
    }
}
