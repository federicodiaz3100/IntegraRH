using IntegraRH.Core.Interfaces;

namespace IntegraRH.Core.Models;

/// <summary>
/// Contexto de ejecución de un lote.
/// Renombrado como IntegrationContext para evitar ambigüedad
/// con System.Threading.ExecutionContext.
/// </summary>
public class IntegrationContext
{
    public long   LoteID          { get; set; }
    public int    InterfaceID     { get; set; }
    public string NombreInterface { get; set; } = string.Empty;
    public string SistemaOrigen   { get; set; } = string.Empty;
    public string HostEjecucion   { get; set; } = Environment.MachineName;
    public DateTime FechaInicio   { get; set; } = DateTime.UtcNow;
    public int TotalRegistros     { get; set; } = 0;

    /// <summary>Desglose de auditoría acumulado del lote (recibidos/nuevos/modificados/sin-cambios).</summary>
    public StagingResult Auditoria { get; set; } = StagingResult.Vacio;

    /// <summary>Cantidad de páginas con error acumuladas en el lote.</summary>
    public int PaginasConError { get; set; } = 0;

    /// <summary>
    /// Expresión de filtro del paso CONSOLIDATE_TRANSFORM en ejecución
    /// (Config_InterfaceSteps.Filtro). La carga el orquestador antes de invocar
    /// al handler; el transform la evalúa sobre los campos de cada entidad
    /// consolidada. Null/vacío = sin filtro.
    /// </summary>
    public string? FiltroPaso { get; set; }

    /// <summary>
    /// Tenant del paso en ejecución (Config_InterfaceSteps.TenantId). Lo carga el
    /// orquestador antes de invocar al handler. El transform de reconciliación lo usa
    /// para acotar el conjunto DERECHA a ese tenant (correlación tenant-scoped, C12).
    /// Null = sin acotar (sistema no multi-tenant o un solo tenant en el lote).
    /// </summary>
    public string? TenantPaso { get; set; }

    /// <summary>
    /// Reconciliación (Config_Reconciliaciones.ReconciliacionID) que debe ejecutar el paso
    /// CONSOLIDATE_TRANSFORM 'Reconcile' en curso (Config_InterfaceSteps.ReconciliacionID). Lo
    /// carga el orquestador antes de invocar al handler. Null = el handler resuelve la única
    /// reconciliación activa de la interfaz (retrocompatible con interfaces de una sola).
    /// </summary>
    public int? ReconciliacionID { get; set; }

    /// <summary>True si algún paso de ingest tuvo páginas con error (para marcar el lote CON_ERRORES).</summary>
    public bool HuboErroresIngest { get; set; } = false;

    /// <summary>
    /// True si algún paso de salida (dispatch) dejó payloads sin entregar (REINTENTO/ERROR). Eleva
    /// el lote a CON_ERRORES: un lote que no entregó nada al destino NO debe pintarse COMPLETADO en
    /// verde (sería engañoso en el Dashboard). En simulación no aplica (no se envía, falloResumen null).
    /// </summary>
    public bool HuboErroresOutbound { get; set; } = false;
    public bool HuboErroresValidacion { get; set; }

    /// <summary>
    /// Endpoints cuya lectura INBOUND tuvo al menos una página con error en este lote (HTTP no
    /// exitoso, excepción o página no procesable). Su foto está incompleta: una reconciliación que
    /// usa ese endpoint como lado derecho no puede clasificar ausencias (C1/C6) sin riesgo de alta
    /// duplicada. Lo llena el motor de paginación; no se persiste entre lotes.
    /// </summary>
    public HashSet<int> EndpointsConLecturaFallida { get; } = new();
    /// <summary>
    /// Endpoints INBOUND cuya lectura en este lote terminó completa, o cuyo GET primera página
    /// devolvió 404 (colección vacía). Una página omitida en simulación no cuenta. Lo llena el
    /// motor de paginación; no se persiste entre lotes.
    /// </summary>
    public HashSet<int> EndpointsLeidos { get; } = new();

