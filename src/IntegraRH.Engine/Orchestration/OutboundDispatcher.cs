using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using IntegraRH.Core.Enums;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;
// Alias para evitar ambigüedad con System.Threading.ExecutionContext
using IntegrationContext = IntegraRH.Core.Models.IntegrationContext;
using IntegraRH.Engine.Auth;
using IntegraRH.Engine.Http;
using Polly.CircuitBreaker;

namespace IntegraRH.Engine.Orchestration;

/// <summary>
/// Dispatcher de payloads outbound.
/// Lee la cola de payloads del ENDPOINT DESTINO (pendientes + reintentos, en FIFO)
/// y ejecuta la entrega de cada uno según el tipo de destino:
///   - HTTP (normal): request contra la API destino.
///   - Archivo (URL_Base con esquema file://): escribe el PayloadJSON como
///     integrarh_*.json en el directorio (entrega sin API consumible).
///   - Base de datos (URL_Base con esquema sqlserver://): UPSERT (MERGE) de una
///     fila por payload en la tabla destino según Config_EndpointColumnMappings.
/// Actualiza el estado en la cola en todos los modos.
///
/// Semántica de reintentos:
///   - Fallo HTTP/excepción/IO/BD → 'REINTENTO' (se reintenta en la próxima corrida hacia
///     ese mismo destino) y tras MaxIntentos fallidos → 'ERROR' (dead-letter).
///   - 'REINTENTO' no cuenta el intento: no consume intentos.
///   - Un fallo de un payload no aborta el resto de la cola.
///   - Circuito abierto (Polly CB): se pospone el resto de la cola sin contar
///     intentos, para no quemar el presupuesto de reintentos mientras la API
///     destino está caída (aplica solo al modo HTTP).
/// </summary>
public class OutboundDispatcher
{
    /// <summary>Máximo de intentos fallidos antes de marcar 'ERROR' (dead-letter).</summary>
    internal const int MaxIntentos = 3;

    /// <summary>
    /// Mutex por EndpointID destino (§10.6). La cola se drena por destino y
    /// GetPendingOutboundAsync es un SELECT sin reserva: dos interfaces con el mismo
    /// EndpointID_Destino corriendo en paralelo leerían las mismas filas y entregarían dos
    /// veces el mismo payload. Con el loop serial de antes eso era imposible; con paralelismo
    /// hay que serializar la entrega por destino a propósito.
    /// </summary>
    private readonly ConcurrentDictionary<int, SemaphoreSlim> _porDestino = new();

    private readonly IRepository       _repo;
    private readonly IHttpEngine       _http;
    private readonly AuthProviderFactory _authFactory;
    private readonly ILogger<OutboundDispatcher> _log;
    private readonly IncidenciaRegistrador? _incidencias;

    public OutboundDispatcher(
        IRepository repo,
        IHttpEngine http,
        AuthProviderFactory authFactory,
        ILogger<OutboundDispatcher> log,
        IncidenciaRegistrador? incidencias = null)
    {
        _repo        = repo;
        _http        = http;
        _authFactory = authFactory;
        _log         = log;
        _incidencias = incidencias;
    }

    /// <summary>
    /// Procesa todos los payloads pendientes/reintento hacia el endpoint destino.
    /// Retorna (EnCola, Enviados, FalloResumen): cantidad de payloads encontrados y enviados
    /// exitosamente — el embudo del paso de salida — más un resumen legible de los que NO se
    /// entregaron (HTTP + motivo del destino) o null si no hubo fallos. El orquestador usa ese
    /// resumen para marcar el paso CON_ERRORES y hacerlo interpretable desde /logs/{lote}.
    /// Serializado por destino: ver <see cref="_porDestino"/>.
    /// </summary>
    /// <param name="soloLoteID">
    /// Si tiene valor, solo se drenan los payloads de ese lote (reproceso de legajo, diseño 3.6 paso 3).
    /// Null mantiene el comportamiento de siempre: drena toda la cola del destino.
    /// </param>
    public async Task<(int EnCola, int Enviados, string? FalloResumen)> DispatchAsync(
        IntegrationContext ctx, int endpointIDDestino, string? tenantId = null,
        CancellationToken ct = default, long? stepID = null, string? tenantHeaderNombre = null,
        long? soloLoteID = null)
    {
        var slot = _porDestino.GetOrAdd(endpointIDDestino, _ => new SemaphoreSlim(1, 1));
        await slot.WaitAsync(ct);
        try
        {
            return await DrenarAsync(ctx, endpointIDDestino, tenantId, tenantHeaderNombre, ct, stepID, soloLoteID);
        }
        finally
        {
            slot.Release();
        }
    }

