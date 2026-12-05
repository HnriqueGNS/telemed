using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using telemed.Application.Abstractions;
using telemed.Infrastructure.Security;

namespace telemed.Infrastructure.Tests;

internal static class TestEncryptor
{
    // O modelo do EF é cacheado por tipo de DbContext, junto com o conversor de criptografia:
    // todas as classes de teste precisam da mesma instância, senão contextos diferentes usariam chaves diferentes.
    public static readonly IFieldEncryptor Instance = new AesGcmFieldEncryptor(Options.Create(new EncryptionOptions
    {
        Key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        HmacKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
    }));
}

internal sealed class FakeCurrentUser(Guid? clinicId) : ICurrentUser
{
    public Guid? UserId => null;
    public Guid? ClinicId => clinicId;
    public string? IpAddress => null;
}
