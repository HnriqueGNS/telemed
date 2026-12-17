using System.Security.Cryptography;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Asn1.Cms;
using Org.BouncyCastle.Asn1.Ess;
using Org.BouncyCastle.Asn1.Pkcs;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Cms;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Utilities.Collections;
using Org.BouncyCastle.X509;
using telemed.Application.Documents;
using Attribute = Org.BouncyCastle.Asn1.Cms.Attribute;
using AttributeTable = Org.BouncyCastle.Asn1.Cms.AttributeTable;

namespace telemed.Infrastructure.Documents;

/// <summary>
/// Monta o CMS destacado (CAdES-BES, com signing-certificate-v2) do PAdES com a biblioteca BouncyCastle.
/// A chave fica no PSC: o CMS é montado duas vezes com os mesmos atributos assinados (sem horário, portanto
/// determinísticos). Na primeira, captura os bytes a assinar; o PSC assina o hash deles; na segunda, entra a assinatura.
/// </summary>
public static class CmsSignature
{
    public static async Task<byte[]> CreateAsync(byte[] content, ISignerSession session, CancellationToken ct = default)
    {
        var parser = new X509CertificateParser();
        var certificate = parser.ReadCertificate(session.Certificate);
        if (certificate.GetPublicKey() is not RsaKeyParameters)
        {
            throw new SignerException("O certificado do médico não usa chave RSA.");
        }

        var chain = session.Chain.Select(parser.ReadCertificate).ToList();

        var capture = new DeferredSignature(null);
        Generate(content, certificate, chain, capture);
        var toBeSigned = capture.SignedBytes ?? throw new InvalidOperationException("Atributos assinados não capturados.");

        var signature = await session.SignSha256Async(SHA256.HashData(toBeSigned), ct);

        var final = new DeferredSignature(signature);
        var signed = Generate(content, certificate, chain, final);
        if (!toBeSigned.AsSpan().SequenceEqual(final.SignedBytes))
        {
            throw new InvalidOperationException("Os atributos assinados mudaram entre as duas montagens do CMS.");
        }

        // Confere a assinatura devolvida pelo PSC antes de gravar o documento.
        foreach (var signer in signed.GetSignerInfos().GetSigners())
        {
            bool valid;
            try
            {
                valid = signer.Verify(certificate);
            }
            catch (CmsException)
            {
                valid = false;
            }

            if (!valid) throw new SignerException("A assinatura devolvida pelo PSC não confere com o certificado.");
        }

        return signed.GetEncoded(Asn1Encodable.Der);
    }

    private static CmsSignedData Generate(byte[] content, X509Certificate certificate, IReadOnlyList<X509Certificate> chain, DeferredSignature signature)
    {
        var generator = new CmsSignedDataGenerator();
        generator.AddSignerInfoGenerator(new SignerInfoGeneratorBuilder()
            .WithSignedAttributeGenerator(new PadesAttributes(certificate))
            .Build(signature, certificate));
        generator.AddCertificates(CollectionUtilities.CreateStore(new[] { certificate }.Concat(chain).ToList()));
        return generator.Generate(new CmsProcessableByteArray(content), false);
    }

    /// <summary>Atributos assinados do PAdES básico: content-type, message-digest e signing-certificate-v2 (sem signing-time).</summary>
    private sealed class PadesAttributes(X509Certificate certificate) : CmsAttributeTableGenerator
    {
        public AttributeTable GetAttributes(IDictionary<CmsAttributeTableParameter, object> parameters)
        {
            var issuerSerial = new IssuerSerial(new GeneralNames(new GeneralName(certificate.IssuerDN)), new DerInteger(certificate.SerialNumber));
            var certId = new EssCertIDv2(SHA256.HashData(certificate.GetEncoded()), issuerSerial);

            var attributes = new Asn1EncodableVector
            {
                new Attribute(CmsAttributes.ContentType, new DerSet((DerObjectIdentifier)parameters[CmsAttributeTableParameter.ContentType])),
                new Attribute(CmsAttributes.MessageDigest, new DerSet(new DerOctetString((byte[])parameters[CmsAttributeTableParameter.Digest]))),
                new Attribute(PkcsObjectIdentifiers.IdAASigningCertificateV2, new DerSet(new SigningCertificateV2(new[] { certId })))
            };
            return new AttributeTable(attributes);
        }
    }

    /// <summary>Fábrica de assinatura RSA-SHA256 cujo valor vem de fora (do PSC).</summary>
    private sealed class DeferredSignature(byte[]? signature) : ISignatureFactory
    {
        public byte[]? SignedBytes { get; private set; }

        public object AlgorithmDetails => new AlgorithmIdentifier(PkcsObjectIdentifiers.Sha256WithRsaEncryption, DerNull.Instance);

        public IStreamCalculator<IBlockResult> CreateCalculator() => new Calculator(this);

        private sealed class Calculator(DeferredSignature owner) : IStreamCalculator<IBlockResult>
        {
            private readonly MemoryStream _buffer = new();
            public Stream Stream => _buffer;

            public IBlockResult GetResult()
            {
                owner.SignedBytes = _buffer.ToArray();
                return new SimpleBlockResult(owner.SignatureOrPlaceholder);
            }
        }

        private byte[] SignatureOrPlaceholder => signature ?? new byte[256];
    }
}
