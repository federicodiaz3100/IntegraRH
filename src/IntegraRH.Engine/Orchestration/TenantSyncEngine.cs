using System.Text.Json;
using Microsoft.Extensions.Logging;
using IntegraRH.Core.Interfaces;
using IntegraRH.Engine.Auth;
using IntegraRH.Engine.Http;
using IntegrationContext = IntegraRH.Core.Models.IntegrationContext;

namespace IntegraRH.Engine.Orchestration;

/// <summary>
/// Motor de sincronización de tenants (paso SYNC_TENANTS).
/// Porta la lógica de usp_Api_SincronizarTenants (SQL Server):
///   1. Resuelve el endpoint de tenants (ej: GET /account/tenants) con su auth
///   2. Hace la llamada autenticada
///   3. Extrae el array de tenants y hace upsert en Config_Tenants por (AuthID, TenantCode)
///
/// El endpoint se configura como cualquier otro en Config_Endpoints (reusa auth,
/// subscription key, headers). Los JSON paths de code y nombre del tenant se
/// configuran en Config_AuthParams del auth:
///   TenantCodePath → default '$.Id'
///   TenantNamePath → default '$.TenantName'
/// El array de tenants se toma de endpoint.JSONPath_NodosDatos (default '$.result' o '$').
/// </summary>
public class TenantSyncEngine
{
    private readonly IRepository         _repo;
    private readonly IHttpEngine         _http;
    private readonly AuthProviderFactory _authFactory;
    private readonly ILogger<TenantSyncEngine> _log;

    public TenantSyncEngine(
        IRepository repo,
        IHttpEngine http,
        AuthProviderFactory authFactory,
        ILogger<TenantSyncEngine> log)
    {
        _repo        = repo;
        _http        = http;
        _authFactory = authFactory;
        _log         = log;
    }

    /// <summary>
    /// Sincroniza los tenants del endpoint indicado. Retorna (nuevos, actualizados).
    /// </summary>
    public async Task<(int nuevos, int actualizados)> SyncAsync(
        IntegrationContext ctx, int endpointID, CancellationToken ct = default)
    {
        var endpoint = await _repo.GetEndpointAsync(endpointID, ct)
            ?? throw new InvalidOperationException(
                $"[SyncTenants] EndpointID {endpointID} no encontrado o inactivo.");

        if (!endpoint.AuthID.HasValue)
            throw new InvalidOperationException(
                $"[SyncTenants] El endpoint '{endpoint.NombreEndpoint}' no tiene AuthID; " +
                $"se requiere para asociar los tenants a un sistema.");

        var authConfig = await _repo.GetAuthAsync(endpoint.AuthID.Value, ct)
            ?? throw new InvalidOperationException(
                $"[SyncTenants] AuthID {endpoint.AuthID} no encontrado o inactivo.");

        _log.LogInformation("[SyncTenants] Sincronizando tenants de '{Sistema}' (AuthID {Id}) desde {Ep}.",
            authConfig.SistemaOrigen, authConfig.AuthID, endpoint.NombreEndpoint);

        // ── Headers de auth (+ subscription key si corresponde) ────────────────
        var headers = new Dictionary<string, string> { ["Accept"] = "application/json" };
        foreach (var (k, v) in await _authFactory.GetHeadersAsync(authConfig, ct))
            headers[k] = v;

        var subKey = authConfig.GetParam("SubscriptionKey");
        if (!string.IsNullOrWhiteSpace(subKey))
            headers[authConfig.GetParam("SubscriptionKeyHeader") ?? "Ocp-Apim-Subscription-Key"] = subKey;

        foreach (var h in endpoint.Headers.Where(h => h.EsActivo && !h.EsDinamico))
            headers[h.HeaderNombre] = h.HeaderValor;

        // ── Llamada ────────────────────────────────────────────────────────────
        var url = $"{endpoint.URL_Base.TrimEnd('/')}/{endpoint.RutaEndpoint.TrimStart('/')}";
        var response = await _http.SendAsync(url, endpoint.MetodoHTTP, headers, null, ct);

        if (!response.EsExitoso)
            throw new InvalidOperationException(
                $"[SyncTenants] HTTP {response.StatusCode} al obtener tenants de '{authConfig.SistemaOrigen}'. " +
                $"{response.ErrorMessage ?? Truncar(response.Body, 200)}");

        // ── Parsear y upsert ─────────────────────────────────────────────────────
        var codePath = authConfig.GetParam("TenantCodePath") ?? "$.Id";
        var namePath = authConfig.GetParam("TenantNamePath") ?? "$.TenantName";
        var nodosDatos = string.IsNullOrWhiteSpace(endpoint.JSONPath_NodosDatos)
            ? "$" : endpoint.JSONPath_NodosDatos;

        using var doc = JsonDocument.Parse(response.Body);
        var arrayJson = JsonExtractor.ExtractDataArray(doc.RootElement, nodosDatos);

        using var arrDoc = JsonDocument.Parse(arrayJson);
        int nuevos = 0, actualizados = 0;
        var recibidos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in arrDoc.RootElement.EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();

            var code = JsonExtractor.GetValue(item, codePath);
            if (string.IsNullOrWhiteSpace(code))
            {
                _log.LogWarning("[SyncTenants] Tenant sin código ({Path}), se omite.", codePath);
                continue;
            }
            recibidos.Add(code);
            var nombre = JsonExtractor.GetValue(item, namePath);

            var fueNuevo = await _repo.UpsertTenantAsync(authConfig.AuthID, code, nombre, ct);
            if (fueNuevo) nuevos++; else actualizados++;
        }

        // Reverse-sweep: los tenants que NO llegaron en esta corrida dejan de ser accesibles.
        var desactivados = await _repo.DesactivarTenantsAusentesAsync(authConfig.AuthID, recibidos, ct);

        if (desactivados > 0)
            _log.LogWarning(
                "[SyncTenants] {Sistema}: {N} tenants dejaron de ser accesibles (marcados inactivos).",
                authConfig.SistemaOrigen, desactivados);

        _log.LogInformation(
            "[SyncTenants] '{Sistema}': {Nuevos} nuevos, {Act} actualizados, {Desact} desactivados.",
            authConfig.SistemaOrigen, nuevos, actualizados, desactivados);

        return (nuevos, actualizados);
    }

    private static string Truncar(string s, int max) =>
        string.IsNullOrEmpty(s) ? s : s[..Math.Min(max, s.Length)];
}