    private async Task<(int EnCola, int Enviados, string? FalloResumen)> DrenarAsync(
        IntegrationContext ctx, int endpointIDDestino, string? tenantId, string? tenantHeaderNombre,
        CancellationToken ct, long? stepID, long? soloLoteID)
    {
        Task<long> IniciarAsync(OutboundPayload payload) => _repo.IniciarDespachoAsync(new OutboundDespacho
        {
            LoteID_Ejecucion = ctx.LoteID, StepID = stepID, OutboundID = payload.OutboundID,
            LoteID_Origen = payload.LoteID, EndpointID_Destino = endpointIDDestino
        }, ct);
        var endpoint = await _repo.GetEndpointAsync(endpointIDDestino, ct)
            ?? throw new InvalidOperationException(
                $"EndpointID destino {endpointIDDestino} no encontrado o inactivo.");

        // ── Modo simulación (dry-run) ────────────────────────────────────────────
        // El disparo manual puede pedir "no enviar" (checkbox Ejecutar payloads = NO).
        // Llega como ctx.Parametros["dryRun"]="true" (ParametrosEjecucion efímero, sin
        // esquema nuevo). Los payloads que el reconcile ya encoló se conservan para
        // inspección (PayloadJSON visible en la cola) pero NO se envían: se marcan
        // SIMULADO, estado terminal fuera de GetPendingOutboundAsync, para que la corrida
        // "en firme" re-encole y despache los frescos sin duplicar estos. Se corta antes
        // de construir headers/auth para no tocar el destino en absoluto.
        if (ctx.EsSimulacion)
        {
            // Una prueba sólo consume su propio lote; los pendientes/reintentos reales quedan intactos.
            var simulados = (await _repo.GetPendingOutboundAsync(endpointIDDestino, ct))
                .Where(p => p.LoteID == ctx.LoteID).ToList();
            foreach (var payload in simulados)
            {
                _log.LogInformation(
                    "[Outbound][SIMULACIÓN] {Nombre} payload {ID} (no enviado): {Json}",
                    endpoint.NombreEndpoint, payload.OutboundID, payload.PayloadJSON);
                var despachoID = await IniciarAsync(payload);
                await _repo.FinalizarDespachoAsync(despachoID, "SIMULADO", "SIMULADO", null,
                    "simulación (dry-run): no enviado", null, ct);
            }
            _log.LogWarning(
                "[Outbound][SIMULACIÓN] {Nombre}: {Count} payloads encolados, 0 enviados (dry-run).",
                endpoint.NombreEndpoint, simulados.Count);
            return (simulados.Count, 0, null);
        }

        // Destino "archivo": URL_Base file:// → se escribe JSON a disco en vez de HTTP.
        var esArchivo = FileDestination.EsRutaArchivo(endpoint.URL_Base);
        var directorio = esArchivo
            ? FileDestination.ResolverDirectorio(endpoint.URL_Base)
            : null;

        // Destino "base de datos": URL_Base sqlserver:// → UPSERT por payload.
        var esSqlServer = !esArchivo && SqlServerDestination.EsSqlServer(endpoint.URL_Base);
        Core.Models.ConfigAuthentication? sqlAuth = null;
        if (esSqlServer)
        {
            // Validación temprana de config (falla el paso con mensaje claro, no payload a payload):
            // tabla destino obligatoria, al menos un mapeo con clave.
            SqlServerDestination.ResolverTablaDestino(endpoint);
            if (endpoint.ColumnMappings.Count == 0)
                throw new InvalidOperationException(
                    $"El endpoint destino {endpoint.NombreEndpoint} (sqlserver://) no tiene " +
                    "Config_EndpointColumnMappings activos (mapeo ruta→columna del payload).");
            if (endpoint.AuthID.HasValue)
                sqlAuth = await _repo.GetAuthAsync(endpoint.AuthID.Value, ct);
        }

        Dictionary<string, string>? headers = null;
        var declaracionesHeaders = new List<KeyValuePair<string, string>>();
        string tenantEfectivo = string.Empty;
        bool tenantAcreditado = false;

        if (!esArchivo && !esSqlServer)
        {
            // Construir headers de auth para el destino
            headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Content-Type"] = "application/json",
                ["Accept"]       = "application/json"
            };

            Core.Models.ConfigAuthentication? auth = null;
            if (endpoint.AuthID.HasValue)
            {
                auth = await _repo.GetAuthAsync(endpoint.AuthID.Value, ct);
                if (auth is not null)
                {
                    var authHeaders = await _authFactory.GetHeadersAsync(auth, ct);
                    declaracionesHeaders.AddRange(authHeaders);
                    foreach (var (k, v) in authHeaders)
                        headers[k] = v;
                }
            }

            // Subscription Key (APIM) y Tenant, igual que el inbound: un destino Visma requiere
            // Ocp-Apim-Subscription-Key + X-Tenant-Id además del Bearer. Sin esto el alta daría 401.
            var subKey = auth?.GetParam("SubscriptionKey");
            if (!string.IsNullOrWhiteSpace(subKey))
                headers[auth!.GetParam("SubscriptionKeyHeader") ?? "Ocp-Apim-Subscription-Key"] = subKey;

            // Nombre del header del tenant: paso → autenticación → 'X-Tenant-Id' (mismo criterio que el inbound).
            var nombreTenantHeader = TenantHeaderResolver.Nombre(tenantHeaderNombre, auth);
            if (!string.IsNullOrWhiteSpace(tenantId))
                headers[nombreTenantHeader] = tenantId;

            // Headers estáticos del endpoint (Config_EndpointHeaders), como en PaginationEngine.
            declaracionesHeaders.AddRange(headers);
            foreach (var h in endpoint.Headers.Where(h => h.EsActivo && !h.EsDinamico))
            {
                declaracionesHeaders.Add(new(h.HeaderNombre, h.HeaderValor));
                headers[h.HeaderNombre] = h.HeaderValor;
            }
            tenantAcreditado = TenantHeaderScope.TryResolve(tenantId,
                nombreTenantHeader, declaracionesHeaders, headers, out tenantEfectivo);
        }