    /// <summary>No se persiste ni se comparte entre corridas: solo respuestas confirmadas por el dispatcher.</summary>
    public List<RespuestaOutboundConfirmada> RespuestasConfirmadas { get; } = new();

    /// <summary>Resultado del padre en esta corrida; null significa evaluado con candidatos válidos.</summary>
    public Dictionary<int, string?> ResultadosReconciliacion { get; } = new();

    public string? MotivoDependencia(int? reconciliacionID)
    {
        if (reconciliacionID is not int id) return null;
        return ResultadosReconciliacion.TryGetValue(id, out var motivo)
            ? motivo : $"La reconciliación requerida {id} no fue evaluada en este lote.";
    }

    /// <summary>
    /// Endpoints con descubrimiento incremental habilitado (<c>CheckpointHabilitado</c>) que el
    /// ingest procesó en este lote. Valor = la columna de staging que contiene el campo-checkpoint
    /// (resuelta del mapping) y su tipo, para que el orquestador, al cerrar el lote en COMPLETADO,
    /// avance el watermark al MAX efectivamente observado. Endpoints sin checkpoint no entran acá.
    /// Clave = EndpointID.
    /// </summary>
    public Dictionary<int, (string Columna, string Tipo)> EndpointsConCheckpoint { get; } = new();

    /// <summary>Cancellation token para permitir cancelación limpia del lote.</summary>
    public CancellationToken CancellationToken { get; set; } = CancellationToken.None;

    /// <summary>
    /// Parámetros de corrida a demanda inyectados en el disparo manual (Web) y consumidos por
    /// el Orchestrator al abrir el lote desde <c>Config_Interfaces.ParametrosEjecucion</c>. El
    /// TemplateResolver los usa para resolver <c>{{param:clave}}</c> en URLs y bodies. Vacío en
    /// corridas programadas. Es por-corrida: no se persiste entre lotes.
    /// </summary>
    public IReadOnlyDictionary<string, string> Parametros { get; set; } =
        new System.Collections.Generic.Dictionary<string, string>();

    /// <summary>
    /// True si el disparo manual pidió SIMULACIÓN (clave efímera <c>dryRun=true</c> en
    /// <see cref="Parametros"/>). Bajo simulación el dispatcher no envía payloads (los marca
    /// SIMULADO) y los pasos que dependen de un id generado por un alta aún no enviado se
    /// omiten en vez de abortar el lote.
    /// </summary>
    public bool EsSimulacion =>
        Parametros.TryGetValue("dryRun", out var v)
        && v.Equals("true", StringComparison.OrdinalIgnoreCase);

    // ── Incidencias (diseño 3.1) ──────────────────────────────────────────────

    /// <summary>Orden del paso en ejecución (Config_InterfaceSteps.OrdenPaso). Lo fija el orquestador antes de cada paso.</summary>
    public int PasoOrden { get; set; }

    /// <summary>Tipo del paso en ejecución (ConfigInterfaceStep.TipoPasoRaw), por ejemplo INBOUND_API.</summary>
    public string PasoNombre { get; set; } = string.Empty;

    /// <summary>
    /// Claves de incidencia que la corrida intentó registrar. Una clave entra antes de escribir, así un fallo
    /// de escritura no cierra la incidencia por error en el reproceso.
    /// </summary>
    public HashSet<string> ClavesIncidenciaRegistradas { get; } = new();

    /// <summary>Órdenes de paso evaluados sin error (regla H1, diseño 3.1).</summary>
    public HashSet<int> PasosCompletadosOk { get; } = new();

    /// <summary>Pares (paso, legajo) que el paso decidió para un legajo (F-1, diseño 3.1).</summary>
    public HashSet<(int PasoOrden, string Legajo)> LegajosEvaluados { get; } = new();

