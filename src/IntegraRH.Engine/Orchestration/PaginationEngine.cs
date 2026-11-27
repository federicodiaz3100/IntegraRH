using System.Text.Json;
using Microsoft.Extensions.Logging;
using IntegraRH.Core;
using IntegraRH.Core.Enums;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Exceptions;
using IntegraRH.Core.Models;
// Alias para evitar ambigüedad con System.Threading.ExecutionContext
using IntegrationContext = IntegraRH.Core.Models.IntegrationContext;
using IntegraRH.Engine.Auth;
using IntegraRH.Engine.Http;

namespace IntegraRH.Engine.Orchestration;

/// <summary>
/// Motor de paginación e ingesta inbound.
/// Para un endpoint dado:
///   1. Obtiene los headers de autenticación
///   2. Itera páginas hasta completar (IsLastPage, TotalOfPages, cursor vacío)
///   3. Por cada página: HTTP request → extraer array → InsertStagingAsync → log
///   4. Retorna IngestResult con totales
///
/// Soporta GeoVictoria (PAGE_NUMBER + IsLastPage),
/// SAP SuccessFactors OData (OFFSET + $skip/$top),
/// y cualquier endpoint sin paginación (una sola llamada).
/// </summary>
public class PaginationEngine
{
    private readonly IRepository _repo;
    private readonly IExecutionLogger _logger;
    private readonly IHttpEngine _http;
    private readonly AuthProviderFactory _authFactory;
    private readonly ILogger<PaginationEngine> _log;
    private readonly IncidenciaRegistrador? _incidencias;

    public PaginationEngine(
        IRepository repo,
        IExecutionLogger logger,
        IHttpEngine http,
        AuthProviderFactory authFactory,
        ILogger<PaginationEngine> log,
        IncidenciaRegistrador? incidencias = null)
    {
        _incidencias = incidencias;
        _repo = repo;
        _logger = logger;
        _http = http;
        _authFactory = authFactory;
        _log = log;
    }

    /// <summary>
    /// Ejecuta el ingest completo para un endpoint dentro de un lote.
    /// </summary>
    public async Task<IngestResult> IngestAsync(
        IntegrationContext ctx,
        int endpointID,
        CancellationToken ct = default)
        => await IngestAsync(ctx, endpointID, null, false, null, ct: ct);

    /// <summary>
    /// Ejecuta el ingest completo para un endpoint dentro de un lote, con tenant opcional.
    /// Si tenantId no es null, se envía en el header de tenant (nombre según
    /// <see cref="IntegraRH.Core.Models.TenantHeaderResolver"/>) y se registra en cada fila de staging.
    /// Si modoIncremental es true, solo se registran novedades (nuevos + modificados).
    /// Si bodyOverride no es vacío, REEMPLAZA el BodyTemplate del endpoint para esta
    /// ejecución (override a nivel paso de interfaz; ver Config_InterfaceSteps.BodyTemplate).
    /// pasoBase: numeración de los steps de página en Log_ExecutionSteps
    /// (pasoBase + número de página) — el orquestador pasa OrdenPaso*10 del paso
    /// inbound para que el rastro quede en el orden real de ejecución.
    /// </summary>
    public async Task<IngestResult> IngestAsync(
        IntegrationContext ctx,
        int endpointID,
        string? tenantId,
        bool modoIncremental,
        string? bodyOverride = null,
        int pasoBase = 40,
        string? tenantHeaderNombre = null,
        CancellationToken ct = default)
    {
        // ── Cargar configuración del endpoint ─────────────────────────────────
        var endpoint = await _repo.GetEndpointAsync(endpointID, ct)
            ?? throw new InvalidOperationException(
                $"EndpointID {endpointID} no encontrado o inactivo.");

        // Endpoint virtual (SinApi): excluido de TODA captura. No se construyen headers ni se llama HTTP;
        // se devuelve un resultado vacío. La defensa primaria es de configuración (ningún paso INBOUND
        // debería referenciarlo); este guard evita llamar una URL placeholder 'manual://' si llegara a
        // referenciarse. Sus filas de catálogo se cargan por IRepository.CargarCatalogoManualAsync.
        if (endpoint.SinApi)
        {
            _log.LogInformation(
                "[Ingest] Endpoint {Nombre} es virtual (SinApi=1): excluido de captura, se omite la ingesta.",
                endpoint.NombreEndpoint);
            return new IngestResult();
        }

        _log.LogInformation(
            "[Ingest] Endpoint: {Nombre} ({Sistema}) — Paginación: {Paginacion}",
            endpoint.NombreEndpoint, endpoint.SistemaOrigen,
            endpoint.SoportaPaginacion ? endpoint.TipoPaginacionRaw : "NONE");

        // Ruteo del writer por Config_Endpoints.TablaStagingDestino, validado contra la whitelist
        // (anti-inyección: el nombre de tabla NUNCA se interpola en SQL; sólo decide qué writer
        // llamar y lanza fail-closed si el valor configurado no está permitido). 'Staging_Catalogo'
        // → UpsertCatalogoAsync (versión única por endpoint+tenant, delta por clave de negocio);
        // cualquier otro valor permitido → InsertStagingAsync (staging genérico versionado por lote).
        var esCatalogo = StagingSchema.EsTablaCatalogo(endpoint.TablaStagingDestino);

        // ── Construir headers de autenticación ────────────────────────────────
        var declaracionesHeaders = new List<KeyValuePair<string, string>>();
        var authHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Accept"] = "application/json"
        };
        ConfigAuthentication? authConfig = null;
        if (endpoint.AuthID.HasValue)
        {
            authConfig = await _repo.GetAuthAsync(endpoint.AuthID.Value, ct)
                ?? throw new InvalidOperationException(
                    $"AuthID {endpoint.AuthID} no encontrado o inactivo.");
        }
        var nombreTenantHeader = TenantHeaderResolver.Nombre(tenantHeaderNombre, authConfig);