        var todosPendientes = await _repo.GetPendingOutboundAsync(endpointIDDestino, ct);
        var pendientes = soloLoteID is long lote
            ? todosPendientes.Where(p => p.LoteID == lote).ToList()
            : todosPendientes;
        _log.LogInformation("[Outbound] {Count} payloads en cola para {Nombre}.",
            pendientes.Count, endpoint.NombreEndpoint);

        int enviados = 0;
        var fallos = new List<string>();

        for (int i = 0; i < pendientes.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var payload = pendientes[i];
            var despachoID = await IniciarAsync(payload);
            bool transporteCompletado = false;

            try
            {
                if (esArchivo)
                {
                    var ruta = await FileDestination.EscribirAsync(
                        directorio!, payload.OutboundID, payload.PayloadJSON, ct);

                    transporteCompletado = true;
                    await _repo.FinalizarDespachoAsync(despachoID, "ENVIADO", "ENVIADO",
                        null, $"archivo: {ruta}", null, ct);
                    enviados++;
                    continue;
                }

                if (esSqlServer)
                {
                    // UPSERT de una fila por payload; los fallos (conexión o datos) caen
                    // al catch general → REINTENTO/ERROR con la misma semántica que HTTP.
                    var resumen = await SqlServerDestination.EntregarAsync(
                        endpoint, sqlAuth, payload.PayloadJSON, ct);

                    transporteCompletado = true;
                    await _repo.FinalizarDespachoAsync(despachoID, "ENVIADO", "ENVIADO",
                        null, resumen, null, ct);
                    enviados++;
                    continue;
                }

                var url = InterfaceVariableResolver.InterpolarRuta(UrlBuilder.Build(endpoint), payload.PathVariables);
                var response = await _http.SendAsync(
                    url, endpoint.MetodoHTTP, headers!, payload.PayloadJSON, ct);
                transporteCompletado = true;

                if (response.EsExitoso)
                {
                    await _repo.FinalizarDespachoAsync(despachoID, "ENVIADO", "ENVIADO",
                        response.StatusCode, response.Body, null, ct);
                    if (tenantAcreditado && payload.InterfaceID == ctx.InterfaceID && payload.LoteID == ctx.LoteID
                        && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
                        && !string.IsNullOrWhiteSpace(response.Body))
                        ctx.RespuestasConfirmadas.Add(new(ctx.InterfaceID, payload.LoteID, ctx.LoteID,
                            endpointIDDestino, tenantEfectivo, payload.PayloadJSON, response.Body));
                    enviados++;
                }
                else
                {
                    // Marcar para reintento; 'ERROR' (dead-letter) al agotar MaxIntentos.
                    var intento = payload.Intentos + 1;
                    var nuevoEstado = intento >= MaxIntentos ? "ERROR" : "REINTENTO";
                    var detalle = response.ErrorMessage
                        ?? (response.Body is not null
                            ? response.Body[..Math.Min(500, response.Body.Length)]
                            : null);

                    await _repo.FinalizarDespachoAsync(despachoID, "FALLO", nuevoEstado,
                        response.StatusCode, null, detalle, ct);
                    if (nuevoEstado == "ERROR")
                        await RegistrarDestinoRechazadoAsync(ctx, tenantId, endpointIDDestino, payload, detalle ?? $"HTTP {response.StatusCode}");

                    _log.LogWarning(
                        "[Outbound] Payload {ID} → HTTP {Status}. Intento {Intento}/{Max}. Estado: {Estado}.",
                        payload.OutboundID, response.StatusCode, intento, MaxIntentos, nuevoEstado);

                    // Motivo del no-entregado para el resumen del paso (HTTP + mensaje del destino).
                    fallos.Add($"payload {payload.OutboundID} → " +
                        (string.IsNullOrWhiteSpace(detalle) ? $"HTTP {response.StatusCode}"
                                                            : $"HTTP {response.StatusCode}: {Collapse(detalle)}"));
                }
            }
            catch (BrokenCircuitException)
            {
                // Circuito abierto hacia el destino: los payloads NO consumen intentos.
                // Se posponen (quedan PENDIENTE/REINTENTO) hasta que el circuito cierre.
                _log.LogWarning(
                    "[Outbound] Circuito abierto hacia {Nombre}: se posponen {Restantes} payloads.",
                    endpoint.NombreEndpoint, pendientes.Count - i);
                await _repo.FinalizarDespachoAsync(despachoID, "APLAZADO", detalle: "Circuito abierto: sin intento de entrega.", ct: ct);
                for (var j = i + 1; j < pendientes.Count; j++)
                {
                    var aplazadoID = await IniciarAsync(pendientes[j]);
                    await _repo.FinalizarDespachoAsync(aplazadoID, "APLAZADO", detalle: "Circuito abierto: sin intento de entrega.", ct: ct);
                }
                fallos.Add($"{pendientes.Count - i} payload(s) aplazado(s) por circuito abierto");
                break;
            }
            catch (OperationCanceledException)
            {
                throw; // Shutdown del servicio: no marcar el payload.
            }
            catch (Exception ex) when (!transporteCompletado)
            {
                // Fallo de infraestructura (TLS, serialización, etc.): aislar el payload
                // y continuar con el resto de la cola.
                var intento = payload.Intentos + 1;
                var nuevoEstado = intento >= MaxIntentos ? "ERROR" : "REINTENTO";

                _log.LogError(ex,
                    "[Outbound] Payload {ID} falló con excepción. Intento {Intento}/{Max} → {Estado}.",
                    payload.OutboundID, intento, MaxIntentos, nuevoEstado);

                fallos.Add($"payload {payload.OutboundID} → {Collapse(ex.Message)}");

                try
                {
                    await _repo.FinalizarDespachoAsync(despachoID, "FALLO", nuevoEstado,
                        null, null, ex.Message[..Math.Min(500, ex.Message.Length)], ct);
                }
                catch (Exception exUpd)
                {
                    _log.LogError(exUpd,
                        "[Outbound] No se pudo actualizar el estado del payload {ID}.",
                        payload.OutboundID);
                }
                if (nuevoEstado == "ERROR")
                    await RegistrarDestinoRechazadoAsync(ctx, tenantId, endpointIDDestino, payload, ex.Message);
            }
        }

