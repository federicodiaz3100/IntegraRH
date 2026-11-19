using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using IntegraRH.Core.Interfaces;

namespace IntegraRH.Engine;

/// <summary>
/// Worker de retención de información histórica en la BD (lotes y sus hijos en cascada).
///
/// Cada 6 horas (y una primera pasada al arrancar) purga los lotes con
/// FechaInicio más antiguos que IntegraRH:LotesDiasRetencion días, reutilizando
/// <see cref="IRepository.PurgarHistoricoAsync"/> pero SOLO con DELETE (vacuum:false):
/// evita el coste/lock de reescribir el .db mientras el propio Engine escribe.
/// El VACUUM queda reservado para la barrida manual desde /mantenimiento.
///
/// Con dias &lt;= 0 la retención queda desactivada (default opt-in: el worker se
/// registra pero no borra nada hasta que el operador fija un número de días).
/// Nunca toca Config_*, Staging_RecordState, los checkpoint (Config_InterfaceCheckpoint)
/// ni el outbound no-ENVIADO. Purgar Staging_GenericData NO re-dispara la ingesta:
/// el watermark avanza por valor observado y vive aparte del staging.
/// </summary>
public class PurgaHistoricaWorker : BackgroundService
{
    internal static readonly TimeSpan Intervalo = TimeSpan.FromHours(6);

    private readonly IRepository _repo;
    private readonly IConfiguration _config;
    private readonly ILogger<PurgaHistoricaWorker> _log;

    public PurgaHistoricaWorker(
        IRepository repo, IConfiguration config, ILogger<PurgaHistoricaWorker> log)
    {
        _repo   = repo;
        _config = config;
        _log    = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var dias = DiasRetencion(_config);
        _log.LogInformation(
            "[Retencion-BD] Worker de purga historica activo. Retencion: {Dias} dias (0 = desactivado).",
            dias);

        // Primera pasada al arrancar (si está activo; con dias<=0 SafePurgaAsync no hace nada).
        await SafePurgaAsync(dias, stoppingToken);

        using var timer = new PeriodicTimer(Intervalo);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await SafePurgaAsync(DiasRetencion(_config), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break; // salida limpia al detener el servicio
            }
        }
    }

    private async Task SafePurgaAsync(int dias, CancellationToken ct)
    {
        if (dias <= 0) return; // retención desactivada

        try
        {
            var r = await _repo.PurgarHistoricoAsync(dias, vacuum: false, ct);
            if (r.Ejecutada && r.LotesEliminados > 0)
                _log.LogInformation(
                    "[Retencion-BD] {Lotes} lote(s) viejos purgados (retencion {Dias} dias): " +
                    "staging={Staging} pasos={Pasos} paginacion={Pag} recon-detalle={Recon} outbound={Out}. Sin VACUUM.",
                    r.LotesEliminados, dias, r.StagingGenericData, r.LogExecutionSteps,
                    r.LogPaginacionInbound, r.LogReconciliacionDetalle, r.OutboundEnviado);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // El worker no debe morir por un fallo de BD: se reintenta en el próximo tick.
            _log.LogError(ex, "[Retencion-BD] Fallo de la pasada; se reintentara en {Intervalo}.", Intervalo);
        }
    }

    /// <summary>Días de retención de BD. Default 0 = desactivado (opt-in).</summary>
    public static int DiasRetencion(IConfiguration config) =>
        config.GetValue("IntegraRH:LotesDiasRetencion", 0);
}
