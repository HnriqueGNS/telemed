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

    private Guid? _clinicScope;

    // O usuário logado sempre prevalece; o escopo explícito só vale para fluxos sem clínica no login (ex.: cadastro).
    private Guid? CurrentClinicId => _currentUser.ClinicId ?? _clinicScope;

    public DbSet<Clinic> Clinics => Set<Clinic>();
    public DbSet<Patient> Patients => Set<Patient>();
    public DbSet<Doctor> Doctors => Set<Doctor>();
    public DbSet<Consent> Consents => Set<Consent>();
    public DbSet<TermsVersion> TermsVersions => Set<TermsVersion>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<DataSubjectRequest> DataSubjectRequests => Set<DataSubjectRequest>();
    public DbSet<DoctorScheduleRule> DoctorScheduleRules => Set<DoctorScheduleRule>();
    public DbSet<DoctorBlock> DoctorBlocks => Set<DoctorBlock>();
    public DbSet<Appointment> Appointments => Set<Appointment>();
    public DbSet<ClinicalNote> ClinicalNotes => Set<ClinicalNote>();
    public DbSet<ClinicalAddendum> ClinicalAddenda => Set<ClinicalAddendum>();
    public DbSet<ClinicalSummary> ClinicalSummaries => Set<ClinicalSummary>();
    public DbSet<MedicalDocument> MedicalDocuments => Set<MedicalDocument>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<SignatureSession> SignatureSessions => Set<SignatureSession>();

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

        // CRM/UF único dentro da clínica: o mesmo médico pode ter conta em outra clínica da plataforma.
        b.Entity<Doctor>().HasIndex(d => new { d.ClinicId, d.Crm, d.CrmState }).IsUnique();
        b.Entity<Doctor>().HasIndex(d => d.UserId).IsUnique();
        b.Entity<Consent>().HasIndex(c => new { c.UserId, c.Type });
        b.Entity<Consent>().Property(c => c.RevokedIpAddress).HasMaxLength(64);

        b.Entity<TermsVersion>().HasIndex(t => new { t.ClinicId, t.Version }).IsUnique();
        b.Entity<TermsVersion>().HasIndex(t => new { t.ClinicId, t.EffectiveFrom });
        b.Entity<TermsVersion>().Property(t => t.Version).HasMaxLength(20);
        b.Entity<TermsVersion>().Property(t => t.ChangesSummary).HasMaxLength(4000);

        b.Entity<AuditEntry>().HasIndex(a => new { a.ClinicId, a.OccurredAt });
        b.Entity<AuditEntry>().Property(a => a.Action).HasMaxLength(64);
        b.Entity<AuditEntry>().Property(a => a.TargetType).HasMaxLength(64);
        b.Entity<AuditEntry>().Property(a => a.Data).HasMaxLength(200);
        b.Entity<AuditEntry>().Property(a => a.IpAddress).HasMaxLength(64);

        b.Entity<DataSubjectRequest>().HasIndex(r => new { r.ClinicId, r.Status, r.DueAt });
        b.Entity<DataSubjectRequest>().HasIndex(r => new { r.UserId, r.Type });
        // Um pedido aberto por tipo e paciente, também com dois pedidos ao mesmo tempo.
        b.Entity<DataSubjectRequest>().HasIndex(r => new { r.ClinicId, r.UserId, r.Type })
            .IsUnique()
            .HasFilter("\"Status\" = 'open'")
            .HasDatabaseName("IX_DataSubjectRequests_UmAbertoPorTipo");
        b.Entity<DataSubjectRequest>().Property(r => r.Type).HasMaxLength(20);
        // Token de concorrência: dois admins respondendo ao mesmo tempo, só o primeiro grava.
        b.Entity<DataSubjectRequest>().Property(r => r.Status).HasMaxLength(20).IsConcurrencyToken();
        b.Entity<DataSubjectRequest>().Property(r => r.RefusalReason).HasConversion(encryptedNullable);

        b.Entity<DoctorScheduleRule>().HasIndex(r => new { r.ClinicId, r.DoctorId, r.DayOfWeek });
        b.Entity<DoctorBlock>().HasIndex(x => new { x.ClinicId, x.DoctorId, x.StartDate });

        b.Entity<Appointment>().HasIndex(a => new { a.ClinicId, a.StartsAt });
        b.Entity<Appointment>().HasIndex(a => new { a.ClinicId, a.DoctorId, a.StartsAt });
        b.Entity<Appointment>().HasIndex(a => new { a.ClinicId, a.PatientId, a.StartsAt });
        // Dois pedidos ao mesmo tempo para o mesmo horário: o índice segura o segundo (médico e paciente).
        b.Entity<Appointment>().HasIndex(a => new { a.DoctorId, a.StartsAt })
            .IsUnique()
            .HasFilter("\"Status\" IN ('awaiting_confirmation', 'confirmed')")
            .HasDatabaseName("IX_Appointments_MedicoHorarioAtivo");
        b.Entity<Appointment>().HasIndex(a => new { a.PatientId, a.StartsAt })
            .IsUnique()
            .HasFilter("\"Status\" IN ('awaiting_confirmation', 'confirmed')")
            .HasDatabaseName("IX_Appointments_PacienteHorarioAtivo");
        b.Entity<Appointment>().Property(a => a.Status).HasMaxLength(30).IsConcurrencyToken();
        b.Entity<Appointment>().Property(a => a.Type).HasMaxLength(20);
        b.Entity<Appointment>().Property(a => a.Reason).HasMaxLength(20);
        b.Entity<Appointment>().Property(a => a.CancelReason).HasMaxLength(30);

        b.Entity<IdentityUserToken<Guid>>().Property(t => t.Value).HasConversion(encryptedNullable);

        // Prontuário (spec prontuario): todo texto clínico cifrado; uma evolução por consulta.
        b.Entity<ClinicalNote>().HasIndex(n => n.AppointmentId).IsUnique();
        b.Entity<ClinicalNote>().HasIndex(n => new { n.ClinicId, n.PatientId, n.CreatedAt });
        b.Entity<ClinicalNote>().Property(n => n.Status).HasMaxLength(10).IsConcurrencyToken();
        b.Entity<ClinicalNote>().Property(n => n.Subjective).HasConversion(encryptedNullable);
        b.Entity<ClinicalNote>().Property(n => n.Objective).HasConversion(encryptedNullable);
        b.Entity<ClinicalNote>().Property(n => n.Assessment).HasConversion(encryptedNullable);
        b.Entity<ClinicalNote>().Property(n => n.Plan).HasConversion(encryptedNullable);
        b.Entity<ClinicalNote>().Property(n => n.Cid10).HasConversion(encryptedNullable);
        b.Entity<ClinicalNote>().HasOne<Appointment>().WithMany().HasForeignKey(n => n.AppointmentId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<ClinicalNote>().HasOne<Patient>().WithMany().HasForeignKey(n => n.PatientId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<ClinicalNote>().HasOne<Doctor>().WithMany().HasForeignKey(n => n.DoctorId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<ClinicalAddendum>().HasIndex(x => new { x.ClinicId, x.NoteId });
        b.Entity<ClinicalAddendum>().Property(x => x.Text).HasConversion(encrypted);
        b.Entity<ClinicalAddendum>().HasOne<ClinicalNote>().WithMany().HasForeignKey(x => x.NoteId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<ClinicalAddendum>().HasOne<Doctor>().WithMany().HasForeignKey(x => x.DoctorId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<ClinicalSummary>().HasIndex(x => new { x.ClinicId, x.PatientId, x.CreatedAt });
        b.Entity<ClinicalSummary>().Property(x => x.Allergies).HasConversion(encryptedNullable);
        b.Entity<ClinicalSummary>().Property(x => x.Medications).HasConversion(encryptedNullable);
        b.Entity<ClinicalSummary>().Property(x => x.Problems).HasConversion(encryptedNullable);
        b.Entity<ClinicalSummary>().Property(x => x.History).HasConversion(encryptedNullable);
        b.Entity<ClinicalSummary>().HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<ClinicalSummary>().HasOne<Doctor>().WithMany().HasForeignKey(x => x.DoctorId).OnDelete(DeleteBehavior.Restrict);

        // Documentos médicos (spec documentos): conteúdo, PDF e motivo do cancelamento cifrados.
        b.Entity<MedicalDocument>().HasIndex(x => x.VerificationCode).IsUnique();
        b.Entity<MedicalDocument>().HasIndex(x => new { x.ClinicId, x.AppointmentId });
        b.Entity<MedicalDocument>().HasIndex(x => new { x.ClinicId, x.PatientId, x.Status });
        b.Entity<MedicalDocument>().Property(x => x.Type).HasMaxLength(20);
        b.Entity<MedicalDocument>().Property(x => x.Status).HasMaxLength(10).IsConcurrencyToken();
        b.Entity<MedicalDocument>().Property(x => x.VerificationCode).HasMaxLength(16);
        b.Entity<MedicalDocument>().Property(x => x.PdfSha256).HasMaxLength(64);
        b.Entity<MedicalDocument>().Property(x => x.SignerName).HasMaxLength(300);
        b.Entity<MedicalDocument>().Property(x => x.Content).HasConversion(encrypted);
        b.Entity<MedicalDocument>().Property(x => x.SignedPdf).HasConversion(encryptedNullable);
        b.Entity<MedicalDocument>().Property(x => x.CancelReason).HasConversion(encryptedNullable);
        b.Entity<MedicalDocument>().HasOne<Appointment>().WithMany().HasForeignKey(x => x.AppointmentId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<MedicalDocument>().HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<MedicalDocument>().HasOne<Doctor>().WithMany().HasForeignKey(x => x.DoctorId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<SignatureSession>().HasIndex(x => x.StateHash).IsUnique();
        b.Entity<SignatureSession>().Property(x => x.StateHash).HasMaxLength(64);
        b.Entity<SignatureSession>().Property(x => x.CodeVerifier).HasConversion(encrypted);
        b.Entity<SignatureSession>().HasOne<MedicalDocument>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);

        // Pagamentos (spec pagamentos): uma cobrança por consulta; credenciais da clínica criptografadas.
        b.Entity<Clinic>().Property(x => x.MercadoPagoAccessToken).HasConversion(encryptedNullable);
        b.Entity<Clinic>().Property(x => x.MercadoPagoWebhookSecret).HasConversion(encryptedNullable);
        b.Entity<Payment>().HasIndex(x => x.AppointmentId).IsUnique();
        b.Entity<Payment>().HasIndex(x => new { x.ClinicId, x.Status });
        b.Entity<Payment>().HasIndex(x => new { x.ClinicId, x.PatientId });
        b.Entity<Payment>().Property(x => x.Status).HasMaxLength(20).IsConcurrencyToken();
        b.Entity<Payment>().Property(x => x.Method).HasMaxLength(10);
        b.Entity<Payment>().Property(x => x.Provider).HasMaxLength(20);
        b.Entity<Payment>().Property(x => x.ProviderPaymentId).HasMaxLength(64);
        b.Entity<Payment>().Property(x => x.AdjustmentReason).HasConversion(encryptedNullable);
        b.Entity<Payment>().HasOne<Appointment>().WithMany().HasForeignKey(x => x.AppointmentId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Payment>().HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Restrict);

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

    /// <summary>
    /// Define a clínica de um fluxo sem clínica no login, como o cadastro pelo convite, para ler e gravar
    /// dados isolados por clínica. Recusa se o usuário logado for de outra clínica. Feche o escopo (Dispose)
    /// assim que o fluxo terminar.
    /// </summary>
    public IDisposable UseClinicScope(Guid clinicId)
    {
        if (clinicId == Guid.Empty)
        {
            throw new ArgumentException("Clínica inválida.", nameof(clinicId));
        }

        if (_currentUser.ClinicId is { } atual && atual != clinicId)
        {
            throw new TenantIsolationException("Tentativa de abrir o escopo de outra clínica.");
        }

        if (_clinicScope is not null)
        {
            throw new InvalidOperationException("Já existe um escopo de clínica aberto neste contexto.");
        }

        _clinicScope = clinicId;
        return new ClinicScope(this);
    }

    private sealed class ClinicScope(AppDbContext db) : IDisposable
    {
        public void Dispose() => db._clinicScope = null;
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        EnforceAppendOnlyAudit();
        EnforceTenantIsolation();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken ct = default)
    {
        EnforceAppendOnlyAudit();
        EnforceTenantIsolation();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, ct);
    }

    private void EnforceAppendOnlyAudit()
    {
        if (ChangeTracker.Entries<AuditEntry>().Any(e => e.State is EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("A trilha de auditoria não pode ser alterada nem apagada.");
        }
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
