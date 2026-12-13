using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using telemed.Application.Exceptions;
using telemed.Domain.Entities;
using telemed.Infrastructure.Persistence;

namespace telemed.Infrastructure.Tests;

public sealed class AuditAndScopeTests : IDisposable
{
    private static readonly Guid ClinicA = Guid.Parse("aaaaaaaa-0000-0000-0000-00000000000a");
    private static readonly Guid ClinicB = Guid.Parse("bbbbbbbb-0000-0000-0000-00000000000b");

    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;

    public AuditAndScopeTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;
        using var db = CreateContext(null);
        db.Database.EnsureCreated();
    }

    public void Dispose() => _connection.Dispose();

    private AppDbContext CreateContext(Guid? clinicId) => new(_options, new FakeCurrentUser(clinicId), TestEncryptor.Instance);

    private static Consent NewConsent() => new() { UserId = Guid.NewGuid(), Type = ConsentTypes.Terms, Version = "1.0" };

    [Fact]
    public void Auditoria_nao_pode_ser_alterada_nem_apagada()
    {
        Guid id;
        using (var db = CreateContext(ClinicA))
        {
            var entry = new AuditEntry { Action = "consent.accepted", Data = "v1.0" };
            db.AuditEntries.Add(entry);
            db.SaveChanges();
            id = entry.Id;
        }

        using (var db = CreateContext(ClinicA))
        {
            var entry = db.AuditEntries.Single(e => e.Id == id);
            entry.Data = "v9.9";
            Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
        }

        using (var db = CreateContext(ClinicA))
        {
            db.AuditEntries.Remove(db.AuditEntries.Single(e => e.Id == id));
            Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
        }

        using (var db = CreateContext(ClinicA))
        {
            Assert.Equal("v1.0", db.AuditEntries.Single(e => e.Id == id).Data);
        }
    }

    [Fact]
    public void Escopo_de_clinica_permite_o_fluxo_anonimo_e_fecha_no_dispose()
    {
        using var db = CreateContext(null);

        using (db.UseClinicScope(ClinicA))
        {
            db.Consents.Add(NewConsent());
            db.SaveChanges();
            Assert.Single(db.Consents.ToList());
        }

        Assert.Empty(db.Consents.ToList());
        db.Consents.Add(NewConsent());
        Assert.Throws<TenantIsolationException>(() => db.SaveChanges());

        using var dbA = CreateContext(ClinicA);
        Assert.Equal(ClinicA, dbA.Consents.Single().ClinicId);
    }

    [Fact]
    public void Escopo_nao_troca_a_clinica_do_usuario_logado_nem_abre_dois()
    {
        using var db = CreateContext(ClinicA);
        Assert.Throws<TenantIsolationException>(() => db.UseClinicScope(ClinicB));

        using (db.UseClinicScope(ClinicA))
        {
            Assert.Throws<InvalidOperationException>(() => db.UseClinicScope(ClinicA));
        }
    }

    [Fact]
    public void Termos_e_auditoria_ficam_isolados_por_clinica()
    {
        using (var db = CreateContext(ClinicA))
        {
            db.TermsVersions.Add(new TermsVersion { Version = "1.0", Content = "Termos da clínica A." });
            db.AuditEntries.Add(new AuditEntry { Action = "terms.published", Data = "v1.0" });
            db.SaveChanges();
        }

        using (var db = CreateContext(ClinicB))
        {
            Assert.Empty(db.TermsVersions.ToList());
            Assert.Empty(db.AuditEntries.ToList());

            // A mesma versão pode existir em outra clínica.
            db.TermsVersions.Add(new TermsVersion { Version = "1.0", Content = "Termos da clínica B." });
            db.SaveChanges();
        }

        using (var db = CreateContext(ClinicA))
        {
            db.TermsVersions.Add(new TermsVersion { Version = "1.0", Content = "Repetida na clínica A." });
            Assert.Throws<DbUpdateException>(() => db.SaveChanges());
        }
    }
}
