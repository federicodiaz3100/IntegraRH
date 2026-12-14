using Microsoft.Extensions.Logging;
using IntegraRH.Core.Enums;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;
// Alias para evitar ambigüedad con System.Threading.ExecutionContext
using IntegrationContext = IntegraRH.Core.Models.IntegrationContext;

namespace IntegraRH.Engine.Orchestration;

/// <summary>
/// Orquestador principal de IntegraRH.
/// Para una interfaz dada, ejecuta sus pasos en orden secuencial:
///   INBOUND_API          → PaginationEngine.IngestAsync
///   CONSOLIDATE_TRANSFORM → ITransformStep resuelto por nombre
///   OUTBOUND_API         → OutboundDispatcher (procesa Outbound_PayloadQueue)
///
/// Gestiona todo el ciclo de log (lote + pasos) y garantiza que la interfaz
/// siempre se reprograma al finalizar, incluso en caso de error.
/// </summary>
public class Orchestrator
{
    private readonly IRepository        _repo;
    private readonly IExecutionLogger   _logger;
    private readonly PaginationEngine   _pagination;
    private readonly OutboundDispatcher _outbound;
    private readonly TenantSyncEngine   _tenantSync;
    private readonly IntegraRH.Engine.Auth.TokenRefreshService _tokenRefresh;
    private readonly IEnumerable<ITransformStep> _transforms;
    private readonly ILogger<Orchestrator> _log;

    /// <summary>
    /// Identificador de esta instancia del Engine para la reserva de trabajo (§10.6):
    /// "máquina:pid". Sirve para saber quién tiene una interfaz en ejecución y para que el
    /// lease solo lo pueda renovar su dueño.
    /// </summary>
    private readonly string _instancia =
        $"{Environment.MachineName}:{Environment.ProcessId}";

    /// <summary>Vigencia del lease de ejecución en segundos (se renueva por latidos).</summary>
    private readonly int _leaseSegundos;

    /// <summary>Cada cuántos segundos se extiende el lease durante una corrida.</summary>
    private readonly int _latidoSegundos;

    public Orchestrator(
        IRepository repo,
        IExecutionLogger logger,
        PaginationEngine pagination,
        OutboundDispatcher outbound,
        TenantSyncEngine tenantSync,
        IntegraRH.Engine.Auth.TokenRefreshService tokenRefresh,
        IEnumerable<ITransformStep> transforms,
        ILogger<Orchestrator> log,
        int leaseEjecucionSegundos = 300)
    {
        _repo         = repo;
        _logger       = logger;
        _pagination   = pagination;
        _outbound     = outbound;
        _tenantSync   = tenantSync;
        _tokenRefresh = tokenRefresh;
        _transforms   = transforms;
        _log          = log;
        _leaseSegundos = leaseEjecucionSegundos < 60 ? 60 : leaseEjecucionSegundos;
        _latidoSegundos = Math.Max(15, _leaseSegundos / 3);

        // Se deja constancia en el arranque: el lease viene de la config y se puede sobrescribir
        // por variable de entorno, así que sin esta línea el valor en efecto no es observable.
        _log.LogInformation(
            "[Orchestrator] Reserva de trabajo: lease {Lease}s, refresco cada {Latido}s, instancia {Instancia}.",
            _leaseSegundos, _latidoSegundos, _instancia);
    }

