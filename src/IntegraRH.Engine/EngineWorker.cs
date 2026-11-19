using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using IntegraRH.Core.Interfaces;
using IntegraRH.Engine.Orchestration;

namespace IntegraRH.Engine;

/// <summary>
/// Worker Service principal de IntegraRH.
/// Se ejecuta como Windows Service en producción y como proceso normal en desarrollo.
///
/// Ciclo de vida:
///   - Al arrancar: inicializa el schema SQLite (EnsureSchemaAsync)
///   - En loop: cada N segundos reclama hasta MaxInterfacesEnParalelo interfaces pendientes
///              y despacha cada una en su propia tarea (el claim es atómico, así que dos
///              tareas o dos instancias del Engine nunca toman la misma interfaz)
///   - Al detener: cancela el CancellationToken y espera a las corridas en vuelo
///
/// El tick NO espera a que terminen las corridas: por eso una interfaz lenta dejó de demorar
/// al resto. Ver docs/documentacion-tecnica.md §3.3 y §10.6.
/// El intervalo del loop (SchedulerIntervalSeconds) y el tope de paralelismo
/// (MaxInterfacesEnParalelo) se configuran en appsettings.json.
/// Cada interfaz tiene su propio scheduling interno (ProximaEjecucion en Config_Interfaces).
/// </summary>
public class EngineWorker : BackgroundService
{
    private readonly IRepository  _repo;
    private readonly Orchestrator _orchestrator;
    private readonly ILogger<EngineWorker> _log;
    private readonly int _intervalSeconds;
    private readonly bool _schedulerHabilitado;

    /// <summary>Huecos de ejecución simultánea (§10.6, pieza 3).</summary>
    private readonly SemaphoreSlim _slots;
    private readonly int _maxParalelo;

    /// <summary>Corridas despachadas y todavía en vuelo, para poder esperarlas al apagar.</summary>
    private readonly List<Task> _enVuelo = new();
    private readonly object _candado = new();

    // ── Barrido de lotes huérfanos (§9) ────────────────────────────────────────
    // Estado terminal que reemplaza el EN_PROCESO abandonado por un Engine que murió a mitad.
    // Se barre al arrancar (todo EN_PROCESO sin lease vigente es huérfano por definición) y luego
    // cada BarridoCadaTicks tics, para cubrir también una corrida que quedó colgada sin claim.
    private const string EstadoHuerfano = "INTERRUMPIDO";
    private const string MensajeHuerfano =
        "Ejecución interrumpida: el Engine finalizó a mitad de la corrida.";
    private const int BarridoCadaTicks = 4; // con tick de 30 s → barrido cada ~2 min

    public EngineWorker(
        IRepository repo,
        Orchestrator orchestrator,
        ILogger<EngineWorker> log,
        int schedulerIntervalSeconds = 30,
        int maxInterfacesEnParalelo = 1,
        bool schedulerHabilitado = true)
    {
        _repo             = repo;
        _orchestrator     = orchestrator;
        _log              = log;
        _intervalSeconds  = schedulerIntervalSeconds;
        _schedulerHabilitado = schedulerHabilitado;
        _maxParalelo      = Math.Max(1, maxInterfacesEnParalelo);
        _slots            = new SemaphoreSlim(_maxParalelo);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _log.LogInformation("IntegraRH Engine iniciando...");

        // Inicializar schema SQLite en primer arranque
        try
        {
            await _repo.EnsureSchemaAsync(stoppingToken);
            _log.LogInformation("Schema SQLite verificado.");
        }
        catch (Exception ex)
        {
            _log.LogCritical(ex, "Error al inicializar el schema SQLite. El servicio no puede continuar.");
            return;
        }

        // Scheduler apagado por configuración: no se reclama ni se ejecuta ninguna interfaz.
        // El proceso sigue vivo hasta el apagado.
        if (!_schedulerHabilitado)
        {
            _log.LogInformation(
                "Scheduler deshabilitado por configuración (IntegraRH:SchedulerHabilitado=false); no se ejecutarán interfaces.");
            try { await Task.Delay(Timeout.Infinite, stoppingToken); }
            catch (OperationCanceledException) { /* apagado */ }
            _log.LogInformation("IntegraRH Engine detenido.");
            return;
        }

        _log.LogInformation(
            "IntegraRH Engine activo. Verificando interfaces cada {Interval}s, hasta {Max} en paralelo.",
            _intervalSeconds, _maxParalelo);

        // Barrido inicial: cerrar lotes EN_PROCESO que quedaron huérfanos en una corrida anterior
        // (Engine muerto a mitad). Al arrancar no hay corrida propia en vuelo, así que lo que esté
        // EN_PROCESO sin lease vigente es, por definición, abandonado.
        await BarrerHuerfanosAsync(stoppingToken);

        // Loop principal del scheduler
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(_intervalSeconds));
        int tick = 0;

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            // Barrido periódico: cubre el caso raro de un lote que quedó EN_PROCESO mientras el
            // Engine sigue vivo (claim ya vencido sin dueño). Solo se toma lo que no está en vuelo.
            if (++tick % BarridoCadaTicks == 0)
                await BarrerHuerfanosAsync(stoppingToken);