    /// <summary>Causas de ingesta por variable pendiente, por EndpointID (diseño 3.8).</summary>
    public Dictionary<int, CausaIngesta> CausasIngesta { get; } = new();

    /// <summary>True si la corrida es un reproceso de un solo legajo (ParametrosEjecucion reprocesoLegajo=true).</summary>
    public bool EsReprocesoLegajo { get; set; }

    /// <summary>Legajo del reproceso, con Trim() aplicado.</summary>
    public string? LegajoReproceso { get; set; }

    /// <summary>Tenant del reproceso. Vacío cuando la corrida no tiene tenant.</summary>
    public string? TenantReproceso { get; set; }
}

/// <summary>
/// Resultado de la ejecución de un paso individual.
/// </summary>
public class StepResult
{
    public bool    Exitoso             { get; set; }
    public int     BloqueosValidacion  { get; set; }
    public bool    Omitido             { get; set; }
    public int     RegistrosAfectados  { get; set; } = 0;
    public int?    HTTP_StatusCode     { get; set; }
    public string? DetalleError        { get; set; }

    /// <summary>Contadores de embudo del paso (transform/salida): qué entró, qué salió
    /// y qué se descartó (filtro). Null = el tipo de paso no los reporta.</summary>
    public int?    RegistrosEntrada     { get; set; }
    public int?    RegistrosSalida      { get; set; }
    public int?    RegistrosDescartados { get; set; }

    /// <summary>Desglose de lo que entró, para que el embudo cierre sin tener que leer el log:
    /// entregados como novedad / como modificación / no entregados (sin cambio u omitidos).
    /// Null = el handler no reporta este desglose (no se pisa lo que traiga la auditoría).</summary>
    public int?    RegistrosNuevos      { get; set; }
    public int?    RegistrosModificados { get; set; }
    public int?    RegistrosSinCambios  { get; set; }

    /// <summary>Resumen legible que el orquestador anexa al <c>ContextoPayload</c> del paso
    /// (p. ej. el conteo por clase de reconciliación y los no-tocar). Null = no anexa nada.</summary>
    public string? ResumenPaso          { get; set; }

    public static StepResult Ok(int registros = 0, int? httpStatus = null) =>
        new() { Exitoso = true, RegistrosAfectados = registros, HTTP_StatusCode = httpStatus };

    public static StepResult Fail(string error, int? httpStatus = null) =>
        new() { Exitoso = false, DetalleError = error, HTTP_StatusCode = httpStatus };
}

/// <summary>
/// Resultado de un ingest paginado completo.
/// </summary>
public class IngestResult
{
    public int  PaginasOK        { get; set; } = 0;
    public int  PaginasError     { get; set; } = 0;
    public int? TotalPaginas     { get; set; }
    /// <summary>Filas realmente insertadas en staging (en incremental: solo novedades).</summary>
    public int  TotalRegistros   { get; set; } = 0;
    /// <summary>Total de registros reportado por la API ($.quantity, __count). Informativo, para logs/progreso.</summary>
    public int? TotalReportadoApi { get; set; }
    /// <summary>Desglose de auditoría acumulado del ingest (recibidos/nuevos/modificados/sin-cambios).</summary>
    public StagingResult Auditoria { get; set; } = StagingResult.Vacio;
    public bool TieneErrores     => PaginasError > 0;

    /// <summary>
    /// True si la captura del endpoint terminó completa (ninguna variable omitió páginas). Lo usa el orquestador
    /// para decidir si el paso de ingesta entra en PasosCompletadosOk (diseño 3.1, regla H1).
    /// </summary>
    public bool CapturaCompleta { get; set; } = false;
}

/// <summary>
/// Respuesta HTTP normalizada que devuelve el HttpEngine.
/// </summary>
public class HttpResponse
{
    public int    StatusCode    { get; set; }
    public string Body          { get; set; } = string.Empty;
    public bool   EsExitoso     => StatusCode >= 200 && StatusCode < 300;
    public string? ErrorMessage { get; set; }
}