        if (authConfig is not null)
        {
            var authSpecificHeaders = await _authFactory.GetHeadersAsync(authConfig, ct);
            declaracionesHeaders.AddRange(authSpecificHeaders);
            foreach (var (k, v) in authSpecificHeaders)
                authHeaders[k] = v;

            // Subscription Key (ej: Azure API Management que usan algunos entornos de Visma).
            // Se configura en Config_AuthParams: SubscriptionKey (valor) +
            // SubscriptionKeyHeader (nombre del header; default 'Ocp-Apim-Subscription-Key').
            var subKey = authConfig.GetParam("SubscriptionKey");
            if (!string.IsNullOrWhiteSpace(subKey))
            {
                var subKeyHeader = authConfig.GetParam("SubscriptionKeyHeader")
                                   ?? "Ocp-Apim-Subscription-Key";
                authHeaders[subKeyHeader] = subKey;
                _log.LogDebug("[Ingest] Subscription key agregada en header '{Header}'.", subKeyHeader);
            }
        }

        // Tenant (sistemas multi-tenant como Visma). El valor viene del paso de la interfaz
        // (Config_InterfaceSteps.TenantId) y el nombre del header, de la resolución de
        // TenantHeaderResolver (paso → autenticación → 'X-Tenant-Id').
        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            authHeaders[nombreTenantHeader] = tenantId;
            _log.LogDebug("[Ingest] Tenant '{Tenant}' agregado en header '{Header}'.",
                tenantId, nombreTenantHeader);
        }

        // Agregar headers estáticos del endpoint
        declaracionesHeaders.AddRange(authHeaders);
        foreach (var h in endpoint.Headers.Where(h => h.EsActivo && !h.EsDinamico))
        {
            declaracionesHeaders.Add(new(h.HeaderNombre, h.HeaderValor));
            authHeaders[h.HeaderNombre] = h.HeaderValor;
        }
        if (!TenantHeaderScope.TryResolve(tenantId, nombreTenantHeader, declaracionesHeaders, authHeaders, out _))
            throw new InvalidOperationException("El tenant del paso no coincide con los headers efectivos o es ambiguo; no se atribuye el snapshot.");

        // ── Checkpoint incremental (descubrimiento por valor observado) ───────
        // Config_Estructurado: el endpoint declara CheckpointCampo (un NombreCampoDestino de
        // sus mappings) + CheckpointTipo + CheckpointOperador. El motor genera el $filter con el
        // watermark canónico persistido de (interfaz, endpoint) y lo inyecta como parámetro de
        // consulta (combinando con un $filter ya configurado con AND). Cold-start (sin fila) = NO
        // se aplica filtro → trae el universo completo. El endpoint SIEMPRE se marca en ctx (aun
        // en cold-start) para que el orquestador avance su watermark al MAX observado si el lote
        // cierra COMPLETADO. Se opera sobre el objeto endpoint recién cargado (no cacheado), así
        // que UrlBuilder lo ve.
        // En reproceso de un legajo no se aplica el watermark (diseño 3.6, paso 5): la captura es completa.
        if (endpoint.CheckpointHabilitado && !string.IsNullOrWhiteSpace(endpoint.CheckpointCampo) && !ctx.EsReprocesoLegajo)
        {
            // Resolver la columna de staging que contiene el campo-checkpoint (para medir el MAX).
            var mapping = endpoint.FieldMappings.FirstOrDefault(m =>
                m.EsActivo && string.Equals(m.NombreCampoDestino, endpoint.CheckpointCampo,
                    StringComparison.OrdinalIgnoreCase));

            if (mapping is null || string.IsNullOrWhiteSpace(mapping.ColumnaStaging))
            {
                _log.LogWarning(
                    "[Ingest] Checkpoint (iface {Iface}, ep {Ep}): el campo '{Campo}' no está entre los mappings activos del endpoint; no se puede medir el MAX. Se ignora el checkpoint.",
                    ctx.InterfaceID, endpointID, endpoint.CheckpointCampo);
            }
            else
            {
                var tipo = CheckpointValue.TipoEfectivo(endpoint.CheckpointTipo);
                var cp = await _repo.GetCheckpointAsync(ctx.InterfaceID, endpointID, ct);

                if (string.IsNullOrWhiteSpace(cp))
                {
                    _log.LogInformation(
                        "[Ingest] Checkpoint (iface {Iface}, ep {Ep}, {Tipo}): cold-start, sin filtro (trae todo).",
                        ctx.InterfaceID, endpointID, tipo);
                }
                else
                {
                    var expr = CheckpointValue.FormatearFiltro(
                        endpoint.CheckpointCampo!, endpoint.CheckpointOperador, tipo, cp);
                    AplicarFiltroCheckpoint(endpoint, expr);
                    _log.LogInformation(
                        "[Ingest] Checkpoint (iface {Iface}, ep {Ep}, {Tipo}): filtro generado → {Expr}.",
                        ctx.InterfaceID, endpointID, tipo, expr);
                }

                ctx.EndpointsConCheckpoint[endpointID] = (mapping.ColumnaStaging, tipo);
            }
        }

        // ── Inicializar estado de paginación ──────────────────────────────────
        var result = new IngestResult();
        int paginaActual = endpoint.PaginaInicial;
        int? totalPaginas = null;
        bool esUltimaPagina = false;
        string? cursor = null;
        int erroresConsecutivos = 0;
        const int MaxErroresConsecutivos = 3; // abortar si hay 3 errores seguidos del mismo tipo
        // Se vuelve false si alguna página se omite (SIMULACIÓN), da 404 o errora: una captura
        // incompleta NO debe retirar códigos del catálogo (faltaron claves que sí existen).
        bool capturaCompleta = true;
        var clavesCatalogo = new HashSet<string>(StringComparer.Ordinal);
        int? totalCatalogo = null;
        int? paginasCatalogo = null;

        do
        {
            ct.ThrowIfCancellationRequested();

            // ── Log inicio de página ──────────────────────────────────────────
            var paginacionID = await _logger.IniciarPaginaAsync(
                ctx.LoteID, endpointID, paginaActual, totalPaginas, ct);

            var stepID = await _logger.IniciarPasoAsync(
                ctx.LoteID, pasoBase + paginaActual,
                $"INBOUND_PAGE_{paginaActual}",
                $"{endpoint.MetodoHTTP} {endpoint.NombreEndpoint} página {paginaActual}", ct);

            // ── Construir URL con parámetros de paginación ────────────────────
            // Se resuelven primero los {{param:clave}} de los parámetros de corrida a demanda
            // del ctx y DESPUÉS los {{collect:...}}: así un collect cuyo filtro embeba
            // {{param:empleado}} (p. ej. leer el idVisma por fileNumber del legajo) ve el
            // valor ya sustituido. Al revés, el filtro del collect no resolvería el param.
            var urlBase = TemplateResolver.ResolverParametros(
                UrlBuilder.Build(endpoint, paginaActual, cursor), ctx.Parametros);
            string url;
            string? requestBody = null;
            bool resolviendoVariables = false;
            try
            {
                var variables = new InterfaceVariableResolver(_repo, ctx, tenantId);
                url = await TemplateResolver.ResolverCollectAsync(urlBase, _repo, ct, ctx.LoteID);
                resolviendoVariables = true;
                url = await variables.ResolverUrlAsync(url, ct);
                resolviendoVariables = false;
                var bodyTemplate = string.IsNullOrWhiteSpace(bodyOverride) ? endpoint.BodyTemplate : bodyOverride;
                if (!string.IsNullOrEmpty(bodyTemplate))
                {
                    requestBody = await TemplateResolver.ResolverAsync(
                        bodyTemplate, endpoint, paginaActual, _repo, ctx.Parametros, ct, ctx.LoteID);
                    resolviendoVariables = true;
                    (requestBody, _) = await variables.ResolverJsonAsync(requestBody, ct: ct);
                    resolviendoVariables = false;
                }
            }
            catch (VariableNoDisponibleException ex)
            {
                var esperado = ctx.EsSimulacion && ex.Pendiente;
                ctx.HuboErroresValidacion |= !esperado;
                if (!esperado) result.PaginasError++;
                await _logger.FinalizarPaginaAsync(paginacionID, esperado ? "OMITIDO" : "ERROR",
                    detalleError: ex.Message, ct: ct);
                await _logger.FinalizarPasoAsync(stepID, esperado ? "OMITIDO" : "CON_ERRORES",
                    detalleError: ex.Message, bloqueosValidacion: esperado ? 0 : 1, ct: ct);
                _log.LogWarning("[Ingest] '{Ep}' no ejecutado: {Motivo}", endpoint.NombreEndpoint, ex.Message);
                // I1 (diseño 3.8): no se escribe fila aquí. La causa se guarda para que el transform que encuentre
                // la fuente vacía la consuma, o para que se escriba como incidencia al cerrar el lote.
                ctx.CausasIngesta[endpointID] = new CausaIngesta(
                    ex.Nombre, ex.CodigoMotivo ?? (ex.Pendiente ? "DATO_PENDIENTE" : "VALOR_INVALIDO"),
                    ctx.PasoOrden, ctx.PasoNombre, ex.Message, false);
                capturaCompleta = false;
                break;
            }
            catch (ColeccionVaciaException ex)
            {
                // I3 (diseño 3.9): el collect no tiene valores y la plantilla no usa @oreq ni @quote.
                // Se registra COLECCION_VACIA con el legajo de la corrida y la página queda en ERROR.
                result.PaginasError++;
                capturaCompleta = false;
                await _logger.FinalizarPaginaAsync(paginacionID, "ERROR", detalleError: ex.Message, ct: ct);
                await _logger.FinalizarPasoAsync(stepID, "CON_ERRORES", detalleError: ex.Message, bloqueosValidacion: 1, ct: ct);
                _log.LogWarning("[Ingest] '{Ep}': colección vacía en el collect: {Motivo}", endpoint.NombreEndpoint, ex.Message);
                await RegistrarColeccionVaciaAsync(ctx, tenantId, endpoint.NombreEndpoint, ex.Message, ct);
                break;
            }
            catch (AltaIdPendienteException ex) when (ctx.EsSimulacion)
            {
                // SIMULACIÓN de un legajo NUEVO: el id de Visma recién nace al enviar el alta,
                // que en dry-run NO se envió. Este subdominio no es previsualizable: se OMITE el
                // inbound (staging vacío, paso OMITIDO) en vez de abortar el lote.
                _log.LogWarning(
                    "[Ingest][SIMULACIÓN] '{Ep}' omitido: {Msg}", endpoint.NombreEndpoint, ex.Message);

                var stagingOmitido = await EscribirStagingAsync(
                    esCatalogo, endpointID, ctx.LoteID, "[]", tenantId, modoIncremental, ct);

                await _logger.FinalizarPaginaAsync(
                    paginacionID, "OMITIDO", detalleError: "omitido en simulación (id del alta pendiente)",
                    auditoria: stagingOmitido, ct: ct);
                await _logger.FinalizarPasoAsync(
                    stepID, "OMITIDO", detalleError: "omitido en simulación (id del alta pendiente)",
                    auditoria: stagingOmitido, ct: ct);
                capturaCompleta = false;
                break;
            }
            catch (Exception ex) when (resolviendoVariables && ex is not OperationCanceledException)
            {
                result.PaginasError++;
                ctx.HuboErroresValidacion = true;
                capturaCompleta = false;
                await _logger.FinalizarPaginaAsync(paginacionID, "ERROR", detalleError: ex.Message, ct: ct);
                await _logger.FinalizarPasoAsync(stepID, "ERROR", detalleError: ex.Message, ct: ct);
                _log.LogWarning("[Ingest] Plantilla de '{Ep}' inválida: {Motivo}", endpoint.NombreEndpoint, ex.Message);
                break;
            }
            _log.LogDebug("[Ingest] Página {Pagina}/{Total} → {Url}",
                paginaActual, totalPaginas?.ToString() ?? "?", url);

            try
            {
                // ── Ejecutar HTTP request ─────────────────────────────────────
                var response = await _http.SendAsync(
                    url, endpoint.MetodoHTTP, authHeaders, requestBody, ct);

                if (!response.EsExitoso)
                {
                    // 401/403: error de auth → no tiene sentido continuar
                    if (response.StatusCode is 401 or 403)
                        throw new UnauthorizedAccessException(
                            $"[Ingest] HTTP {response.StatusCode} en {endpoint.NombreEndpoint}. " +
                            $"Verificar credenciales en Config_Authentication.");

                    // 404 en la PRIMERA página de un GET: varias APIs sinalizan "el sub-recurso
                    // no tiene elementos" con 404 en lugar de un array vacío (p. ej. Visma
                    // /employees/{id}/relatives responde 404 cuando el empleado no tiene
                    // familiares). Se interpreta como colección vacía —no como error de ingest—:
                    // se registran 0 registros y se corta aquí la paginación, de modo que el
                    // reconcile vea un destino sin datos y clasifique el origen como alta (C6/C1).
                    // Un 404 en una página posterior, o en un método que no sea GET, sí es un
                    // fallo real y se propaga como error (para no enmascarar endpoints mal
                    // configurados).
                    if (response.StatusCode == 404
                        && endpoint.MetodoHTTP.Equals("GET", StringComparison.OrdinalIgnoreCase)
                        && paginaActual == endpoint.PaginaInicial)
                    {
                        // Guardia M1: con la marca del endpoint, el 404 es lectura fallida del lote.
                        if (endpoint.Tratar404ComoFallida)
                            ctx.EndpointsConLecturaFallida.Add(endpointID);
                        // Colección vacía confirmada: el endpoint sí se leyó (aunque capturaCompleta quede en false).
                        ctx.EndpointsLeidos.Add(endpointID);

                        _log.LogWarning(
                            "[Ingest] HTTP 404 en '{Ep}' (primera página) — interpretado como colección vacía (0 registros).",
                            endpoint.NombreEndpoint);

                        var stagingVacio = await EscribirStagingAsync(
                            esCatalogo, endpointID, ctx.LoteID, "[]", tenantId, modoIncremental, ct);

                        await _logger.FinalizarPaginaAsync(
                            paginacionID, "COMPLETADO", 0, null, 0,
                            response.StatusCode, null, stagingVacio, ct);

                        await _logger.FinalizarPasoAsync(
                            stepID, "EXITO", 0, response.StatusCode, null, stagingVacio, ct: ct);

                        result.PaginasOK++;
                        erroresConsecutivos = 0;
                        capturaCompleta = false;
                        break;
                    }

                    throw new HttpRequestException(
                        $"HTTP {response.StatusCode}: {response.ErrorMessage ?? response.Body[..Math.Min(200, response.Body.Length)]}");
                }

                // ── Parsear respuesta JSON ─────────────────────────────────────
                using var doc = JsonDocument.Parse(response.Body);
                var root = doc.RootElement;

                // En catálogos, metadatos ausentes o cambiantes no prueban completitud.
                if (esCatalogo)
                {
                    if (!string.IsNullOrWhiteSpace(endpoint.JSONPath_TotalRegistros))
                    {
                        if (!int.TryParse(JsonExtractor.GetValue(root, endpoint.JSONPath_TotalRegistros), out var total)
                            || total < 0 || (totalCatalogo.HasValue && totalCatalogo != total))
                            throw new InvalidOperationException("Total de catálogo ausente, inválido o cambiante.");
                        totalCatalogo = total;
                    }
                    if (!string.IsNullOrWhiteSpace(endpoint.JSONPath_TotalPaginas))
                    {
                        if (!int.TryParse(JsonExtractor.GetValue(root, endpoint.JSONPath_TotalPaginas), out var paginas)
                            || paginas < 0 || (paginasCatalogo.HasValue && paginasCatalogo != paginas))
                            throw new InvalidOperationException("Total de páginas de catálogo ausente, inválido o cambiante.");
                        paginasCatalogo = paginas;
                    }
                    if (endpoint.SoportaPaginacion && endpoint.TipoPaginacion == TipoPaginacion.PageNumber
                        && !string.IsNullOrWhiteSpace(endpoint.JSONPath_PaginaActual)
                        && (!int.TryParse(JsonExtractor.GetValue(root, endpoint.JSONPath_PaginaActual), out var actual)
                            || actual != paginaActual))
                        throw new InvalidOperationException("La API no devolvió la página solicitada del catálogo.");
                }

                // Extraer metadata de paginación
                if (!string.IsNullOrEmpty(endpoint.JSONPath_TotalPaginas))
                {
                    var tp = JsonExtractor.GetValue(root, endpoint.JSONPath_TotalPaginas);
                    if (int.TryParse(tp, out var tpInt)) totalPaginas = tpInt;
                }

                if (!string.IsNullOrEmpty(endpoint.JSONPath_TotalRegistros))
                {
                    var tr = JsonExtractor.GetValue(root, endpoint.JSONPath_TotalRegistros);
                    if (int.TryParse(tr, out var trInt))
                    {
                        result.TotalReportadoApi = trInt;
                        // Cuando la API devuelve el TOTAL DE REGISTROS (no de páginas),
                        // calcular TotalPaginas = ceil(totalRegistros / tamañoPágina).
                        // Aplica tanto a OFFSET (SF OData __count) como a PAGE_NUMBER
                        // (Visma $.quantity) — ambos informan registros, no páginas, y
                        // no traen flag IsLastPage, así que esta es la condición de parada.
                        if ((endpoint.TipoPaginacion == Core.Enums.TipoPaginacion.Offset
                             || endpoint.TipoPaginacion == Core.Enums.TipoPaginacion.PageNumber)
                            && !totalPaginas.HasValue
                            && endpoint.TamanoPagina.HasValue
                            && endpoint.TamanoPagina.Value > 0)
                        {
                            totalPaginas = (int)Math.Ceiling((double)trInt / endpoint.TamanoPagina.Value);
                            _log.LogInformation("[Ingest] Total registros: {Total} → {Paginas} páginas de {Size}.",
                                trInt, totalPaginas, endpoint.TamanoPagina.Value);
                        }
                    }
                }

                esUltimaPagina = JsonExtractor.IsLastPage(root, endpoint.JSONPath_EsUltimaPagina);

                if (!string.IsNullOrEmpty(endpoint.JSONPath_CursorSiguiente))
                    cursor = JsonExtractor.GetValue(root, endpoint.JSONPath_CursorSiguiente);

                // ── Extraer array de datos e insertar en staging ──────────────
                var dataJson = JsonExtractor.ExtractDataArray(root, endpoint.JSONPath_NodosDatos);
                if (esCatalogo)
                {
                    var datos = JsonExtractor.NavigatePath(root, endpoint.JSONPath_NodosDatos);
                    if (datos is null || datos.Value.ValueKind != JsonValueKind.Array)
                        throw new InvalidOperationException("La captura de catálogo requiere un array explícito.");
                    var claves = endpoint.FieldMappings.Where(m => m.EsActivo && m.EsClaveNegocio).ToArray();
                    if (claves.Length == 0)
                        throw new InvalidOperationException("El catálogo no declara clave de negocio.");
                    foreach (var fila in datos.Value.EnumerateArray())
                    {
                        var partes = claves.Select(m => JsonExtractor.GetValue(fila, m.JSON_Path)).ToArray();
                        if (partes.Any(string.IsNullOrWhiteSpace)
                            || !clavesCatalogo.Add(string.Join("||", partes)))
                            throw new InvalidOperationException("Identidad de catálogo vacía o duplicada entre páginas.");
                    }
                    if (endpoint.SoportaPaginacion && !totalPaginas.HasValue
                        && string.IsNullOrWhiteSpace(endpoint.JSONPath_EsUltimaPagina)
                        && endpoint.TipoPaginacion != TipoPaginacion.Cursor)
                        throw new InvalidOperationException("Catálogo paginado sin condición de terminación verificable.");
                    var termina = !endpoint.SoportaPaginacion || esUltimaPagina
                        || (totalPaginas.HasValue && (long)paginaActual - endpoint.PaginaInicial + 1 >= totalPaginas.Value)
                        || (endpoint.TipoPaginacion == TipoPaginacion.Cursor && string.IsNullOrEmpty(cursor));
                    if (totalCatalogo.HasValue && (clavesCatalogo.Count > totalCatalogo.Value
                        || (termina && clavesCatalogo.Count != totalCatalogo.Value)))
                        throw new InvalidOperationException("La cantidad de claves capturadas no coincide con el total del catálogo.");
                    if (!termina && datos.Value.GetArrayLength() == 0)
                        throw new InvalidOperationException("Página vacía antes del final del catálogo.");
                }
                var staging = await EscribirStagingAsync(
                    esCatalogo, endpointID, ctx.LoteID, dataJson, tenantId, modoIncremental, ct);

                int registros = staging.Insertados;
                result.TotalRegistros += registros;         // filas realmente insertadas
                result.Auditoria = result.Auditoria.Sumar(staging); // desglose acumulado

                _log.LogInformation(
                    "[Ingest] Página {Pagina}/{Total} → {Recibidos} recibidos, {Nuevos} nuevos, {Mod} modificados, {Sin} sin cambios.",
                    paginaActual, totalPaginas?.ToString() ?? "?",
                    staging.Recibidos, staging.Nuevos, staging.Modificados, staging.SinCambios);

                // ── Log fin de página ─────────────────────────────────────────
                await _logger.FinalizarPaginaAsync(
                    paginacionID, "COMPLETADO", registros,
                    totalPaginas, result.TotalReportadoApi,
                    response.StatusCode, null, staging, ct);

                await _logger.FinalizarPasoAsync(
                    stepID, "EXITO", registros, response.StatusCode, null, staging, ct: ct);

                result.PaginasOK++;
                erroresConsecutivos = 0; // reset al tener éxito
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                capturaCompleta = false;
                result.PaginasError++;
                erroresConsecutivos++;
                _log.LogError(ex, "[Ingest] Error en página {Pagina}: {Msg}",
                    paginaActual, ex.Message);

                await _logger.FinalizarPaginaAsync(
                    paginacionID, "ERROR", 0, null, null, null, ex.Message, null, ct);

                await _logger.FinalizarPasoAsync(
                    stepID, "ERROR", 0, null, ex.Message, null, ct: ct);

                // Si es error de auth, abortar todo el ingest
                if (ex is UnauthorizedAccessException) throw;

                // Un catálogo incompleto se detiene sin retirar ausentes ni seguir acumulando páginas.
                if (esCatalogo) break;

                // Si hay demasiados errores consecutivos (ej: 400 persistente), abortar
                if (erroresConsecutivos >= MaxErroresConsecutivos)
                {
                    _log.LogError("[Ingest] {N} errores consecutivos — abortando paginación para evitar loop infinito.", erroresConsecutivos);
                    break;
                }

                // Para otros errores, continuar con la siguiente página
                _log.LogWarning("[Ingest] Continuando con página {Sig}...", paginaActual + 1);
            }

            // ── Decidir si continuar paginando ────────────────────────────────
            if (!endpoint.SoportaPaginacion) break;

            if (esUltimaPagina)
            {
                _log.LogDebug("[Ingest] IsLastPage=true → fin de paginación.");
                break;
            }

            if (totalPaginas.HasValue && (long)paginaActual - endpoint.PaginaInicial + 1 >= totalPaginas.Value)
            {
                _log.LogDebug("[Ingest] Página {P} de {T} → fin de paginación.",
                    paginaActual, totalPaginas);
                break;
            }

            if (endpoint.TipoPaginacion == TipoPaginacion.Cursor && string.IsNullOrEmpty(cursor))
            {
                _log.LogDebug("[Ingest] Cursor vacío → fin de paginación.");
                break;
            }

            paginaActual++;

        } while (true);

        // Catálogo: baja lógica de las filas AUTO que la captura completa no incluyó. Sólo tras una
        // ingesta completa (sin páginas omitidas/404/error) para no retirar claves de una página que
        // no llegó. Las filas MANUAL nunca se retiran. (El upsert ya marcó las filas vistas con el loteID.)
        if (esCatalogo && capturaCompleta)
        {
            var retirados = await _repo.RetirarCatalogoAusentesAsync(endpointID, tenantId, ctx.LoteID, ct);
            if (retirados > 0)
                _log.LogInformation(
                    "[Ingest][Catálogo] {Ep}: {N} código(s) AUTO dados de baja lógica (ausentes en la captura).",
                    endpoint.NombreEndpoint, retirados);
        }

        // Lectura incompleta: el lado derecho de una reconciliación no puede tomarse como
        // "no existe en destino" (guardia M1, ReconcileTransform).
        if (result.TieneErrores)
            ctx.EndpointsConLecturaFallida.Add(endpointID);
        else if (capturaCompleta)
            ctx.EndpointsLeidos.Add(endpointID);

        result.TotalPaginas = totalPaginas;
        // Regla H1 (diseño 3.1): el orquestador usa este valor para decidir si el paso de ingesta cuenta como completado.
        result.CapturaCompleta = capturaCompleta;
        return result;
    }

    /// <summary>Registra COLECCION_VACIA (I3, diseño 3.9). Nunca lanza: un fallo del registro no cambia la ingesta.</summary>
    private async Task RegistrarColeccionVaciaAsync(
        IntegrationContext ctx, string? tenantId, string nombreEndpoint, string detalle, CancellationToken ct)
    {
        if (_incidencias is null) return;
        try
        {
            var cfg = await _repo.GetIncidenciaInterfaceConfigAsync(ctx.InterfaceID, ct);
            var legajo = !string.IsNullOrWhiteSpace(cfg?.ParametroLegajo)
                && ctx.Parametros.TryGetValue(cfg.ParametroLegajo, out var valor)
                ? valor.Trim()
                : string.Empty;
            await _incidencias.RegistrarAsync(ctx, tenantId, legajo, new IncidenciaBloqueo(
                Dominio: DominioIncidencia.VARIABLE.ToString(),
                DominioID: null,
                CampoDestino: nombreEndpoint,
                CampoLogico: null,
                ValorCrudo: detalle,
                MotivoCodigo: "COLECCION_VACIA",
                Detalle: detalle,
                Origen: "INBOUND",
                PasoOrden: ctx.PasoOrden,
                PasoNombre: ctx.PasoNombre,
                ReconciliacionID: null,
                EndpointID_Destino: null,
                CausaDetalle: null,
                CausaPasoOrden: null), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "[Ingest] No se pudo registrar COLECCION_VACIA de '{Ep}'.", nombreEndpoint);
        }
    }

    /// <summary>
    /// Rutea la escritura de una página de datos al writer correcto según TablaStagingDestino:
    /// catálogo (<see cref="IRepository.UpsertCatalogoAsync"/>, delta por clave de negocio, sin lote) o
    /// staging genérico (<see cref="IRepository.InsertStagingAsync"/>, versionado por lote). El nombre de
    /// tabla ya fue validado contra la whitelist al cargar el endpoint; aquí sólo se ramifica.
    /// </summary>
    private Task<StagingResult> EscribirStagingAsync(
        bool esCatalogo, int endpointID, long loteID, string dataJson,
        string? tenantId, bool modoIncremental, CancellationToken ct)
        => esCatalogo
            ? _repo.UpsertCatalogoAsync(endpointID, tenantId, dataJson, loteID, ct)
            : _repo.InsertStagingAsync(endpointID, loteID, dataJson, tenantId, modoIncremental, ct);

    /// <summary>
    /// Inyecta la expresión de filtro del checkpoint como parámetro de consulta <c>$filter</c>
    /// sobre el objeto endpoint (mutación local, no persistida). Si el endpoint ya define un
    /// <c>$filter</c> activo en <see cref="ConfigEndpoint.Params"/>, se combina con <c> and </c>;
    /// si no, se agrega como parámetro nuevo. UrlBuilder lo escapará al construir la URL.
    /// </summary>
    private static void AplicarFiltroCheckpoint(ConfigEndpoint endpoint, string expr)
    {
        var existente = endpoint.Params.FirstOrDefault(p =>
            p.EsActivo && !p.EsDinamico &&
            string.Equals(p.NombreParametro, "$filter", StringComparison.OrdinalIgnoreCase));

        if (existente is not null && !string.IsNullOrWhiteSpace(existente.ValorParametro))
            existente.ValorParametro = $"{existente.ValorParametro} and {expr}";
        else if (existente is not null)
            existente.ValorParametro = expr;
        else
            endpoint.Params.Add(new ConfigEndpointParam
            {
                EndpointID = endpoint.EndpointID,
                NombreParametro = "$filter",
                ValorParametro = expr,
                EsDinamico = false,
                EsActivo = true,
            });
    }
}
