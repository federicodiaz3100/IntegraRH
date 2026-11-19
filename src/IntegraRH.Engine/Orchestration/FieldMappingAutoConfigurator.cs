using System.Text.Json;
using Microsoft.Extensions.Logging;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;
using IntegraRH.Engine.Auth;
using IntegraRH.Engine.Http;

namespace IntegraRH.Engine.Orchestration;

/// <summary>
/// Auto-configurador de FieldMappings.
/// Dado un endpoint ya configurado, hace UNA llamada, toma el primer objeto del array
/// de datos (JSONPath_NodosDatos), lo aplana recursivamente (incluyendo objetos y arrays
/// anidados vía JsonFieldFlattener) y genera los Config_FieldMappings asignando
/// Value001..ValueNN de forma secuencial.
///
/// Es una tarea de SETUP (no de ejecución recurrente): se corre una vez al dar de alta
/// un endpoint para no cargar los mappings a mano. Porta sp_Framework_GenerarMapeoGenerico.
///
/// Porta la lógica de los stored procedures de auto-configuración del framework SQL original.
/// </summary>
public class FieldMappingAutoConfigurator
{
    private readonly IRepository _repo;
    private readonly IHttpEngine _http;
    private readonly AuthProviderFactory _authFactory;
    private readonly ILogger<FieldMappingAutoConfigurator> _log;

    private const int MaxColumnasStaging = IntegraRH.Core.StagingSchema.MaxColumnas; // Value001..Value200

    public FieldMappingAutoConfigurator(
        IRepository repo,
        IHttpEngine http,
        AuthProviderFactory authFactory,
        ILogger<FieldMappingAutoConfigurator> log)
    {
        _repo = repo;
        _http = http;
        _authFactory = authFactory;
        _log = log;
    }

    /// <summary>
    /// Genera los field mappings para el endpoint. Si force=false y ya existen mappings,
    /// no hace nada. tenantId opcional para endpoints multi-tenant que lo requieran.
    /// Retorna la lista de campos generados.
    /// </summary>
    public async Task<List<FlattenedField>> GenerarAsync(
        int endpointID, bool force = false, string? tenantId = null, CancellationToken ct = default)
    {
        var yaExisten = await _repo.CountFieldMappingsAsync(endpointID, ct);
        if (yaExisten > 0 && !force)
            throw new InvalidOperationException(
                $"El endpoint {endpointID} ya tiene {yaExisten} field mappings. " +
                $"Use force=true (--force) para regenerarlos.");

        var campos = await DescubrirCamposAsync(endpointID, tenantId, ct);

        if (campos.Count > MaxColumnasStaging)
        {
            _log.LogWarning(
                "[AutoConfig] Se descubrieron {N} campos pero staging solo tiene {Max} columnas. " +
                "Se truncará a {Max}.", campos.Count, MaxColumnasStaging, MaxColumnasStaging);
            campos = campos.Take(MaxColumnasStaging).ToList();
        }

        // ── Asignar Value001..NN y persistir ───────────────────────────────────
        var mappings = campos
            .Select((f, i) => (
                JsonPath: f.JsonPath,
                ColumnaStaging: $"Value{(i + 1):D3}",
                TipoDato: f.TipoDato,
                NombreCampo: f.NombreCampo))
            .ToList();

        var insertados = await _repo.ReplaceFieldMappingsAsync(endpointID, mappings, ct);
        _log.LogInformation("[AutoConfig] {N} field mappings generados para el endpoint {Id}.",
            insertados, endpointID);

        // Devolver con la columna asignada reflejada para impresión
        for (int i = 0; i < campos.Count; i++)
            campos[i].TipoDato = $"{campos[i].TipoDato} → Value{(i + 1):D3}";

        return campos;
    }

