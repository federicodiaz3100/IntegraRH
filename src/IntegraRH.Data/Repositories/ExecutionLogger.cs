using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;

namespace IntegraRH.Data.Repositories;

/// <summary>
/// Implementación de IExecutionLogger sobre SQLite.
/// Gestiona el ciclo de vida de batches, steps y paginación en las tablas Log_*.
/// Es la contraparte en C# de los sp_Log_* del framework SQL original.
/// </summary>
public class ExecutionLogger : IExecutionLogger
{
    private readonly IRepository _repo;

    public ExecutionLogger(IRepository repo)
    {
        _repo = repo;
    }

    // ── Batch ─────────────────────────────────────────────────────────────────

    public async Task<long> IniciarLoteAsync(
        int interfaceID, string nombreInterface, string sistemaOrigen,
        int? endpointID = null, CancellationToken ct = default)
    {
        var batch = new LogBatch
        {
            InterfaceID    = interfaceID,
            EndpointID     = endpointID,
            SistemaOrigen  = sistemaOrigen,
            NombreInterface = nombreInterface,
            Estado         = "EN_PROCESO",
            FechaInicio    = DateTime.UtcNow,
            HostEjecucion  = Environment.MachineName
        };

        var loteID = await _repo.InsertBatchLogAsync(batch, ct);
        batch.LoteID = loteID;
        return loteID;
    }

    public async Task FinalizarLoteAsync(
        long loteID, string estado, int totalRegistros = 0,
        string? mensajeError = null, StagingResult? auditoria = null,
        int paginasConError = 0, CancellationToken ct = default)
    {
        var a = auditoria ?? StagingResult.Vacio;
        var batch = new LogBatch
        {
            LoteID                   = loteID,
            Estado                   = estado,
            FechaFin                 = DateTime.UtcNow,
            TotalRegistrosProcesados = totalRegistros,
            RegistrosRecibidos       = a.Recibidos,
            RegistrosNuevos          = a.Nuevos,
            RegistrosModificados     = a.Modificados,
            RegistrosSinCambios      = a.SinCambios,
            RegistrosError           = paginasConError,
            UsuarioEjecucion         = ObtenerUsuario(),
            MensajeErrorGeneral      = mensajeError
            // FechaFin viaja en el objeto (con ms): UpdateBatchLogAsync la usa para el TiempoTotal_Ms.
        };

        await _repo.UpdateBatchLogAsync(batch, ct);
    }

    /// <summary>Usuario que ejecuta el motor (DOMINIO\usuario cuando aplica).</summary>
    private static string ObtenerUsuario()
    {
        var dom = Environment.UserDomainName;
        var usr = Environment.UserName;
        return string.IsNullOrEmpty(dom) ? usr : $"{dom}\\{usr}";
    }

    // ── Steps ─────────────────────────────────────────────────────────────────

    public async Task<long> IniciarPasoAsync(
        long loteID, int pasoNumero, string nombrePaso,
        string? contextPayload = null, CancellationToken ct = default)
    {
        var step = new LogStep
        {
            LoteID         = loteID,
            PasoNumero     = pasoNumero,
            NombrePaso     = nombrePaso,
            EstadoPaso     = "INICIADO",
            FechaInicio    = DateTime.UtcNow,
            ContextoPayload = contextPayload
        };

        return await _repo.InsertStepLogAsync(step, ct);
    }

    public async Task FinalizarPasoAsync(
        long stepID, string estado, int registrosAfectados = 0,
        int? httpStatusCode = null, string? detalleError = null,
        StagingResult? auditoria = null,
        int? entrada = null, int? salida = null, int? descartados = null,
        int? nuevos = null, int? modificados = null, int? sinCambios = null,
        string? resumen = null,
        CancellationToken ct = default,
        int? bloqueosValidacion = null)
    {
        var a = auditoria ?? StagingResult.Vacio;
        var step = new LogStep
        {
            StepID               = stepID,
            EstadoPaso           = estado,
            FechaFin             = DateTime.UtcNow,
            RegistrosAfectados   = registrosAfectados,
            RegistrosRecibidos   = a.Recibidos,
            // Un paso que no ingesta (reconciliación) reporta su propio desglose; si lo trae,
            // manda sobre la auditoría de ingesta (que acá viene vacía).
            RegistrosNuevos      = nuevos     ?? a.Nuevos,
            RegistrosModificados = modificados ?? a.Modificados,
            RegistrosSinCambios  = sinCambios ?? a.SinCambios,
            RegistrosEntrada     = entrada,
            RegistrosSalida      = salida,
            RegistrosDescartados = descartados,
            BloqueosValidacion   = bloqueosValidacion,
            HTTP_StatusCode      = httpStatusCode,
            DetalleError         = detalleError,
            ContextoPayload      = resumen
            // FechaFin viaja en el objeto (con ms): UpdateStepLogAsync la usa para la Duracion_Ms.
        };

        await _repo.UpdateStepLogAsync(step, ct);
    }

    // ── Paginación ────────────────────────────────────────────────────────────

    public async Task<long> IniciarPaginaAsync(
        long loteID, int endpointID, int numeroPagina,
        int? totalPaginas = null, CancellationToken ct = default)
    {
        var pagina = new LogPagina
        {
            LoteID       = loteID,
            EndpointID   = endpointID,
            NumeroPagina = numeroPagina,
            TotalPaginas = totalPaginas,
            Estado       = "EN_PROCESO",
            FechaInicio  = DateTime.UtcNow
        };

        return await _repo.InsertPaginaLogAsync(pagina, ct);
    }

