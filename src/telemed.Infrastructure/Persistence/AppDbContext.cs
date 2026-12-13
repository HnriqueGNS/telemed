using System.Reflection;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using telemed.Application.Abstractions;
using telemed.Application.Exceptions;
using telemed.Domain.Common;
using telemed.Domain.Entities;
using telemed.Infrastructure.Identity;
using telemed.Infrastructure.Security;

namespace telemed.Infrastructure.Persistence;

public class AppDbContext : IdentityDbContext<ApplicationUser, Microsoft.AspNetCore.Identity.IdentityRole<Guid>, Guid>, IDataProtectionKeyContext
{
    private static readonly MethodInfo ConfigureTenantEntityMethod =
        typeof(AppDbContext).GetMethod(nameof(ConfigureTenantEntity), BindingFlags.NonPublic | BindingFlags.Instance)!;

    private readonly ICurrentUser _currentUser;
    private readonly IFieldEncryptor _encryptor;

    public AppDbContext(DbContextOptions<AppDbContext> options, ICurrentUser currentUser, IFieldEncryptor encryptor) : base(options)
    {
        _currentUser = currentUser;
        _encryptor = encryptor;
    }

    private Guid? CurrentClinicId => _currentUser.ClinicId;

    public DbSet<Clinic> Clinics => Set<Clinic>();
    public DbSet<Patient> Patients => Set<Patient>();
    public DbSet<Doctor> Doctors => Set<Doctor>();
    public DbSet<Consent> Consents => Set<Consent>();

    /// <summary>Chaves do cookie de sessão, cifradas com a chave dos campos sensíveis (FieldEncryptorXmlEncryptor).</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);

        var encrypted = new EncryptedStringConverter(_encryptor);
        var encryptedNullable = new NullableEncryptedStringConverter(_encryptor);

        b.Entity<Patient>().HasIndex(p => p.UserId).IsUnique();
        b.Entity<Patient>().HasIndex(p => new { p.ClinicId, p.CpfHash }).IsUnique();
        b.Entity<Patient>().Property(p => p.Cpf).HasConversion(encrypted);
        b.Entity<Patient>().Property(p => p.Phone).HasConversion(encryptedNullable);

        b.Entity<Doctor>().HasIndex(d => new { d.Crm, d.CrmState }).IsUnique();
        b.Entity<Consent>().HasIndex(c => new { c.UserId, c.Type });

        b.Entity<IdentityUserToken<Guid>>().Property(t => t.Value).HasConversion(encryptedNullable);

        // Isolamento entre as clínicas: aplicado a toda entidade ITenantEntity, inclusive às futuras.
        foreach (var entityType in b.Model.GetEntityTypes()
                     .Where(t => typeof(ITenantEntity).IsAssignableFrom(t.ClrType))
                     .ToList())
        {
            ConfigureTenantEntityMethod.MakeGenericMethod(entityType.ClrType).Invoke(this, [b]);
        }
    }

    private void ConfigureTenantEntity<TEntity>(ModelBuilder b) where TEntity : class, ITenantEntity
    {
        // Falha fechada: sem clínica no contexto (anônimo, usuário sem clínica, tarefa em segundo plano),
        // a consulta não retorna nada. Acesso entre clínicas exige IgnoreQueryFilters() explícito.
        b.Entity<TEntity>().HasQueryFilter(e => e.ClinicId == CurrentClinicId);

        // Inclui ClinicId no WHERE de UPDATE/DELETE: uma entidade anexada com ClinicId forjado
        // não altera nem apaga linha de outra clínica (a operação falha com DbUpdateConcurrencyException).
        b.Entity<TEntity>().Property(e => e.ClinicId).IsConcurrencyToken();
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        EnforceTenantIsolation();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken ct = default)
    {
        EnforceTenantIsolation();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, ct);
    }

    private void EnforceTenantIsolation()
    {
        var entries = ChangeTracker.Entries<ITenantEntity>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToList();

        if (entries.Count == 0)
        {
            return;
        }

        if (CurrentClinicId is not { } clinicId)
        {
            throw new TenantIsolationException(
                "Não há clínica no contexto atual para gravar dados isolados por clínica.");
        }

        foreach (var entry in entries)
        {
            var entityName = entry.Metadata.ClrType.Name;

            if (entry.State == EntityState.Added)
            {
                if (entry.Entity.ClinicId == Guid.Empty)
                {
                    entry.Entity.ClinicId = clinicId;
                }
                else if (entry.Entity.ClinicId != clinicId)
                {
                    throw new TenantIsolationException(
                        $"Tentativa de criar {entityName} em outra clínica.");
                }

                continue;
            }

            var property = entry.Property(nameof(ITenantEntity.ClinicId));
            if ((Guid)property.OriginalValue! != clinicId || (Guid)property.CurrentValue! != clinicId)
            {
                throw new TenantIsolationException(
                    $"Tentativa de alterar {entityName} de outra clínica ou de mover o registro entre clínicas.");
            }
        }
    }
}
