using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using telemed.Application.Abstractions;
using telemed.Infrastructure.Identity;
using telemed.Infrastructure.Persistence;

namespace telemed.Infrastructure.Tests;

public sealed class IdentitySignInTests : IAsyncLifetime
{
    private static readonly Guid ClinicA = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private ServiceProvider _root = null!;
    private AsyncServiceScope _scope;

    private UserManager<ApplicationUser> Users => _scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
    private SignInManager<ApplicationUser> SignIn => _scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
    private IUserClaimsPrincipalFactory<ApplicationUser> ClaimsFactory =>
        _scope.ServiceProvider.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>();

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpContextAccessor();
        services.AddSingleton<ICurrentUser>(new FakeCurrentUser(null));
        services.AddSingleton(TestEncryptor.Instance);
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_connection));
        services
            .AddIdentity<ApplicationUser, IdentityRole<Guid>>()
            .AddEntityFrameworkStores<AppDbContext>()
            .AddSignInManager<AppSignInManager>()
            .AddClaimsPrincipalFactory<AppClaimsPrincipalFactory>();

        _root = services.BuildServiceProvider();
        _scope = _root.CreateAsyncScope();
        await _scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await _scope.DisposeAsync();
        await _root.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private async Task<ApplicationUser> CreateUserAsync(Guid? clinicId, bool twoFactor = false)
    {
        var user = new ApplicationUser
        {
            UserName = $"{Guid.NewGuid():N}@teste.local",
            Email = $"{Guid.NewGuid():N}@teste.local",
            FullName = "Usuário Teste",
            ClinicId = clinicId,
            TwoFactorEnabled = twoFactor
        };
        var result = await Users.CreateAsync(user);
        Assert.True(result.Succeeded);
        return user;
    }

    [Fact]
    public void Identity_usa_o_AppSignInManager()
    {
        Assert.IsType<AppSignInManager>(SignIn);
    }

    [Fact]
    public async Task Usuario_ativo_pode_entrar()
    {
        var user = await CreateUserAsync(ClinicA);
        Assert.True(await SignIn.CanSignInAsync(user));
    }

    [Fact]
    public async Task Usuario_inativo_nao_pode_entrar()
    {
        var user = await CreateUserAsync(ClinicA);
        user.IsActive = false;
        await Users.UpdateAsync(user);

        Assert.False(await SignIn.CanSignInAsync(user));
    }

    [Fact]
    public async Task Sessao_de_usuario_ativo_continua_valida()
    {
        var user = await CreateUserAsync(ClinicA);
        var principal = await ClaimsFactory.CreateAsync(user);

        var validated = await SignIn.ValidateSecurityStampAsync(principal);

        Assert.Equal(user.Id, validated?.Id);
    }

    [Fact]
    public async Task Sessao_de_usuario_desativado_e_rejeitada()
    {
        var user = await CreateUserAsync(ClinicA);
        var principal = await ClaimsFactory.CreateAsync(user);

        user.IsActive = false;
        await Users.UpdateAsync(user);

        Assert.Null(await SignIn.ValidateSecurityStampAsync(principal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Claim_two_factor_e_emitido_para_usuario_sem_clinica(bool twoFactor)
    {
        var user = await CreateUserAsync(clinicId: null, twoFactor);
        var principal = await ClaimsFactory.CreateAsync(user);

        Assert.Equal(twoFactor ? "true" : "false", principal.FindFirstValue("two_factor"));
        Assert.Null(principal.FindFirstValue("clinic_id"));
    }

    [Fact]
    public async Task Usuario_com_clinica_recebe_clinic_id_e_two_factor()
    {
        var user = await CreateUserAsync(ClinicA, twoFactor: true);
        var principal = await ClaimsFactory.CreateAsync(user);

        Assert.Equal(ClinicA.ToString(), principal.FindFirstValue("clinic_id"));
        Assert.Equal("true", principal.FindFirstValue("two_factor"));
    }

    [Fact]
    public async Task Chave_do_autenticador_e_criada_na_primeira_vez()
    {
        var user = await CreateUserAsync(ClinicA);
        var stampAntes = await Users.GetSecurityStampAsync(user);

        var (key, created) = await Users.GetOrCreateAuthenticatorKeyAsync(user);

        Assert.True(created);
        Assert.False(string.IsNullOrEmpty(key));
        Assert.NotEqual(stampAntes, await Users.GetSecurityStampAsync(user));
    }

    [Fact]
    public async Task Chave_pendente_e_reaproveitada_sem_trocar_o_security_stamp()
    {
        var user = await CreateUserAsync(ClinicA);
        var (primeira, _) = await Users.GetOrCreateAuthenticatorKeyAsync(user);
        var principal = await ClaimsFactory.CreateAsync(user);

        var (segunda, created) = await Users.GetOrCreateAuthenticatorKeyAsync(user);

        Assert.False(created);
        Assert.Equal(primeira, segunda);
        // A sessão emitida depois da primeira chave continua válida: o QR code já escaneado segue valendo.
        Assert.Equal(user.Id, (await SignIn.ValidateSecurityStampAsync(principal))?.Id);
    }

    [Fact]
    public async Task Criar_a_chave_derruba_a_sessao_antiga_que_nao_for_renovada()
    {
        var user = await CreateUserAsync(ClinicA);
        var principalAntigo = await ClaimsFactory.CreateAsync(user);

        await Users.GetOrCreateAuthenticatorKeyAsync(user);

        // Por isso o 2fa/setup chama RefreshSignInAsync quando cria a chave.
        Assert.Null(await SignIn.ValidateSecurityStampAsync(principalAntigo));
    }

    [Fact]
    public async Task Depois_de_resetar_a_chave_uma_nova_e_devolvida()
    {
        var user = await CreateUserAsync(ClinicA);
        var (antiga, _) = await Users.GetOrCreateAuthenticatorKeyAsync(user);

        await Users.ResetAuthenticatorKeyAsync(user); // o que o 2fa/disable faz

        var (nova, created) = await Users.GetOrCreateAuthenticatorKeyAsync(user);
        Assert.False(created);
        Assert.NotEqual(antiga, nova);
    }
}
