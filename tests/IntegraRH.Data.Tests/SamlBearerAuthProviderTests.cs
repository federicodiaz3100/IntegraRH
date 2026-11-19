using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Xml;
using Dapper;
using Microsoft.Data.Sqlite;
using IntegraRH.Core.Models;
using IntegraRH.Data.Repositories;
using IntegraRH.Data.Security;
using IntegraRH.Engine.Auth;
using IntegraRH.Engine.Orchestration;
using Xunit;

namespace IntegraRH.Data.Tests;

public sealed class SamlBearerAuthProviderTests
{
    [Fact]
    public async Task Assertion_FirmaVerificable_RechazaAlteracion_YReutilizaTokenSinRed()
    {
        SqlCipherProvider.Init();
        var path = TestDb.NewTempDbPath();
        var certPath = path + ".pfx";
        var passphrase = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=Prueba local SAML", rsa, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        try
        {
            await File.WriteAllBytesAsync(certPath, cert.Export(X509ContentType.Pfx, passphrase));
            var cs = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                conn.Execute(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "schema_sqlite.sql")));
            }
            var config = new ConfigAuthentication
            {
                AuthID = 1, SistemaOrigen = "Prueba SAML", TipoAuthRaw = "OAUTH_SAML_BEARER",
                AuthURL = "https://saml.invalid/oauth/token", ClientId = "cliente-prueba", CompanyId = "empresa-prueba",
                Params = new()
                {
                    ["CertificadoPath"] = certPath, ["CertPassphrase"] = passphrase,
                    ["AssertionUserId"] = "usuario-prueba"
                }
            };
            using var handler = new TransporteSimulado(cert);
            using var http = new HttpClient(handler);
            var provider = new SamlBearerAuthProvider(http, new ExecutionLogger(new SqliteRepository(cs)));
            var headers = await provider.GetHeadersAsync(config);
            Assert.Equal("Bearer token-de-prueba", headers["Authorization"]);
            Assert.Equal(1, handler.Solicitudes);
            Assert.True(config.TokenVigente());
            Assert.Equal(headers["Authorization"], (await provider.GetHeadersAsync(config))["Authorization"]);
            Assert.Equal(1, handler.Solicitudes);
        }
        finally
        {
            File.Delete(certPath);
            TestDb.CleanupDb(path);
        }
    }

    sealed class TransporteSimulado(X509Certificate2 cert) : HttpMessageHandler
    {
        public int Solicitudes { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Solicitudes++;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("saml.invalid", request.RequestUri!.Host);
            var body = await request.Content!.ReadAsStringAsync(ct);
            var fields = body.Split('&').Select(s => s.Split('=', 2)).ToDictionary(
                s => WebUtility.UrlDecode(s[0]), s => WebUtility.UrlDecode(s[1]));
            Assert.Equal("urn:ietf:params:oauth:grant-type:saml2-bearer", fields["grant_type"]);
            var xml = new XmlDocument { PreserveWhitespace = false, XmlResolver = null };
            xml.LoadXml(Encoding.UTF8.GetString(Convert.FromBase64String(fields["assertion"])));
            var signatures = xml.GetElementsByTagName("Signature", SignedXml.XmlDsigNamespaceUrl);
            Assert.Equal(1, signatures.Count);
            var signed = new SignedXml(xml);
            signed.LoadXml((XmlElement)signatures[0]!);
            Assert.True(signed.CheckSignature(cert, verifySignatureOnly: true));
            Assert.Equal(SignedXml.XmlDsigRSASHA256Url, signed.SignatureMethod);
            var reference = Assert.IsType<Reference>(Assert.Single(signed.SignedInfo!.References.Cast<object>()));
            Assert.Equal("#" + xml.DocumentElement!.GetAttribute("ID"), reference.Uri);
            xml.GetElementsByTagName("NameID", "urn:oasis:names:tc:SAML:2.0:assertion")[0]!.InnerText = "alterado";
            Assert.False(signed.CheckSignature(cert, verifySignatureOnly: true));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"access_token\":\"token-de-prueba\"}", Encoding.UTF8, "application/json")
            };
        }
    }
}
