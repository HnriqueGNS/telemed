using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using telemed.Application.Abstractions;

namespace telemed.Infrastructure.Security;

public class EncryptedStringConverter : ValueConverter<string, string>
{
    public EncryptedStringConverter(IFieldEncryptor encryptor)
        : base(v => encryptor.Encrypt(v), v => encryptor.Decrypt(v))
    {
    }
}

/// <summary>Para colunas que aceitam nulo: o EF não chama o conversor com nulo, então os valores chegam preenchidos.</summary>
public class NullableEncryptedStringConverter : ValueConverter<string?, string?>
{
    public NullableEncryptedStringConverter(IFieldEncryptor encryptor)
        : base(v => encryptor.Encrypt(v!), v => encryptor.Decrypt(v!))
    {
    }
}