    /// <summary>
    /// SOLO sondeo (no persiste): llama a la API del endpoint con la primera página,
    /// extrae el array de datos y descubre los campos por muestreo multi-registro.
    /// Usado por el modo CLI "fields" para que la UI muestre la lista de campos
    /// disponibles y el usuario elija cuáles mapear.
    /// </summary>
    public async Task<List<FlattenedField>> DescubrirCamposAsync(
        int endpointID, string? tenantId = null, CancellationToken ct = default)
    {
        var endpoint = await _repo.GetEndpointAsync(endpointID, ct)
            ?? throw new InvalidOperationException($"EndpointID {endpointID} no encontrado o inactivo.");

        _log.LogInformation("[AutoConfig] Endpoint '{Nombre}' ({Sistema}).",
            endpoint.NombreEndpoint, endpoint.SistemaOrigen);

        // ── Headers (auth + subscription key + tenant) ─────────────────────────
        var headers = new Dictionary<string, string> { ["Accept"] = "application/json" };

        if (endpoint.AuthID.HasValue)
        {
            var auth = await _repo.GetAuthAsync(endpoint.AuthID.Value, ct)
                ?? throw new InvalidOperationException($"AuthID {endpoint.AuthID} no encontrado o inactivo.");

            foreach (var (k, v) in await _authFactory.GetHeadersAsync(auth, ct))
                headers[k] = v;

            var subKey = auth.GetParam("SubscriptionKey");
            if (!string.IsNullOrWhiteSpace(subKey))
                headers[auth.GetParam("SubscriptionKeyHeader") ?? "Ocp-Apim-Subscription-Key"] = subKey;

            if (!string.IsNullOrWhiteSpace(tenantId))
                headers[auth.GetParam("TenantHeader") ?? "X-Tenant-Id"] = tenantId;
        }

        foreach (var h in endpoint.Headers.Where(h => h.EsActivo && !h.EsDinamico))
            headers[h.HeaderNombre] = h.HeaderValor;

        // ── Llamada (primera página) ───────────────────────────────────────────
        // Mismos placeholders que el inbound real (fechas, page, {{collect:...}}).
        var url = await TemplateResolver.ResolverCollectAsync(
            UrlBuilder.Build(endpoint, endpoint.PaginaInicial, null), _repo, ct);

        string? body = null;
        if (!string.IsNullOrEmpty(endpoint.BodyTemplate))
            body = await TemplateResolver.ResolverAsync(
                endpoint.BodyTemplate, endpoint, endpoint.PaginaInicial, _repo, ct: ct);

        _log.LogInformation("[AutoConfig] {Metodo} {Url}", endpoint.MetodoHTTP, url);
        var resp = await _http.SendAsync(url, endpoint.MetodoHTTP, headers, body, ct);

        if (!resp.EsExitoso)
            throw new InvalidOperationException(
                $"[AutoConfig] HTTP {resp.StatusCode} al llamar '{endpoint.NombreEndpoint}'. " +
                $"{resp.ErrorMessage ?? resp.Body[..Math.Min(200, resp.Body.Length)]}");

        // ── Tomar el primer item del array de datos ────────────────────────────
        using var doc = JsonDocument.Parse(resp.Body);
        var nodos = string.IsNullOrWhiteSpace(endpoint.JSONPath_NodosDatos)
            ? "$" : endpoint.JSONPath_NodosDatos;
        var arrayJson = JsonExtractor.ExtractDataArray(doc.RootElement, nodos);

        using var arrDoc = JsonDocument.Parse(arrayJson);
        if (arrDoc.RootElement.GetArrayLength() == 0)
            throw new InvalidOperationException(
                $"[AutoConfig] El endpoint devolvió un array vacío en '{nodos}'. " +
                $"No hay muestra para inferir los campos.");

        // Multi-muestra: fusionar TODOS los registros de la página de muestra evita
        // perder campos que vienen null en el primer registro (y ensancha tipos conflicto).
        var campos = JsonFieldFlattener.FlattenMany(arrDoc.RootElement.EnumerateArray());
        if (campos.Count == 0)
            throw new InvalidOperationException(
                "[AutoConfig] No se descubrieron campos escalares en la muestra.");

        return campos;
    }
}
