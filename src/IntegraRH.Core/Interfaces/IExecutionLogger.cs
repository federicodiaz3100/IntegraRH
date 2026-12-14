using IntegraRH.Core.Models;

namespace IntegraRH.Core.Interfaces;

/// <summary>
/// Logger de ejecución: registra el progreso en Log_ExecutionBatches,
/// Log_ExecutionSteps y Log_PaginacionInbound.
/// 
/// Es la capa equivalente a los sp_Log_* del framework SQL original.
/// </summary>
public interface IExecutionLogger
{
    // ── Batch (lote) ─────────────────────────────────────────────────────────

    /// <summary>
    /// Abre un nuevo registro de lote y retorna el LoteID generado.
    /// Equivale a sp_Log_IniciarLote.
    /// </summary>
    Task<long> IniciarLoteAsync(
        int interfaceID,
        string nombreInterface,
        string sistemaOrigen,
        int? endpointID = null,
        CancellationToken ct = default);

    /// <summary>
    /// Cierra el lote con el estado final, duración y total de registros.
    /// Equivale a sp_Log_FinalizarLote.
    /// </summary>
    Task FinalizarLoteAsync(
        long loteID,
        string estado,
        int totalRegistros = 0,
        string? mensajeError = null,
        StagingResult? auditoria = null,
        int paginasConError = 0,
        CancellationToken ct = default);

    // ── Steps (pasos) ────────────────────────────────────────────────────────

    /// <summary>
    /// Abre un paso dentro de un lote y retorna el StepID generado.
    /// Equivale a sp_Log_RegistrarInicioPaso.
    /// </summary>
    Task<long> IniciarPasoAsync(
        long loteID,
        int pasoNumero,
        string nombrePaso,
        string? contextPayload = null,
        CancellationToken ct = default);

    /// <summary>
    /// Cierra un paso con su resultado.
    /// <paramref name="entrada"/>, <paramref name="salida"/> y <paramref name="descartados"/>
    /// son el embudo del paso (transform/salida); null = el tipo de paso no los reporta.
    /// <paramref name="nuevos"/>/<paramref name="modificados"/>/<paramref name="sinCambios"/>
    /// desglosan ese embudo cuando el paso no ingesta (p. ej. la reconciliación: C1/C3/C2);
    /// null = no pisan lo que traiga <paramref name="auditoria"/>.
    /// <paramref name="resumen"/> se anexa al ContextoPayload escrito al abrir el paso.
    /// Equivale a sp_Log_RegistrarFinPaso.
    /// </summary>
    Task FinalizarPasoAsync(
        long stepID,
        string estado,
        int registrosAfectados = 0,
        int? httpStatusCode = null,
        string? detalleError = null,
        StagingResult? auditoria = null,
        int? entrada = null,
        int? salida = null,
        int? descartados = null,
        int? nuevos = null,
        int? modificados = null,
        int? sinCambios = null,
        string? resumen = null,
        CancellationToken ct = default,
        int? bloqueosValidacion = null);

    // ── Paginación ────────────────────────────────────────────────────────────

    /// <summary>
    /// Registra el inicio de una página dentro de un lote paginado.
    /// Equivale a sp_Log_IniciarPagina.
    /// </summary>
    Task<long> IniciarPaginaAsync(
        long loteID,
        int endpointID,
        int numeroPagina,
        int? totalPaginas = null,
        CancellationToken ct = default);

    /// <summary>
    /// Cierra el registro de una página con su resultado.
    /// Equivale a sp_Log_FinalizarPagina.
    /// </summary>
    Task FinalizarPaginaAsync(
        long paginacionID,
        string estado,
        int registrosPagina = 0,
        int? totalPaginas = null,
        int? totalRegistros = null,
        int? httpStatusCode = null,
        string? detalleError = null,
        StagingResult? auditoria = null,
        CancellationToken ct = default);

    // ── Token cache ────────────────────────────────────────────────────────────

    /// <summary>
    /// Actualiza el token OAuth cacheado en Config_Authentication.
    /// Equivale a sp_Framework_ActualizarToken.
    /// </summary>
    Task ActualizarTokenAsync(
        int authID,
        string token,
        int? segundosExpiracion = null,
        DateTime? fechaExpiracionExacta = null,
        CancellationToken ct = default);