    public async Task FinalizarPaginaAsync(
        long paginacionID, string estado, int registrosPagina = 0,
        int? totalPaginas = null, int? totalRegistros = null,
        int? httpStatusCode = null, string? detalleError = null,
        StagingResult? auditoria = null, CancellationToken ct = default)
    {
        var a = auditoria ?? StagingResult.Vacio;
        var pagina = new LogPagina
        {
            PaginacionID         = paginacionID,
            Estado               = estado,
            RegistrosPagina      = registrosPagina,
            TotalPaginas         = totalPaginas,
            TotalRegistros       = totalRegistros,
            RegistrosRecibidos   = a.Recibidos,
            RegistrosNuevos      = a.Nuevos,
            RegistrosModificados = a.Modificados,
            RegistrosSinCambios  = a.SinCambios,
            HTTP_StatusCode      = httpStatusCode,
            DetalleError         = detalleError,
            FechaFin             = DateTime.UtcNow
            // FechaFin viaja en el objeto (con ms): UpdatePaginaLogAsync la usa para la Duracion_Ms.
        };

        await _repo.UpdatePaginaLogAsync(pagina, ct);
    }

    // ── Token cache ────────────────────────────────────────────────────────────

    public async Task ActualizarTokenAsync(
        int authID, string token, int? segundosExpiracion = null,
        DateTime? fechaExpiracionExacta = null, CancellationToken ct = default)
    {
        DateTime expira;
        if (fechaExpiracionExacta.HasValue)
            expira = fechaExpiracionExacta.Value;
        else
            expira = DateTime.UtcNow.AddSeconds(segundosExpiracion ?? 3600);

        // Acceso directo a SQLite para esta operación específica
        // (no está en IRepository para mantenerlo limpio de lógica de auth)
        if (_repo is SqliteRepository sqliteRepo)
        {
            await sqliteRepo.UpdateTokenAsync(authID, token, expira, ct);
        }
    }

    // ── Scheduling ────────────────────────────────────────────────────────────

    public async Task ActualizarProximaEjecucionAsync(
        int interfaceID, CancellationToken ct = default)
    {
        if (_repo is SqliteRepository sqliteRepo)
        {
            await sqliteRepo.ActualizarProximaEjecucionAsync(interfaceID, ct);
        }
    }

    // ── Métricas y Observabilidad ──────────────────────────────────────────────

    public async Task InsertInboundMetricsAsync(
        LogInboundMetrics metricas, CancellationToken ct = default)
    {
        if (_repo is SqliteRepository sqliteRepo)
        {
            await sqliteRepo.InsertInboundMetricsAsync(metricas, ct);
        }
    }

    public async Task InsertOutboundMetricsAsync(
        LogOutboundMetrics metricas, CancellationToken ct = default)
    {
        if (_repo is SqliteRepository sqliteRepo)
        {
            await sqliteRepo.InsertOutboundMetricsAsync(metricas, ct);
        }
    }

    public async Task InsertReconciliacionResumenAsync(
        LogReconciliacionResumen resumen, CancellationToken ct = default)
    {
        if (_repo is SqliteRepository sqliteRepo)
        {
            await sqliteRepo.InsertReconciliacionResumenAsync(resumen, ct);
        }
    }

    public async Task InsertParametrosConsumidosAsync(
        List<LogParametrosConsumidos> parametros, CancellationToken ct = default)
    {
        if (_repo is SqliteRepository sqliteRepo)
        {
            await sqliteRepo.InsertParametrosConsumidosAsync(parametros, ct);
        }
    }

    public async Task InsertCheckpointAplicadoAsync(
        LogCheckpointAplicado checkpoint, CancellationToken ct = default)
    {
        if (_repo is SqliteRepository sqliteRepo)
        {
            await sqliteRepo.InsertCheckpointAplicadoAsync(checkpoint, ct);
        }
    }

    public async Task InsertRechazoDetalleAsync(
        List<LogRechazoDetalle> rechazos, CancellationToken ct = default)
    {
        if (_repo is SqliteRepository sqliteRepo)
        {
            await sqliteRepo.InsertRechazoDetalleAsync(rechazos, ct);
        }
    }

    // ── Diagnóstico Central ────────────────────────────────────────────────────

    public async Task<int> InsertErrorDiagnosticoAsync(
        LogErrorDiagnostico error, CancellationToken ct = default)
    {
        if (_repo is SqliteRepository sqliteRepo)
        {
            return await sqliteRepo.InsertErrorDiagnosticoAsync(error, ct);
        }
        return 0;
    }

    public async Task UpdateErrorRutaAtaljoAsync(long errorDiagnosticoID, string? rutaAtajo, CancellationToken ct = default)
    {
        if (_repo is SqliteRepository sqliteRepo)
        {
            await sqliteRepo.UpdateErrorRutaAtaljoAsync(errorDiagnosticoID, rutaAtajo, ct);
        }
    }

    public async Task InsertAuditoriaConfiguracionAsync(
        string tablaAfectada, string operacionTipo, string registroID,
        string? camposAnterior, string? camposNuevo, string? motivo = null,
        CancellationToken ct = default)
    {
        if (_repo is SqliteRepository sqliteRepo)
        {
            await sqliteRepo.InsertAuditoriaConfiguracionAsync(
                tablaAfectada, operacionTipo, registroID,
                camposAnterior, camposNuevo, motivo, ct);
        }
    }
}
