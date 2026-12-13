using System.Security.Cryptography;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using telemed.Infrastructure.Security;

namespace telemed.Infrastructure.Tests;

public sealed class FieldEncryptorTests
{
    private readonly Application.Abstractions.IFieldEncryptor _encryptor = TestEncryptor.Instance;

    [Fact]
    public void Criptografa_e_decifra_o_valor()
    {
        var cifrado = _encryptor.Encrypt("123.456.789-09");

        Assert.StartsWith("enc:v1:", cifrado);
        Assert.DoesNotContain("123", cifrado);
        Assert.Equal("123.456.789-09", _encryptor.Decrypt(cifrado));
    }

    [Fact]
    public void O_mesmo_valor_gera_cifras_diferentes()
    {
        Assert.NotEqual(_encryptor.Encrypt("igual"), _encryptor.Encrypt("igual"));
    }

    [Fact]
    public void Valor_adulterado_e_recusado()
    {
        var cifrado = _encryptor.Encrypt("valor");
        var bytes = Convert.FromBase64String(cifrado["enc:v1:".Length..]);
        bytes[^1] ^= 0xFF;

        Assert.ThrowsAny<CryptographicException>(() => _encryptor.Decrypt("enc:v1:" + Convert.ToBase64String(bytes)));
    }

    [Fact]
    public void Valor_sem_criptografia_e_recusado()
    {
        // Um CPF gravado direto no banco, sem passar pelo conversor, não pode ser lido como se estivesse protegido.
        Assert.Throws<CryptographicException>(() => _encryptor.Decrypt("12345678909"));
    }

    [Fact]
    public void Indice_cego_e_deterministico_e_nao_revela_o_valor()
    {
        var indice = _encryptor.BlindIndex("12345678909");

        Assert.Equal(indice, _encryptor.BlindIndex("12345678909"));
        Assert.NotEqual(indice, _encryptor.BlindIndex("12345678900"));
        Assert.DoesNotContain("12345678909", indice);
    }

    [Fact]
    public void Chave_de_sessao_e_cifrada_e_decifrada_pelo_xml_encryptor()
    {
        var chave = new XElement("masterKey", new XElement("value", "segredo-da-sessao"));
        var servicos = new ServiceCollection()
            .AddSingleton(_encryptor)
            .BuildServiceProvider();

        var cifrada = new FieldEncryptorXmlEncryptor(_encryptor).Encrypt(chave);
        var decifrada = new FieldEncryptorXmlDecryptor(servicos).Decrypt(cifrada.EncryptedElement);

        Assert.Equal(typeof(FieldEncryptorXmlDecryptor), cifrada.DecryptorType);
        Assert.DoesNotContain("segredo-da-sessao", cifrada.EncryptedElement.ToString());
        Assert.Equal(chave.ToString(), decifrada.ToString());
    }
}
