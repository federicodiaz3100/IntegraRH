using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Text.Json;
using System.Xml;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;

namespace IntegraRH.Engine.Auth;

/// <summary>
/// Proveedor OAuth 2.0 SAML 2.0 Bearer Assertion.
/// Usado por SAP SuccessFactors Producción.
///
/// Flujo completo:
///   1. Verificar token cacheado → si vigente, reusar
///   2. Cargar certificado X.509 desde archivo .p12
///   3. Construir SAML 2.0 Assertion XML
///   4. Firmar el Assertion con la clave privada del certificado
///   5. Codificar en Base64
///   6. POST a AuthURL con el Assertion
///   7. Extraer access_token de la respuesta
///   8. Cachear token en Config_Authentication
///
/// Parámetros requeridos en Config_AuthParams:
///   CertificadoPath      → ruta al archivo .p12 (ej: C:\Certs\sf_prod.p12)
///   CertPassphrase       → contraseña del .p12
///   AssertionUserId      → usuario técnico en SuccessFactors
///   AssertionExpSeconds  → validez del assertion en segundos (default: 600)
///   TokenExpSeconds      → vida útil esperada del token en segundos (default: 43200 = 12hs)
/// </summary>
public class SamlBearerAuthProvider : IAuthProvider
{
    private readonly HttpClient       _http;
    private readonly IExecutionLogger _logger;

    public SamlBearerAuthProvider(HttpClient http, IExecutionLogger logger)
    {
        _http   = http;
        _logger = logger;
    }