        var falloResumen = fallos.Count > 0
            ? $"{fallos.Count} payload(s) no entregado(s): " + string.Join(" | ", fallos.Take(3))
            : null;
        return (pendientes.Count, enviados, falloResumen);
    }

    /// <summary>
    /// Registra DESTINO_RECHAZADO (O1, diseño 2.5 y 3.2) cuando un payload pasa a ERROR (dead-letter).
    /// El payload no tiene legajo, así que el registro va con Legajo vacío y sin reproceso.
    /// Un fallo del registro no cambia el resultado del despacho.
    /// </summary>
    private async Task RegistrarDestinoRechazadoAsync(
        IntegrationContext ctx, string? tenantId, int endpointIDDestino, OutboundPayload payload, string detalle)
    {
        if (_incidencias is null) return;
        try
        {
            await _incidencias.RegistrarAsync(ctx, tenantId, string.Empty, new IncidenciaBloqueo(
                Dominio: DominioIncidencia.OUTBOUND.ToString(),
                DominioID: null,
                CampoDestino: "OutboundID",
                CampoLogico: null,
                ValorCrudo: payload.OutboundID.ToString(),
                MotivoCodigo: "DESTINO_RECHAZADO",
                Detalle: Collapse(detalle),
                Origen: "OUTBOUND",
                PasoOrden: ctx.PasoOrden,
                PasoNombre: ctx.PasoNombre,
                ReconciliacionID: null,
                EndpointID_Destino: endpointIDDestino,
                CausaDetalle: null,
                CausaPasoOrden: null), CancellationToken.None);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "[Outbound] No se pudo registrar DESTINO_RECHAZADO del payload {ID}.", payload.OutboundID);
        }
    }

    /// <summary>Colapsa saltos/múltiples espacios y recorta para un resumen de error legible en
    /// una sola línea (el DetalleError del destino suele venir como JSON con newlines).</summary>
    static string Collapse(string s)
    {
        var one = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
        return one.Length > 220 ? one[..220] + "…" : one;
    }

}
