using System.Text;
using System.Text.Json;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;

namespace IntegraRH.Engine.Auth;

/// <summary>
/// Proveedor OAuth 2.0 / login por credenciales.
/// Soporta dos variantes, seleccionables vía Config_AuthParams:
///
///   1. OAuth2 Client Credentials estándar (default):
///        grant_type=client_credentials, client_id=&lt;ClientId&gt;, client_secret=&lt;ApiSecret&gt;
///
///   2. Login tipo "password" (ej: GeoVictoria):
///        grant_type=password, username=&lt;user&gt;, password=&lt;pass&gt;  (form-urlencoded)
///      o cuerpo JSON { "User": ..., "Password": ... }
///
/// Las credenciales se toman de ClientId/ApiSecret y, si están vacías, caen a
/// Username/Password. El token obtenido se cachea en Config_Authentication
/// (TokenActual + FechaExpiracionToken con la expiración real que devuelve la API).
///
/// Parámetros opcionales en Config_AuthParams:
///   BodyFormat      → "form" (default) o "json"
///   UserFieldName   → nombre del campo de usuario  (default: "username" en form, "User" en json)
///   PassFieldName   → nombre del campo de password (default: "password" en form, "Password" en json)
///   IncludeGrantType→ "true"/"false" (default: true). Agrega grant_type al body (solo form).
///   MargenExpSeconds→ segundos a restar de expires_in como margen (default: 60).
///
/// Portado del SP usp_Api_RenovarToken (SQL Server) para mantener paridad de comportamiento.
/// </summary>
public class OAuthClientCredProvider : IAuthProvider
{
    private readonly HttpClient        _http;
    private readonly IExecutionLogger  _logger;

    public OAuthClientCredProvider(HttpClient http, IExecutionLogger logger)
    {
        _http   = http;
        _logger = logger;
    }

    public async Task<Dictionary<string, string>> GetHeadersAsync(
        ConfigAuthentication config,
        CancellationToken cancellationToken = default)
    {
        // Reusar token cacheado si sigue vigente (con 5 min de margen)
        if (config.TokenVigente())
            return new Dictionary<string, string>
            {
                ["Authorization"] = $"Bearer {config.TokenActual}"
            };

        if (string.IsNullOrWhiteSpace(config.AuthURL))
            throw new InvalidOperationException(
                $"[OAuthClientCred] AuthURL no configurada para '{config.SistemaOrigen}'.");

        // ── Resolver credenciales: ClientId/ApiSecret o, como fallback, Username/Password ──
        var usuario  = FirstNonEmpty(config.ClientId, config.Username);
        var secreto  = FirstNonEmpty(config.ApiSecret, config.Password);

        if (string.IsNullOrWhiteSpace(usuario) || string.IsNullOrWhiteSpace(secreto))
            throw new InvalidOperationException(
                $"[OAuthClientCred] Credenciales no configuradas para '{config.SistemaOrigen}'. " +
                $"Se requiere ClientId/ApiSecret o Username/Password.");

        var grantType = config.OAuthGrantType ?? "client_credentials";

        // ── Resolver formato del body ─────────────────────────────────────────
        var bodyFormat = (config.GetParam("BodyFormat") ?? "form").ToLowerInvariant();
        bool esJson    = bodyFormat == "json";

        var userField = config.GetParam("UserFieldName")
                        ?? (esJson ? "User" : (grantType == "password" ? "username" : "client_id"));
        var passField = config.GetParam("PassFieldName")
                        ?? (esJson ? "Password" : (grantType == "password" ? "password" : "client_secret"));

        bool includeGrantType = (config.GetParam("IncludeGrantType") ?? "true")
                                    .Equals("true", StringComparison.OrdinalIgnoreCase);

        using var request = new HttpRequestMessage(
            new HttpMethod(config.MetodoHTTP ?? "POST"), config.AuthURL);

        if (esJson)
        {
            // Cuerpo JSON: { "User": "...", "Password": "..." }
            var jsonObj = new Dictionary<string, string>
            {
                [userField] = usuario,
                [passField] = secreto
            };
            if (includeGrantType)
                jsonObj["grant_type"] = grantType;

            request.Content = new StringContent(
                JsonSerializer.Serialize(jsonObj), Encoding.UTF8, "application/json");
        }
        else
        {
            // Cuerpo form-urlencoded, replicando el orden del SP:
            //   grant_type=password&username=...&password=...
            var bodyParams = new List<KeyValuePair<string, string>>();
            if (includeGrantType)
                bodyParams.Add(new("grant_type", grantType));
            bodyParams.Add(new(userField, usuario));
            bodyParams.Add(new(passField, secreto));

            // Scope opcional
            var scope = config.GetParam("Scope");
            if (!string.IsNullOrEmpty(scope))
                bodyParams.Add(new("scope", scope));

            request.Content = new FormUrlEncodedContent(bodyParams);
        }

        request.Headers.TryAddWithoutValidation("Accept", "application/json");

        // Subscription Key (Azure API Management): algunos entornos la exigen también
        // en el endpoint de login. Se configura en Config_AuthParams.
        var subKey = config.GetParam("SubscriptionKey");
        if (!string.IsNullOrWhiteSpace(subKey))
        {
            var subKeyHeader = config.GetParam("SubscriptionKeyHeader") ?? "Ocp-Apim-Subscription-Key";
            request.Headers.TryAddWithoutValidation(subKeyHeader, subKey);
        }

        var response = await _http.SendAsync(request, cancellationToken);

        var json = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"[OAuthClientCred] Login falló para '{config.SistemaOrigen}' " +
                $"(HTTP {(int)response.StatusCode}): {Truncar(json, 300)}");