            // Se despacha tantos huecos libres haya. Cada tarea reclama su propia interfaz;
            // si no hay pendientes, devuelve rápido y el costo del tick es un SELECT/UPDATE.
            var libres = _slots.CurrentCount;
            for (int i = 0; i < libres; i++)
            {
                var corrida = DespacharUnaAsync(stoppingToken);
                lock (_candado)
                {
                    _enVuelo.RemoveAll(t => t.IsCompleted);
                    _enVuelo.Add(corrida);
                }
            }
        }

        // Apagado: cada corrida cancelada cierra y reprograma su lote con token propio, así que
        // esperarlas es breve y deja la base consistente (sin lotes EN_PROCESO ni leases colgados).
        Task[] pendientes;
        lock (_candado) { pendientes = _enVuelo.ToArray(); }
        if (pendientes.Any(t => !t.IsCompleted))
        {
            _log.LogInformation("Esperando corridas en vuelo antes de detener...");
            try { await Task.WhenAll(pendientes); }
            catch { /* cada corrida ya registró su propio error */ }
        }

        _log.LogInformation("IntegraRH Engine detenido.");
    }

    /// <summary>
    /// Cierra lotes EN_PROCESO huérfanos (§9). Nunca lanza: un fallo del barrido no debe tumbar
    /// el scheduler, así que se loguea y se sigue. No toca corridas con lease vigente, propias o
    /// de otra instancia.
    /// </summary>
    private async Task BarrerHuerfanosAsync(CancellationToken ct)
    {
        try
        {
            var cerrados = await _repo.BarrerLotesHuerfanosAsync(EstadoHuerfano, MensajeHuerfano, ct);
            if (cerrados > 0)
                _log.LogWarning(
                    "Barrido de lotes huérfanos: {N} lote(s) EN_PROCESO cerrados como {Estado}.",
                    cerrados, EstadoHuerfano);
        }
        catch (OperationCanceledException) { /* apagado */ }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error en el barrido de lotes huérfanos: {Msg}", ex.Message);
        }
    }

    /// <summary>
    /// Toma un hueco del pool y ejecuta una corrida (claim + pipeline completo).
    /// Un error de una interfaz no debe detener el servicio ni a sus hermanas.
    /// </summary>
    private async Task DespacharUnaAsync(CancellationToken ct)
    {
        bool tomado;
        try { tomado = await _slots.WaitAsync(0, ct); }
        catch (OperationCanceledException) { return; } // apagado antes de arrancar

        if (!tomado) return; // sin hueco libre: otro despachador lo tomó

        try
        {
            await _orchestrator.ExecuteAsync(interfaceID: null, ct: ct);
        }
        catch (OperationCanceledException)
        {
            // Cancelación por apagado: el Orchestrador ya cerró y reprogramó en su finally.
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error en ciclo del scheduler: {Msg}", ex.Message);
        }
        finally
        {
            _slots.Release();
        }
    }
}
