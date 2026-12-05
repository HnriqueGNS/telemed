using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using telemed.Application.Abstractions;
using telemed.Application.Exceptions;
using telemed.Domain.Entities;
using telemed.Infrastructure.Persistence;
using telemed.Infrastructure.Security;

namespace telemed.Infrastructure.Tests;

public sealed class TenantIsolationTests : IDisposable
{
    private static readonly Guid ClinicA = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid ClinicB = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");

    // O modelo do EF é cacheado por tipo de DbContext, junto com o conversor de criptografia:
    // usar uma única instância evita que contextos diferentes usem chaves diferentes.
    private static readonly IFieldEncryptor Encryptor = new AesGcmFieldEncryptor(Options.Create(new EncryptionOptions
    {
        Key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        HmacKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
    }));

    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;

    private Guid _patientA;
    private Guid _patientB;

    public TenantIsolationTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;

        using (var db = CreateContext(null))
        {
            db.Database.EnsureCreated();
        }

        _patientA = SeedPatient(ClinicA, "11111111111");
        _patientB = SeedPatient(ClinicB, "22222222222");
        SeedDoctor(ClinicA, "1000");
        SeedDoctor(ClinicB, "2000");
    }

    public void Dispose() => _connection.Dispose();

    private AppDbContext CreateContext(Guid? clinicId) =>
        new(_options, new FakeCurrentUser(clinicId), Encryptor);

    private static Patient NewPatient(string cpf, Guid clinicId = default) => new()
    {
        ClinicId = clinicId,
        UserId = Guid.NewGuid(),
        FullName = "Paciente Teste",
        Cpf = cpf,
        CpfHash = Encryptor.BlindIndex(cpf),
        BirthDate = new DateOnly(1990, 1, 1)
    };

    private Guid SeedPatient(Guid clinicId, string cpf)
    {
        using var db = CreateContext(clinicId);
        var patient = NewPatient(cpf);
        db.Patients.Add(patient);
        db.SaveChanges();
        return patient.Id;
    }

    private void SeedDoctor(Guid clinicId, string crm)
    {
        using var db = CreateContext(clinicId);
        db.Doctors.Add(new Doctor
        {
            UserId = Guid.NewGuid(),
            FullName = "Médico Teste",
            Crm = crm,
            CrmState = "SP",
            Specialty = "Clínica Geral"
        });
        db.SaveChanges();
    }

    [Fact]
    public async Task Consulta_SemClinicaNoContexto_NaoRetornaNada()
    {
        await using var db = CreateContext(null);

        Assert.Empty(await db.Patients.ToListAsync());
        Assert.Empty(await db.Doctors.ToListAsync());
    }

    [Fact]
    public async Task Consulta_ComClinica_RetornaSomenteDadosDaClinica()
    {
        await using var db = CreateContext(ClinicA);

        var patients = await db.Patients.ToListAsync();
        var doctors = await db.Doctors.ToListAsync();

        Assert.Equal(_patientA, Assert.Single(patients).Id);
        Assert.Equal(ClinicA, Assert.Single(doctors).ClinicId);
        Assert.Null(await db.Patients.FindAsync(_patientB));
    }

    [Fact]
    public async Task Consulta_IgnoreQueryFilters_EhOCaminhoExplicitoParaVerTodasAsClinicas()
    {
        await using var db = CreateContext(null);

        Assert.Equal(2, await db.Patients.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task Inclusao_SemClinicaNoContexto_Falha()
    {
        await using var db = CreateContext(null);
        db.Patients.Add(NewPatient("33333333333", ClinicA));

        await Assert.ThrowsAsync<TenantIsolationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Inclusao_SemClinicId_PreencheComClinicaAtual()
    {
        await using var db = CreateContext(ClinicA);
        var patient = NewPatient("33333333333");
        db.Patients.Add(patient);

        await db.SaveChangesAsync();

        Assert.Equal(ClinicA, patient.ClinicId);
    }

    [Fact]
    public async Task Inclusao_EmOutraClinica_Falha()
    {
        await using var db = CreateContext(ClinicA);
        db.Patients.Add(NewPatient("33333333333", ClinicB));

        await Assert.ThrowsAsync<TenantIsolationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public void Inclusao_EmOutraClinica_FalhaTambemNoSaveChangesSincrono()
    {
        using var db = CreateContext(ClinicA);
        db.Patients.Add(NewPatient("33333333333", ClinicB));

        Assert.Throws<TenantIsolationException>(() => db.SaveChanges());
    }

    [Fact]
    public async Task Alteracao_MoverRegistroParaOutraClinica_Falha()
    {
        await using var db = CreateContext(ClinicA);
        var patient = await db.Patients.SingleAsync();
        patient.ClinicId = ClinicB;

        await Assert.ThrowsAsync<TenantIsolationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Alteracao_DaPropriaClinica_Funciona()
    {
        await using (var db = CreateContext(ClinicA))
        {
            var patient = await db.Patients.SingleAsync();
            patient.FullName = "Nome Atualizado";
            await db.SaveChangesAsync();
        }

        await using var check = CreateContext(ClinicA);
        Assert.Equal("Nome Atualizado", (await check.Patients.SingleAsync()).FullName);
    }

    [Fact]
    public async Task Alteracao_EntidadeAnexadaComClinicIdForjado_NaoAlteraRegistroDeOutraClinica()
    {
        await using (var db = CreateContext(ClinicA))
        {
            // Id de um paciente da clínica B, mas ClinicId forjado com a clínica do usuário.
            var forged = NewPatient("99999999999", ClinicA);
            forged.Id = _patientB;
            forged.FullName = "Alterado por outra clínica";
            db.Patients.Update(forged);

            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
        }

        await using var check = CreateContext(ClinicB);
        var patientB = await check.Patients.SingleAsync();
        Assert.Equal("Paciente Teste", patientB.FullName);
        Assert.Equal(ClinicB, patientB.ClinicId);
    }

    [Fact]
    public async Task Exclusao_EntidadeAnexadaComClinicIdForjado_NaoApagaRegistroDeOutraClinica()
    {
        await using (var db = CreateContext(ClinicA))
        {
            db.Patients.Remove(new Patient { Id = _patientB, ClinicId = ClinicA });

            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
        }

        await using var check = CreateContext(ClinicB);
        Assert.Equal(_patientB, (await check.Patients.SingleAsync()).Id);
    }

    [Fact]
    public async Task ExecuteDelete_RespeitaOFiltroDaClinica()
    {
        await using (var db = CreateContext(ClinicA))
        {
            Assert.Equal(1, await db.Patients.ExecuteDeleteAsync());
        }

        await using var all = CreateContext(null);
        Assert.Equal(_patientB, (await all.Patients.IgnoreQueryFilters().SingleAsync()).Id);
    }

    private sealed class FakeCurrentUser(Guid? clinicId) : ICurrentUser
    {
        public Guid? UserId => null;
        public Guid? ClinicId => clinicId;
        public string? IpAddress => null;
    }
}