        using var doc = JsonDocument.Parse(json);

        // ── Extraer token: path configurado + fallbacks (igual que el COALESCE del SP) ──
        var token = ExtraerToken(doc.RootElement, config.JSON_Path_Token)
            ?? throw new InvalidOperationException(
                $"[OAuthClientCred] No se encontró el token en la respuesta de '{config.SistemaOrigen}'. " +
                $"Paths probados: {config.JSON_Path_Token ?? "(ninguno)"}, " +
                $"$.result.access_token, $.result.token, $.access_token, $.token.");

        // ── Extraer expires_in (segundos) con margen; default 3600 ────────────
        int? expiresIn = ExtraerExpiresIn(doc.RootElement);
        int margenSeg  = int.TryParse(config.GetParam("MargenExpSeconds"), out var m) ? m : 60;
        int segundosEfectivos = (expiresIn ?? 3600) - margenSeg;
        if (segundosEfectivos < 0) segundosEfectivos = expiresIn ?? 3600;

        // Cachear token en DB con la expiración real
        await _logger.ActualizarTokenAsync(
            config.AuthID, token, segundosEfectivos, null, cancellationToken);

        // Actualizar en memoria para esta ejecución
        config.TokenActual          = token;
        config.FechaExpiracionToken = DateTime.UtcNow.AddSeconds(segundosEfectivos);

        return new Dictionary<string, string>
        {
            ["Authorization"] = $"Bearer {token}"
        };
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

    private static string Truncar(string s, int max) =>
        string.IsNullOrEmpty(s) ? s : s[..Math.Min(max, s.Length)];

    /// <summary>
    /// Extrae el token probando el path configurado y luego los fallbacks del SP:
    /// $.result.access_token, $.result.token, $.access_token, $.token.
    /// </summary>
    private static string? ExtraerToken(JsonElement root, string? pathConfigurado)
    {
        var paths = new List<string>();
        if (!string.IsNullOrWhiteSpace(pathConfigurado))
            paths.Add(pathConfigurado);

        paths.AddRange(new[]
        {
            "$.result.access_token",
            "$.result.token",
            "$.access_token",
            "$.token"
        });

        foreach (var p in paths)
        {
            var v = NavegarPath(root, p);
            if (!string.IsNullOrWhiteSpace(v))
                return v;
        }
        return null;
    }

    /// <summary>
    /// Extrae expires_in probando $.result.expires_in y $.expires_in (como el SP).
    /// </summary>
    private static int? ExtraerExpiresIn(JsonElement root)
    {
        foreach (var p in new[] { "$.result.expires_in", "$.expires_in" })
        {
            var el = NavegarElemento(root, p);
            if (el is { } e)
            {
                if (e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var n)) return n;
                if (e.ValueKind == JsonValueKind.String && int.TryParse(e.GetString(), out var ns)) return ns;
            }
        }
        return null;
    }

    /// <summary>Navega un JSONPath simple ($.a.b.c) y retorna el valor como string.</summary>
    private static string? NavegarPath(JsonElement root, string path)
    {
        var el = NavegarElemento(root, path);
        if (el is not { } e) return null;
        return e.ValueKind switch
        {
            JsonValueKind.String => e.GetString(),
            JsonValueKind.Number => e.GetRawText(),
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => e.GetRawText()
        };
    }

    /// <summary>Navega un JSONPath simple y retorna el JsonElement, o null si no existe.</summary>
    private static JsonElement? NavegarElemento(JsonElement root, string path)
    {
        var limpio = path.TrimStart('$').TrimStart('.');
        if (string.IsNullOrEmpty(limpio)) return root;

        var current = root;
        foreach (var seg in limpio.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (current.ValueKind != JsonValueKind.Object ||
                !current.TryGetProperty(seg, out var next))
                return null;
            current = next;
        }
        return current;
    }
}