    // ── Scheduling ────────────────────────────────────────────────────────────

    /// <summary>
    /// Actualiza UltimaEjecucion y ProximaEjecucion en Config_Interfaces.
    /// Siempre se llama al terminar (éxito o error) para reprogramar la interfaz.
    /// </summary>
    Task ActualizarProximaEjecucionAsync(
        int interfaceID,
        CancellationToken ct = default);

    // ── Métricas y Observabilidad ──────────────────────────────────────────────

    /// <summary>
    /// Registra métricas agregadas de llamadas HTTP inbound (entrada).
    /// Usado para observabilidad: total de llamadas, duración, status codes, etc.
    /// </summary>
    Task InsertInboundMetricsAsync(
        LogInboundMetrics metricas,
        CancellationToken ct = default);

    /// <summary>
    /// Registra métricas agregadas de payloads despachados (salida).
    /// Usado para observabilidad: estado de envíos, status codes, duración promedio.
    /// </summary>
    Task InsertOutboundMetricsAsync(
        LogOutboundMetrics metricas,
        CancellationToken ct = default);

    /// <summary>
    /// Registra resumen agregado de códigos de reconciliación (C1-C7).
    /// Usado para observabilidad de reconciliaciones.
    /// </summary>
    Task InsertReconciliacionResumenAsync(
        LogReconciliacionResumen resumen,
        CancellationToken ct = default);

    /// <summary>
    /// Registra parámetros dinámicos consumidos en el lote.
    /// Usado para auditoría de qué parámetros se utilizaron (headers, query params, variables).
    /// </summary>
    Task InsertParametrosConsumidosAsync(
        List<LogParametrosConsumidos> parametros,
        CancellationToken ct = default);

    /// <summary>
    /// Registra el valor de un checkpoint (watermark) aplicado en la ejecución.
    /// Usado para auditoría de procesamiento incremental y detección de brechas.
    /// </summary>
    Task InsertCheckpointAplicadoAsync(
        LogCheckpointAplicado checkpoint,
        CancellationToken ct = default);

    /// <summary>
    /// Registra detalles granulares de rechazos de validación.
    /// No sólo cuenta, sino detalle por entidad: qué falló, por qué, y qué se esperaba.
    /// </summary>
    Task InsertRechazoDetalleAsync(
        List<LogRechazoDetalle> rechazos,
        CancellationToken ct = default);

    // ── Diagnóstico Central ────────────────────────────────────────────────────

    /// <summary>
    /// Registra un error con contexto INTEGRAL: datos, campos faltantes, acción recomendada,
    /// y atajos navegables para resolver rápidamente.
    /// 
    /// Esta es la TABLA CENTRAL de diagnóstico: captura TODO en el momento que ocurre.
    /// Motor → Log_ErrorDiagnostico → UI (solo proyecta datos, sin lógica).
    /// 
    /// <paramref name="error"/> debe contener:
    /// - TipoError, EstadoError
    /// - StagingDataJson (snapshot del registro en staging)
    /// - CamposFaltantesJson (array JSON de campos que faltaron)
    /// - AccionRecomendada (texto para operador)
    /// - RutaAtajo, TipoAtajo, ContextoAtaljoJson (información de navegación directa)
    /// </summary>
    Task<int> InsertErrorDiagnosticoAsync(
        LogErrorDiagnostico error,
        CancellationToken ct = default);

    /// <summary>
    /// Actualiza la RutaAtajo de un error ya insertado.
    /// Se usa después de insertar para asignar la URL con el ID conocido.
    /// </summary>
    Task UpdateErrorRutaAtaljoAsync(long errorDiagnosticoID, string? rutaAtajo, CancellationToken ct = default);

    /// <summary>
    /// Registra cambios en la configuración del sistema (auditoría).
    /// Permite reconstruir la configuración en un punto histórico.
    /// Llamar desde servicios de configuración cuando se modifiquen endpoints, interfaces, etc.
    /// </summary>
    Task InsertAuditoriaConfiguracionAsync(
        string tablaAfectada,
        string operacionTipo,  // INSERT | UPDATE | DELETE
        string registroID,
        string? camposAnterior,  // JSON
        string? camposNuevo,     // JSON
        string? motivo = null,
        CancellationToken ct = default);
}
