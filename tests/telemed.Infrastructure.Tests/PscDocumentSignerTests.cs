using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using telemed.Application.Documents;
using telemed.Infrastructure.Documents;

namespace telemed.Infrastructure.Tests;

/// <summary>Cliente do PSC (API padrão do ITI) contra um PSC falso: pedidos, PKCE e erros.</summary>
public sealed class PscDocumentSignerTests
{
    private static readonly SignatureOptions Opcoes = new()
    {
        Provider = SignatureOptions.PscProvider,
        Psc = new PscOptions
        {
            BaseUrl = "https://psc.exemplo.test/",
            ClientId = "cliente-teste",
            ClientSecret = "segredo-teste",
            RedirectUri = "https://app.exemplo.test/api/documents/signature/callback"
        }
    };

    private sealed class PscFalso(RSA chave, byte[] certificado, HttpStatusCode? falharToken = null) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Pedido, string Corpo)> Pedidos { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var corpo = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Pedidos.Add((request, corpo));
            var caminho = request.RequestUri!.AbsolutePath;
            object resposta = caminho switch
            {
                "/v0/oauth/token" when falharToken is { } status => new HttpResponseMessage(status) { Content = new StringContent("{\"error\":\"invalid_grant\",\"cpf\":\"dado do médico\"}") },
                "/v0/oauth/token" => new { access_token = "token-teste", token_type = "Bearer", expires_in = 60 },
                "/v0/oauth/certificate-discovery" => new { status = "S", certificates = new[] { new { alias = "cert-medico", certificate = Convert.ToBase64String(certificado) } } },
                "/v0/oauth/signature" => Assinar(corpo),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
            return resposta as HttpResponseMessage ?? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(resposta), Encoding.UTF8, "application/json") };
        }

        private object Assinar(string corpo)
        {
            using var json = JsonDocument.Parse(corpo);
            var hash = Convert.FromBase64String(json.RootElement.GetProperty("hashes")[0].GetProperty("hash").GetString()!);
            return new { certificate_alias = "cert-medico", signatures = new[] { new { id = "1", raw_signature = Convert.ToBase64String(chave.SignHash(hash, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)) } } };
        }
    }

    private static (RSA Chave, byte[] Certificado) CertificadoDeTeste()
    {
        var chave = RSA.Create(2048);
        var pedido = new CertificateRequest("CN=Médico Fictício de Teste", chave, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = pedido.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return (chave, cert.Export(X509ContentType.Cert));
    }

    [Fact]
    public async Task Autoriza_com_pkce_troca_o_codigo_e_assina_o_hash_no_psc()
    {
        var (chave, certificado) = CertificadoDeTeste();
        var psc = new PscFalso(chave, certificado);
        var signer = new PscDocumentSigner(new HttpClient(psc), Options.Create(Opcoes));

        var verifier = Pkce.NewVerifier();
        var url = new Uri(signer.AuthorizeUrl("estado-teste", Pkce.Challenge(verifier)));
        Assert.Equal("https://psc.exemplo.test/v0/oauth/authorize", url.GetLeftPart(UriPartial.Path));
        var query = QueryHelpers.ParseQuery(url.Query);
        Assert.Equal("code", query["response_type"]);
        Assert.Equal("cliente-teste", query["client_id"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.Equal(Pkce.Challenge(verifier), query["code_challenge"]);
        Assert.Equal("estado-teste", query["state"]);
        Assert.Equal("single_signature", query["scope"]);
        Assert.False(query.ContainsKey("client_secret"));

        var sessao = await signer.OpenAsync("codigo-teste", verifier);
        Assert.Equal(certificado, sessao.Certificate);
        var token = QueryHelpers.ParseQuery(psc.Pedidos[0].Corpo);
        Assert.Equal("authorization_code", token["grant_type"]);
        Assert.Equal(verifier, token["code_verifier"]);
        Assert.Equal("segredo-teste", token["client_secret"]);
        Assert.Equal(Opcoes.Psc.RedirectUri, token["redirect_uri"]);
        Assert.Equal("Bearer token-teste", psc.Pedidos[1].Pedido.Headers.Authorization!.ToString());

        var hash = SHA256.HashData("conteúdo fictício"u8.ToArray());
        var assinatura = await sessao.SignSha256Async(hash);
        Assert.True(chave.VerifyHash(hash, assinatura, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        using var pedidoAssinatura = JsonDocument.Parse(psc.Pedidos[2].Corpo);
        Assert.Equal("cert-medico", pedidoAssinatura.RootElement.GetProperty("certificate_alias").GetString());
        var item = pedidoAssinatura.RootElement.GetProperty("hashes")[0];
        Assert.Equal("RAW", item.GetProperty("signature_format").GetString());
        Assert.Equal("2.16.840.1.101.3.4.2.1", item.GetProperty("hash_algorithm").GetString());

        // O CMS montado com a assinatura do PSC confere.
        var cms = await CmsSignature.CreateAsync("conteúdo do PDF fictício"u8.ToArray(), sessao);
        Assert.NotEmpty(cms);
    }

    [Fact]
    public async Task Recusa_do_psc_vira_SignerException_sem_o_corpo_da_resposta()
    {
        var (chave, certificado) = CertificadoDeTeste();
        var signer = new PscDocumentSigner(new HttpClient(new PscFalso(chave, certificado, HttpStatusCode.BadRequest)), Options.Create(Opcoes));
        var erro = await Assert.ThrowsAsync<SignerException>(() => signer.OpenAsync("codigo", Pkce.NewVerifier()));
        Assert.Contains("400", erro.Message);
        Assert.DoesNotContain("médico", erro.Message);
    }

    [Fact]
    public async Task Assinatura_de_desenvolvimento_confere_o_pkce()
    {
        var dev = new DevDocumentSigner();
        var verifier = Pkce.NewVerifier();
        var sessao = await dev.OpenAsync(DevDocumentSigner.CodePrefix + Pkce.Challenge(verifier), verifier);
        Assert.NotEmpty(sessao.Certificate);
        await Assert.ThrowsAsync<SignerException>(() => dev.OpenAsync(DevDocumentSigner.CodePrefix + Pkce.Challenge(verifier), Pkce.NewVerifier()));
    }
}