    /// <summary>
    /// Ejecuta la interfaz especificada, o reclama y ejecuta la próxima pendiente si
    /// <paramref name="interfaceID"/> es null. Devuelve false cuando no tomó nada
    /// (no hay pendientes, o la interfaz pedida ya está en ejecución en otra corrida).
    /// </summary>
    public async Task<bool> ExecuteAsync(int? interfaceID = null, CancellationToken ct = default)
    {
        // ── 1. Resolver qué interfaz ejecutar ─────────────────────────────────
        // Por la vía del scheduler la selección y la reserva son un solo UPDATE atómico:
        // así N corridas en paralelo (o M instancias del Engine) nunca toman la misma interfaz.
        int? reclamada = null;

        if (interfaceID.HasValue)
        {
            var pedida = await _repo.GetInterfaceAsync(interfaceID.Value, ct);
            if (pedida is null)
                throw new InvalidOperationException(
                    $"InterfaceID {interfaceID} no existe o no está activa.");

            // Reserva atómica: si otra corrida (o instancia) la tiene con lease vigente, no se
            // solapa. El pre-read de arriba solo existe para mantener el error descriptivo.
            if (!await _repo.ReclamarInterfaceAsync(
                    interfaceID.Value, _instancia, _leaseSegundos, ct))
            {
                _log.LogInformation(
                    "[Orchestrator] {Nombre}: ya en ejecución por {Dueño} (lease hasta {Hasta:u}). Se omite.",
                    pedida.NombreInterface, pedida.EjecutandoPor, pedida.LeaseHasta);
                return false;
            }
            reclamada = interfaceID;
        }
        else
        {
            reclamada = await _repo.ReclamarInterfacePendienteAsync(_instancia, _leaseSegundos, ct);
            if (reclamada is null)
            {
                _log.LogDebug("[Orchestrator] No hay interfaces pendientes disponibles (o todas en ejecución).");
                return false;
            }
        }

        var iface = await _repo.GetInterfaceAsync(reclamada.Value, ct)
            ?? throw new InvalidOperationException(
                $"InterfaceID {reclamada} desapareció entre el claim y la carga.");

        _log.LogInformation("[Orchestrator] Ejecutando: {Nombre} (ID: {ID}) por {Instancia}",
            iface.NombreInterface, iface.InterfaceID, _instancia);

        // El lease se renueva mientras la corrida vive: si este proceso muere, la interfaz
        // queda libre cuando el lease vence, no bloqueada para siempre.
        using var latidoCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var latido = RenovarLeaseLoopAsync(iface.InterfaceID, latidoCts.Token);

        // ── 2. Abrir lote de ejecución ────────────────────────────────────────
        var primerEndpointID = iface.Steps
            .Where(s => s.EsActivo)
            .OrderBy(s => s.OrdenPaso)
            .Select(s => s.EndpointID_Inbound ?? s.EndpointID_Outbound)
            .FirstOrDefault();

        var loteID = await _logger.IniciarLoteAsync(
            iface.InterfaceID, iface.NombreInterface,
            sistemaOrigen: iface.NombreInterface, // se puede refinar con el sistema del primer endpoint
            endpointID: primerEndpointID,
            ct: ct);

        // Cantidad de pasos activos: si es 0, el lote se marcará OMITIDO (ver más abajo).
        var pasosActivos = iface.Steps.Count(s => s.EsActivo);

        var ctx = new IntegrationContext
        {
            LoteID          = loteID,
            InterfaceID     = iface.InterfaceID,
            NombreInterface = iface.NombreInterface,
            CancellationToken = ct
        };

        string estadoFinal  = "COMPLETADO";
        string? errorFinal  = null;

        try
        {
            // Parámetros de corrida a demanda: la instancia dueña del claim consume el scratch
            // (read+null atómico) y los expone al TemplateResolver vía ctx.Parametros. Vacío si
            // el disparo no traía (corridas programadas).
            var jsonParams = await _repo.ConsumeParametrosEjecucionAsync(iface.InterfaceID, ct);
            if (!string.IsNullOrEmpty(jsonParams))
                ctx.Parametros = System.Text.Json.JsonSerializer
                    .Deserialize<Dictionary<string, string>>(jsonParams)
                    ?? new Dictionary<string, string>();

            // Modo de ejecución a nivel de lote: si el disparo manual pidió simulación (dryRun),
            // se graba 'SIMULACIÓN' en el lote. Queda como rastro persistente y visible AUNQUE
            // el transform no produzca payloads (caso en que ninguna fila quedaría SIMULADO).
            if (ctx.EsSimulacion)
            {
                await _repo.SetLoteModoEjecucionAsync(loteID, "SIMULACIÓN", ct);
                _log.LogInformation(
                    "[Orchestrator] Lote {Lote} marcado como SIMULACIÓN (dry-run): no se enviarán payloads.",
                    loteID);
            }

            ConfigInterfaceStep.ValidarDependencias(iface.Steps);

            // Flags de capacidad del tipo de interfaz: el motor ramifica sobre estos DATOS,
            // nunca sobre el Codigo/Nombre del tipo (ver Config_InterfaceTipos).
            var soloLectura = iface.Tipo?.EsSoloLectura == true;
            if (iface.Tipo is not null)
                _log.LogInformation(
                    "[Orchestrator] {Nombre}: tipo '{Codigo}' (SoloLectura={SoloLectura}, EsSistema={EsSistema}, " +
                    "RequiereResguardoReal={Resguardo}, ModoCatalogo={Catalogo}).",
                    iface.NombreInterface, iface.Tipo.Codigo, soloLectura, iface.Tipo.EsSistema,
                    iface.Tipo.RequiereResguardoReal, iface.Tipo.ModoCatalogo);

            // Resguardo de interfaz productiva: aviso prominente (NO bloqueante) antes de una
            // corrida REAL de un tipo con RequiereResguardoReal. No interfiere con SIMULACIÓN ni
            // con corridas programadas (nunca aborta); deja rastro en el log para auditoría/UAT.
            // La confirmación interactiva extra antes de escribir en destino vive en la UI
            // (disparo manual REAL), que es donde hay un humano presente.
            if (!ctx.EsSimulacion && iface.Tipo?.ExigeResguardoReal == true)
                _log.LogWarning(
                    "[Orchestrator][RESGUARDO] {Nombre} (tipo '{Codigo}') es productiva y corre en REAL " +
                    "(lote {Lote}): esta corrida ESCRIBE en destino.",
                    iface.NombreInterface, iface.Tipo.Codigo, loteID);

            // ── 3. Ejecutar pasos en orden ────────────────────────────────────
            foreach (var step in iface.Steps.Where(s => s.EsActivo).OrderBy(s => s.OrdenPaso))
            {
                ct.ThrowIfCancellationRequested();

                _log.LogInformation("[Orchestrator] Paso {Orden}: {Tipo}",
                    step.OrdenPaso, step.TipoPasoRaw);

                var dependencia = ctx.MotivoDependencia(step.RequiereReconciliacionID);
                if (dependencia is not null)
                {
                    ctx.HuboErroresValidacion = true;
                    var omitidoID = await _logger.IniciarPasoAsync(ctx.LoteID, step.OrdenPaso * 10,
                        "DEPENDENCIA_OMITIDA", $"Requiere reconciliación: {step.RequiereReconciliacionID}", ct);
                    await _logger.FinalizarPasoAsync(omitidoID, "OMITIDO", detalleError: dependencia, ct: ct);
                    continue;
                }

                // Guard SoloLectura: una interfaz de sólo lectura no escribe en destino; sus pasos
                // OUTBOUND se omiten (no despachan) sin abortar el lote. Lo decide el FLAG del tipo,
                // no el nombre. (ModoCatalogo refuerza SoloLectura; el ruteo real de staging lo define
                // Config_Endpoints.TablaStagingDestino — Fase 2, no este flag.)
                if (soloLectura && step.TipoPaso == TipoPaso.OutboundApi)
                {
                    var omitidoOut = await _logger.IniciarPasoAsync(ctx.LoteID, step.OrdenPaso * 10,
                        "OUTBOUND_OMITIDO", $"Interfaz SoloLectura: destino {step.EndpointID_Outbound} no se despacha", ct);
                    await _logger.FinalizarPasoAsync(omitidoOut, "OMITIDO",
                        detalleError: "interfaz de sólo lectura (flag SoloLectura): outbound no despachado", ct: ct);
                    _log.LogInformation(
                        "[Orchestrator] {Nombre}: paso {Orden} OUTBOUND omitido (tipo SoloLectura).",
                        iface.NombreInterface, step.OrdenPaso);
                    continue;
                }

                switch (step.TipoPaso)
                {
                    case TipoPaso.InboundApi:
                        await ExecuteInboundAsync(ctx, step, ct);
                        break;

                    case TipoPaso.ConsolidateTransform:
                        await ExecuteTransformAsync(ctx, step, ct);
                        break;

                    case TipoPaso.OutboundApi:
                        await ExecuteOutboundAsync(ctx, step, ct);
                        break;

                    case TipoPaso.SyncTenants:
                        await ExecuteSyncTenantsAsync(ctx, step, ct);
                        break;

                    case TipoPaso.AuthRefresh:
                        await ExecuteAuthRefreshAsync(ctx, step, ct);
                        break;

                    default:
                        _log.LogWarning("[Orchestrator] TipoPaso desconocido: {Tipo}",
                            step.TipoPasoRaw);
                        break;
                }
            }

            // Marcar CON_ERRORES si hubo errores reales de página durante el ingest O payloads
            // del outbound que no se entregaron (REINTENTO/ERROR). (0 registros NO es error: en
            // modo incremental significa "sin novedades"; pero 0 entregados con encola>0 SÍ lo es.)
            if (ctx.HuboErroresIngest || ctx.HuboErroresOutbound || ctx.HuboErroresValidacion)
                estadoFinal = "CON_ERRORES";

            // Sin pasos activos: no hubo ingest ni error, el foreach no corrió.
            // Marcamos OMITIDO para distinguirlo de un "COMPLETADO con 0 registros".
            if (pasosActivos == 0)
            {
                estadoFinal = "OMITIDO";
                _log.LogDebug("[Orchestrator] {Nombre}: sin pasos activos: lote marcado OMITIDO.",
                    iface.NombreInterface);
            }
        }
        catch (OperationCanceledException)
        {
            estadoFinal = "FALLIDO";
            errorFinal  = "Ejecución cancelada.";
            _log.LogWarning("[Orchestrator] Interfaz {Nombre} cancelada.", iface.NombreInterface);
            
            // Task #4: Capturar ERROR_BATCH en Log_ErrorDiagnostico
            var errorBatch = new LogErrorDiagnostico
            {
                LoteID = loteID,
                InterfaceID = iface.InterfaceID,
                TipoError = "ERROR_BATCH",
                EstadoError = "EN_VIVO",
                DetalleError = "Lote cancelado durante ejecución",
                NombrePaso = "BATCH_SETUP",
                Paso_OrdenEjecucion = 0,
                FechaError = DateTime.UtcNow,
                AccionRecomendada = "El lote fue cancelado; verificar si el servicio fue detenido"
            };
            
            // Generar atajo para ERROR_BATCH
            Helpers.AtajoGenerator.GenerarAtajo(
                errorBatch,
                loteID,
                iface.InterfaceID);
            
            await _logger.InsertErrorDiagnosticoAsync(errorBatch, CancellationToken.None);
        }
        catch (Exception ex)
        {
            estadoFinal = "FALLIDO";
            errorFinal  = ex.Message;
            _log.LogError(ex, "[Orchestrator] Error en interfaz {Nombre}: {Msg}",
                iface.NombreInterface, ex.Message);
            
            // Task #4: Capturar ERROR_BATCH en Log_ErrorDiagnostico
            var errorBatch = new LogErrorDiagnostico
            {
                LoteID = loteID,
                InterfaceID = iface.InterfaceID,
                TipoError = "ERROR_BATCH",
                EstadoError = "EN_VIVO",
                DetalleError = $"Lote falló a nivel de batch: {ex.Message}",
                NombrePaso = "BATCH_SETUP",
                Paso_OrdenEjecucion = 0,
                FechaError = DateTime.UtcNow,
                AccionRecomendada = "Revisar logs de Orchestrator para diagnosticar el fallo de setup del lote",
                StackTrace = ex.StackTrace
            };
            
            // Generar atajo para ERROR_BATCH
            Helpers.AtajoGenerator.GenerarAtajo(
                errorBatch,
                loteID,
                iface.InterfaceID);
            
            await _logger.InsertErrorDiagnosticoAsync(errorBatch, CancellationToken.None);
        }
        finally
        {
            // Higiene: los parámetros de corrida son efímeros y nunca se persisten entre
            // lotes. ctx es local a esta corrida, pero los limpiamos igual al cerrar.
            ctx.Parametros = new Dictionary<string, string>();

            // ── 4. Detener el heartbeat, cerrar lote y reprogramar ────────────
            latidoCts.Cancel();
            try { await latido; } catch (OperationCanceledException) { /* apagado normal */ }

            // El cierre usa un token propio y no ct: al apagar el servicio ct ya está cancelado,
            // y sin esto el lote quedaría EN_PROCESO y la interfaz reservada hasta que venciera
            // el lease.
            using var cierreCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

            await _logger.FinalizarLoteAsync(
                loteID, estadoFinal, ctx.TotalRegistros, errorFinal,
                ctx.Auditoria, ctx.PaginasConError, cierreCts.Token);

            // Reprogramar libera la reserva: deja EjecutandoPor y LeaseHasta en NULL (§10.6).
            await _logger.ActualizarProximaEjecucionAsync(iface.InterfaceID, cierreCts.Token);

            // ── Avance del watermark del descubrimiento incremental ───────────
            // SOLO si el lote cerró COMPLETADO (sin CON_ERRORES/FALLIDO/OMITIDO): un fallo no
            // avanza. El nuevo watermark es el MAX del campo-checkpoint EFECTIVAMENTE observado
            // en el staging del lote (normalizado por tipo), no el reloj. Si el lote no trajo
            // filas parseables, el MAX es null y NO se avanza (la próxima corrida re-queryea la
            // misma ventana; la ingestión es idempotente por el hash de Staging_RecordState).
            if (estadoFinal == "COMPLETADO" && ctx.EndpointsConCheckpoint.Count > 0)
            {
                foreach (var (epID, (columna, tipo)) in ctx.EndpointsConCheckpoint)
                {
                    var max = await _repo.GetMaxCheckpointAsync(
                        ctx.LoteID, epID, columna, tipo, cierreCts.Token);

                    if (max is not null)
                    {
                        await _repo.UpsertCheckpointAsync(
                            ctx.InterfaceID, epID, max, ctx.LoteID, cierreCts.Token);
                        _log.LogInformation(
                            "[Orchestrator] {Nombre}: watermark de checkpoint (ep {Ep}, {Tipo}) avanzado a {Max}.",
                            iface.NombreInterface, epID, tipo, max);
                    }
                    else
                    {
                        _log.LogInformation(
                            "[Orchestrator] {Nombre}: checkpoint (ep {Ep}) sin filas observadas, watermark NO avanza.",
                            iface.NombreInterface, epID);
                    }
                }
            }

            _log.LogInformation(
                "[Orchestrator] {Nombre} finalizada. Estado: {Estado}. Registros: {Regs}.",
                iface.NombreInterface, estadoFinal, ctx.TotalRegistros);
        }

        return true;
    }