    public async Task<Dictionary<string, string>> GetHeadersAsync(
        ConfigAuthentication config,
        CancellationToken cancellationToken = default)
    {
        // ── 1. Verificar token cacheado ──────────────────────────────────────
        if (config.TokenVigente())
            return new Dictionary<string, string>
            {
                ["Authorization"] = $"Bearer {config.TokenActual}"
            };

        // ── 2. Validar parámetros obligatorios ───────────────────────────────
        var certPath        = config.GetParam("CertificadoPath")
            ?? throw new InvalidOperationException(
                $"[SamlBearer] Config_AuthParams: falta 'CertificadoPath' para '{config.SistemaOrigen}'.");
        var certPassphrase  = config.GetParam("CertPassphrase")
            ?? throw new InvalidOperationException(
                $"[SamlBearer] Config_AuthParams: falta 'CertPassphrase' para '{config.SistemaOrigen}'.");
        var assertionUserId = config.GetParam("AssertionUserId")
            ?? throw new InvalidOperationException(
                $"[SamlBearer] Config_AuthParams: falta 'AssertionUserId' para '{config.SistemaOrigen}'.");

        int assertionExpSec = int.Parse(config.GetParam("AssertionExpSeconds") ?? "600");
        int tokenExpSec     = int.Parse(config.GetParam("TokenExpSeconds")     ?? "43200");

        if (string.IsNullOrWhiteSpace(config.AuthURL))
            throw new InvalidOperationException(
                $"[SamlBearer] AuthURL no configurada para '{config.SistemaOrigen}'.");

        // ── 3. Cargar certificado X.509 ──────────────────────────────────────
        if (!File.Exists(certPath))
            throw new FileNotFoundException(
                $"[SamlBearer] Certificado no encontrado en: {certPath}");

        var cert = new X509Certificate2(
            certPath,
            certPassphrase,
            X509KeyStorageFlags.MachineKeySet | X509KeyStorageFlags.EphemeralKeySet
        );

        // ── 4. Construir SAML 2.0 Assertion XML ─────────────────────────────
        var now         = DateTime.UtcNow;
        var notAfter    = now.AddSeconds(assertionExpSec);
        var assertionId = "_" + Guid.NewGuid().ToString("N");

        static string Fmt(DateTime dt) => dt.ToString("yyyy-MM-ddTHH:mm:ssZ");

        var assertionXml = $"""
            <saml2:Assertion
                xmlns:saml2="urn:oasis:names:tc:SAML:2.0:assertion"
                ID="{assertionId}"
                IssueInstant="{Fmt(now)}"
                Version="2.0">
              <saml2:Issuer>{config.ClientId}</saml2:Issuer>
              <saml2:Subject>
                <saml2:NameID Format="urn:oasis:names:tc:SAML:1.1:nameid-format:unspecified">{assertionUserId}</saml2:NameID>
                <saml2:SubjectConfirmation Method="urn:oasis:names:tc:SAML:2.0:cm:bearer">
                  <saml2:SubjectConfirmationData
                      NotOnOrAfter="{Fmt(notAfter)}"
                      Recipient="{config.AuthURL}"/>
                </saml2:SubjectConfirmation>
              </saml2:Subject>
              <saml2:Conditions
                  NotBefore="{Fmt(now.AddSeconds(-5))}"
                  NotOnOrAfter="{Fmt(notAfter)}">
                <saml2:AudienceRestriction>
                  <saml2:Audience>www.successfactors.com</saml2:Audience>
                </saml2:AudienceRestriction>
              </saml2:Conditions>
              <saml2:AuthnStatement AuthnInstant="{Fmt(now)}">
                <saml2:AuthnContext>
                  <saml2:AuthnContextClassRef>urn:oasis:names:tc:SAML:2.0:ac:classes:PasswordProtectedTransport</saml2:AuthnContextClassRef>
                </saml2:AuthnContext>
              </saml2:AuthnStatement>
              <saml2:AttributeStatement>
                <saml2:Attribute Name="Use">
                  <saml2:AttributeValue>{config.CompanyId}</saml2:AttributeValue>
                </saml2:Attribute>
              </saml2:AttributeStatement>
            </saml2:Assertion>
            """;

        // ── 5. Firmar el Assertion con la clave privada ──────────────────────
        var xmlDoc = new XmlDocument { PreserveWhitespace = false };
        xmlDoc.LoadXml(assertionXml);

        var signedXml  = new SignedXml(xmlDoc);
        signedXml.SigningKey = cert.GetRSAPrivateKey()
            ?? throw new InvalidOperationException(
                "[SamlBearer] El certificado no contiene clave privada RSA.");

        var reference = new Reference { Uri = $"#{assertionId}" };
        reference.AddTransform(new XmlDsigEnvelopedSignatureTransform());
        reference.AddTransform(new XmlDsigC14NTransform());
        signedXml.AddReference(reference);

        var keyInfo = new KeyInfo();
        keyInfo.AddClause(new KeyInfoX509Data(cert));
        signedXml.KeyInfo = keyInfo;

        signedXml.ComputeSignature();
        xmlDoc.DocumentElement!.AppendChild(
            xmlDoc.ImportNode(signedXml.GetXml(), deep: true));

        // ── 6. Codificar en Base64 ───────────────────────────────────────────
        var assertionB64 = Convert.ToBase64String(
            Encoding.UTF8.GetBytes(xmlDoc.OuterXml));

        // ── 7. Solicitar token a SF ──────────────────────────────────────────
        var tokenBody = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:saml2-bearer",
            ["client_id"]  = config.ClientId ?? string.Empty,
            ["company_id"] = config.CompanyId ?? string.Empty,
            ["assertion"]  = assertionB64
        });

        var response = await _http.PostAsync(config.AuthURL, tokenBody, cancellationToken);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        using var doc = JsonDocument.Parse(json);

        var token = doc.RootElement.GetProperty("access_token").GetString()
            ?? throw new InvalidOperationException(
                "[SamlBearer] La respuesta de SF no contiene 'access_token'.");

        // ── 8. Cachear token en DB ───────────────────────────────────────────
        await _logger.ActualizarTokenAsync(
            config.AuthID, token, tokenExpSec, null, cancellationToken);

        config.TokenActual          = token;
        config.FechaExpiracionToken = DateTime.UtcNow.AddSeconds(tokenExpSec);

        return new Dictionary<string, string>
        {
            ["Authorization"] = $"Bearer {token}"
        };
    }
}
