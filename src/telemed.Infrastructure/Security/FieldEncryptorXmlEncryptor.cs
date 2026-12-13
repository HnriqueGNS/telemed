using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.Extensions.DependencyInjection;
using telemed.Application.Abstractions;

namespace telemed.Infrastructure.Security;

/// <summary>
/// Protege as chaves do ASP.NET Data Protection (que cifram o cookie de sessão) com a mesma chave AES-GCM
/// dos campos sensíveis: quem lê a tabela DataProtectionKeys não consegue forjar nem abrir cookies.
/// </summary>
public sealed class FieldEncryptorXmlEncryptor(IFieldEncryptor encryptor) : IXmlEncryptor
{
    public EncryptedXmlInfo Encrypt(XElement plaintextElement) =>
        new(new XElement("encryptedKey", encryptor.Encrypt(plaintextElement.ToString(SaveOptions.DisableFormatting))),
            typeof(FieldEncryptorXmlDecryptor));
}

/// <summary>Criado pelo Data Protection por reflexão: precisa do construtor com <see cref="IServiceProvider"/>.</summary>
public sealed class FieldEncryptorXmlDecryptor(IServiceProvider services) : IXmlDecryptor
{
    public XElement Decrypt(XElement encryptedElement) =>
        XElement.Parse(services.GetRequiredService<IFieldEncryptor>().Decrypt(encryptedElement.Value));
}