    /// <summary>
    /// Heartbeat del lease (§10.6): extiende la reserva cada un tercio del lease (mínimo 15 s)
    /// mientras la corrida viva. Si la renovación no aplica, la reserva ya no es de esta
    /// instancia (lease vencido y reclamado por otra) o la corrida terminó: se deja de refrescar
    /// y la entrega en curso continúa, porque abortar una corrida a mitad es peor que un lease
    /// dudoso.
    /// </summary>
    private async Task RenovarLeaseLoopAsync(int interfaceID, CancellationToken ct)
    {
        var cada = TimeSpan.FromSeconds(_latidoSegundos);
        using var timer = new PeriodicTimer(cada);

        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                if (!await _repo.RenovarLeaseAsync(interfaceID, _instancia, _leaseSegundos, ct))
                {
                    _log.LogWarning(
                        "[Orchestrator] Interfaz {ID}: reserva perdida (otra instancia la tomó o el lease " +
                        "venció). Se deja de refrescar; la corrida en curso continúa.",
                        interfaceID);
                    return;
                }
            }
        }
        catch (OperationCanceledException) { /* cierre normal de la corrida */ }
    }

    // ── Helpers de ejecución por tipo de paso ─────────────────────────────────

    private async Task ExecuteInboundAsync(
        IntegrationContext ctx, ConfigInterfaceStep step, CancellationToken ct)
    {
        if (!step.EndpointID_Inbound.HasValue)
        {
            _log.LogWarning("[Inbound] Paso {Orden}: EndpointID_Inbound no configurado.",
                step.OrdenPaso);
            return;
        }

        var result = await _pagination.IngestAsync(
            ctx, step.EndpointID_Inbound.Value, step.TenantId, step.ModoIncremental,
            step.BodyTemplate, pasoBase: (int)(step.OrdenPaso * 10),
            tenantHeaderNombre: step.TenantHeaderNombre, ct: ct);
        ctx.TotalRegistros += result.TotalRegistros;
        ctx.Auditoria = ctx.Auditoria.Sumar(result.Auditoria); // desglose acumulado del lote
        ctx.PaginasConError += result.PaginasError;

        if (result.TieneErrores)
        {
            ctx.HuboErroresIngest = true;
            
            // Task #8: Capturar error en Log_ErrorDiagnostico
            var errorDiag = new LogErrorDiagnostico
            {
                LoteID = ctx.LoteID,
                InterfaceID = ctx.InterfaceID,
                EndpointID_Origen = step.EndpointID_Inbound.Value,
                TipoError = "INBOUND_FALLO",
                EstadoError = "EN_VIVO",
                DetalleError = $"Ingest completó con {result.PaginasError} página(s) con error de {result.TotalPaginas ?? result.PaginasOK + result.PaginasError}",
                NombrePaso = $"INBOUND_DISPATCH",
                Paso_OrdenEjecucion = step.OrdenPaso * 10,
                FechaError = DateTime.UtcNow,
                AccionRecomendada = "Revisar logs del endpoint de origen para detalles de error en ingest"
            };
            
            // Fase 2.2A: Generar atajo navegable para resolver error
            Helpers.AtajoGenerator.GenerarAtajo(
                errorDiag,
                ctx.LoteID,
                ctx.InterfaceID,
                endpointID: step.EndpointID_Inbound,
                paso: (int)(step.OrdenPaso * 10),
                paginasOK: result.PaginasOK,
                paginasError: result.PaginasError,
                totalPaginas: result.TotalPaginas ?? (result.PaginasOK + result.PaginasError),
                auditRecibidos: result.Auditoria.Recibidos,
                auditNuevos: result.Auditoria.Nuevos,
                auditModificados: result.Auditoria.Modificados,
                auditSinCambios: result.Auditoria.SinCambios);
            
            var errorId = await _logger.InsertErrorDiagnosticoAsync(errorDiag, ct);
            Helpers.AtajoGenerator.FinalizarAtajoConId(errorDiag);
            // Actualizar con la URL ahora que se conoce el ID
            await _logger.UpdateErrorRutaAtajoAsync(errorId, errorDiag.RutaAtajo, ct);
            
            _log.LogWarning("[Inbound] Completado con {Err} páginas con error de {Total}.",
                result.PaginasError, result.TotalPaginas ?? result.PaginasOK + result.PaginasError);
        }
    }

    private async Task ExecuteTransformAsync(
        IntegrationContext ctx, ConfigInterfaceStep step, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(step.TransformHandler))
        {
            _log.LogWarning("[Transform] Paso {Orden}: TransformHandler no configurado.",
                step.OrdenPaso);
            return;
        }

        var handler = _transforms.FirstOrDefault(t =>
            t.HandlerName.Equals(step.TransformHandler, StringComparison.OrdinalIgnoreCase));

        if (handler is null)
            throw new InvalidOperationException(
                $"[Transform] No se encontró un ITransformStep con HandlerName " +
                $"'{step.TransformHandler}'. Registrar el handler en DI.");

        var stepID = await _logger.IniciarPasoAsync(
            ctx.LoteID, step.OrdenPaso * 10,
            $"TRANSFORM_{step.TransformHandler}",
            $"Handler: {step.TransformHandler}; EndpointID destino: {step.EndpointID_Outbound}", ct);

        // Resultado fallido del handler, para lanzarlo FUERA del try/catch (ver abajo).
        StepResult? fallo = null;

        try
        {
            // El filtro del paso (si lo hay) lo evalúa el handler sobre cada entidad.
            ctx.FiltroPaso = step.Filtro;
            // Tenant del paso: el transform de reconciliación acota el conjunto derecho a él.
            ctx.TenantPaso = step.TenantId;
            // Reconciliación de este paso: permite que una interfaz tenga varias (una por entidad).
            ctx.ReconciliacionID = step.ReconciliacionID;
            var result = await handler.ExecuteAsync(ctx, step.EndpointID_Outbound, ct);

            await _logger.FinalizarPasoAsync(
                stepID,
                !result.Exitoso ? "ERROR" : result.BloqueosValidacion > 0 ? "CON_ERRORES" : result.Omitido ? "OMITIDO" : "EXITO",
                result.RegistrosAfectados,
                null,
                result.DetalleError, null,
                entrada: result.RegistrosEntrada,
                salida: result.RegistrosSalida,
                descartados: result.RegistrosDescartados,
                // Desglose del embudo y resumen por clase (los reporta el handler; null si no).
                nuevos: result.RegistrosNuevos,
                modificados: result.RegistrosModificados,
                sinCambios: result.RegistrosSinCambios,
                resumen: result.ResumenPaso,
                ct: ct, bloqueosValidacion: result.BloqueosValidacion);

            // Se guarda el fallo en vez de lanzarlo acá: el throw dentro del try era capturado
            // por el propio catch, que re-finalizaba el paso sin detalle y borraba el
            // DetalleError recién escrito. El paso quedaba ERROR "mudo" en /logs/{lote}.
            // Task #8: Capturar TODOS los casos de error/warning en Log_ErrorDiagnostico:
            // - result.Exitoso = false (ERROR)
            // - result.BloqueosValidacion > 0 (CON_ERRORES/warnings)
            if ((!result.Exitoso || result.BloqueosValidacion > 0) && !result.Omitido)
            {
                var errorDiag = new LogErrorDiagnostico
                {
                    LoteID = ctx.LoteID,
                    InterfaceID = ctx.InterfaceID,
                    TipoError = !result.Exitoso ? "TRANSFORM_FALLO" : "TRANSFORM_FALLO",
                    EstadoError = "EN_VIVO",
                    DetalleError = result.DetalleError ?? $"Transform devolvió {(result.BloqueosValidacion > 0 ? "con bloqueos de validación" : "estado fallido")}",
                    NombrePaso = $"TRANSFORM_{step.TransformHandler}",
                    Paso_OrdenEjecucion = (int?)(step.OrdenPaso * 10),
                    FechaError = DateTime.UtcNow,
                    AccionRecomendada = $"Revisar handler de transform '{step.TransformHandler}' — {(result.BloqueosValidacion > 0 ? $"{result.BloqueosValidacion} bloqueos de validación encontrados" : "verificar reglas de validación y datos de entrada")}"
                };
                
                // Fase 2.2A: Generar atajo navegable para resolver error
                Helpers.AtajoGenerator.GenerarAtajo(
                    errorDiag,
                    ctx.LoteID,
                    ctx.InterfaceID,
                    paso: (int?)(step.OrdenPaso * 10),
                    bloqueosValidacion: result.BloqueosValidacion,
                    detalleRaiz: result.DetalleError,
                    registrosEntrada: result.RegistrosEntrada,
                    registrosSalida: result.RegistrosSalida,
                    registrosDescartados: result.RegistrosDescartados,
                    registrosNuevos: result.RegistrosNuevos,
                    registrosModificados: result.RegistrosModificados,
                    registrosSinCambios: result.RegistrosSinCambios,
                    resumePaso: result.ResumenPaso);
                
                // DEBUG: Verificar que ContextoAtaljoJson se asignó
                _log.LogInformation(
                    "[Transform] ErrorDiag after GenerarAtajo: TipoAtajo={TipoAtajo}, ContextoAtajo_JSON={ContextoLen} chars, bloqueosValidacion={BloqueosValidacion}",
                    errorDiag.TipoAtajo,
                    errorDiag.ContextoAtajo_JSON?.Length ?? 0,
                    result.BloqueosValidacion);
                
                var errorId = await _logger.InsertErrorDiagnosticoAsync(errorDiag, ct);
                Helpers.AtajoGenerator.FinalizarAtajoConId(errorDiag);
                await _logger.UpdateErrorRutaAtajoAsync(errorId, errorDiag.RutaAtajo, ct);
                fallo = result;
            }
        }
        catch (AltaIdPendienteException ex) when (ctx.EsSimulacion)
        {
            // SIMULACIÓN: el transform hijo necesita el id generado por un alta que no se envió.
            // Se OMITE el paso (no aborta el lote); el payload hijo no es previsualizable acá.
            await _logger.FinalizarPasoAsync(stepID, "OMITIDO",
                detalleError: "omitido en simulación (id del alta pendiente)", ct: ct);
            _log.LogWarning(
                "[Transform][SIMULACIÓN] Paso {Orden} omitido: {Msg}", step.OrdenPaso, ex.Message);
            return;
        }
        catch (Exception ex)
        {
            // Task #8: Capturar error en Log_ErrorDiagnostico antes de finalizar paso
            var errorDiag = new LogErrorDiagnostico
            {
                LoteID = ctx.LoteID,
                InterfaceID = ctx.InterfaceID,
                TipoError = "TRANSFORM_FALLO",
                EstadoError = "EN_VIVO",
                DetalleError = ex.Message,
                StackTrace = ex.StackTrace,
                NombrePaso = $"TRANSFORM_{step.TransformHandler}",
                Paso_OrdenEjecucion = (int?)(step.OrdenPaso * 10),
                FechaError = DateTime.UtcNow,
                AccionRecomendada = $"Revisar handler de transform '{step.TransformHandler}' — verificar reglas de validación"
            };
            
            // Fase 2.2A: Generar atajo navegable para resolver error
            Helpers.AtajoGenerator.GenerarAtajo(
                errorDiag,
                ctx.LoteID,
                ctx.InterfaceID,
                paso: (int?)(step.OrdenPaso * 10));
            
            await _logger.InsertErrorDiagnosticoAsync(errorDiag, ct);
            
            // Excepción real del handler: el paso aún no está finalizado, así que esta escrita
            // es la única y puede llevar el mensaje (como hacen inbound/outbound).
            await _logger.FinalizarPasoAsync(stepID, "ERROR", detalleError: ex.Message, ct: ct);
            throw;
        }

        if (fallo is not null)
            throw new InvalidOperationException(
                $"[Transform] {step.TransformHandler} falló: {fallo.DetalleError}");
    }

    private async Task ExecuteOutboundAsync(
        IntegrationContext ctx, ConfigInterfaceStep step, CancellationToken ct)
    {
        if (!step.EndpointID_Outbound.HasValue)
        {
            _log.LogWarning("[Outbound] Paso {Orden}: EndpointID_Outbound no configurado.",
                step.OrdenPaso);
            return;
        }

        var stepID = await _logger.IniciarPasoAsync(
            ctx.LoteID, step.OrdenPaso * 10, "OUTBOUND_DISPATCH",
            $"EndpointID destino: {step.EndpointID_Outbound}", ct);

        try
        {
            var (enCola, enviados, falloResumen) = await _outbound.DispatchAsync(
                ctx, step.EndpointID_Outbound.Value, step.TenantId, ct, stepID,
                tenantHeaderNombre: step.TenantHeaderNombre);

            // Payloads sin entregar (REINTENTO/ERROR): el lote NO está "completo" del todo; se
            // marca para elevar el estado final a CON_ERRORES (no COMPLETADO en verde).
            if (falloResumen is not null)
            {
                ctx.HuboErroresOutbound = true;
                
                // Task #8: Capturar error en Log_ErrorDiagnostico cuando hay fallos en dispatch
                var errorDiag = new LogErrorDiagnostico
                {
                    LoteID = ctx.LoteID,
                    InterfaceID = ctx.InterfaceID,
                    EndpointID_Origen = step.EndpointID_Outbound.Value,
                    TipoError = "OUTBOUND_PARCIAL",
                    EstadoError = "EN_VIVO",
                    DetalleError = falloResumen,
                    NombrePaso = "OUTBOUND_DISPATCH",
                    Paso_OrdenEjecucion = (int?)(step.OrdenPaso * 10),
                    FechaError = DateTime.UtcNow,
                    AccionRecomendada = "Revisar payloads con estado ERROR/REINTENTO en la cola de salida"
                };
                
                // Fase 2.2A: Generar atajo navegable para resolver error
                Helpers.AtajoGenerator.GenerarAtajo(
                    errorDiag,
                    ctx.LoteID,
                    ctx.InterfaceID,
                    endpointID: step.EndpointID_Outbound,
                    paso: (int?)(step.OrdenPaso * 10),
                    enCola: enCola,
                    enviados: enviados,
                    falloResumen: falloResumen);
                
                await _logger.InsertErrorDiagnosticoAsync(errorDiag, ct);
            }

            // Embudo del paso de salida: payloads encontrados en cola vs. entregados.
            // Si quedaron payloads sin entregar (REINTENTO/ERROR), el paso NO es un éxito limpio:
            // se marca CON_ERRORES y se propaga el motivo (HTTP + mensaje del destino) al
            // DetalleError, para que el operador interprete el fallo desde /logs/{lote}.
            await _logger.FinalizarPasoAsync(
                stepID, falloResumen is null ? "EXITO" : "CON_ERRORES",
                enviados, detalleError: falloResumen, entrada: enCola, salida: enviados, ct: ct);
        }
        catch (Exception ex)
        {
            // Task #8: Capturar error en Log_ErrorDiagnostico antes de finalizar paso
            var errorDiag = new LogErrorDiagnostico
            {
                LoteID = ctx.LoteID,
                InterfaceID = ctx.InterfaceID,
                EndpointID_Origen = step.EndpointID_Outbound.Value,
                TipoError = "OUTBOUND_FALLO",
                EstadoError = "EN_VIVO",
                DetalleError = ex.Message,
                StackTrace = ex.StackTrace,
                NombrePaso = "OUTBOUND_DISPATCH",
                Paso_OrdenEjecucion = (int?)(step.OrdenPaso * 10),
                FechaError = DateTime.UtcNow,
                AccionRecomendada = "Revisar configuración del endpoint destino y conectividad"
            };
            
            // Fase 2.2A: Generar atajo navegable para resolver error
            Helpers.AtajoGenerator.GenerarAtajo(
                errorDiag,
                ctx.LoteID,
                ctx.InterfaceID,
                endpointID: step.EndpointID_Outbound,
                paso: (int?)(step.OrdenPaso * 10));
            
            await _logger.InsertErrorDiagnosticoAsync(errorDiag, ct);
            
            await _logger.FinalizarPasoAsync(stepID, "ERROR", detalleError: ex.Message, ct: ct);
            throw;
        }
    }

    private async Task ExecuteSyncTenantsAsync(
        IntegrationContext ctx, ConfigInterfaceStep step, CancellationToken ct)
    {
        if (!step.EndpointID_Inbound.HasValue)
        {
            _log.LogWarning("[SyncTenants] Paso {Orden}: EndpointID_Inbound (endpoint de tenants) no configurado.",
                step.OrdenPaso);
            return;
        }

        var stepID = await _logger.IniciarPasoAsync(
            ctx.LoteID, step.OrdenPaso * 10, "SYNC_TENANTS",
            $"EndpointID tenants: {step.EndpointID_Inbound}", ct);

        try
        {
            var (nuevos, actualizados) = await _tenantSync.SyncAsync(ctx, step.EndpointID_Inbound.Value, ct);
            await _logger.FinalizarPasoAsync(stepID, "EXITO", nuevos + actualizados, ct: ct);
        }
        catch (Exception ex)
        {
            await _logger.FinalizarPasoAsync(stepID, "ERROR", detalleError: ex.Message, ct: ct);
            throw;
        }
    }

    private async Task ExecuteAuthRefreshAsync(
        IntegrationContext ctx, ConfigInterfaceStep step, CancellationToken ct)
    {
        // Umbral: por defecto 15 min. Configurable por paso vía TenantId (reutilizado como
        // "umbral en minutos" si viene numérico) — alternativa simple sin cambiar el schema.
        int umbral = 15;
        if (!string.IsNullOrWhiteSpace(step.TenantId) && int.TryParse(step.TenantId, out var u) && u > 0)
            umbral = u;

        var stepID = await _logger.IniciarPasoAsync(
            ctx.LoteID, step.OrdenPaso * 10, "AUTH_REFRESH",
            $"Umbral: {umbral} min", ct);

        try
        {
            var (renovados, fallidos) = await _tokenRefresh.RefrescarVencidosAsync(umbral, ct);
            // Si hubo fallos de renovación lo dejamos registrado pero no cortamos la interfaz:
            // el paso de datos posterior reportará el 401 si el token quedó inválido.
            await _logger.FinalizarPasoAsync(
                stepID, fallidos == 0 ? "EXITO" : "CON_ERRORES", renovados, ct: ct);
        }
        catch (Exception ex)
        {
            await _logger.FinalizarPasoAsync(stepID, "ERROR", detalleError: ex.Message, ct: ct);
            throw;
        }
    }
}
