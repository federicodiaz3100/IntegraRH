using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using IntegraRH.Core.Interfaces;
using IntegraRH.Engine.Http;

namespace IntegraRH.Engine;

/// <summary>
/// Worker de retención de salidas JSON "archivo" (destinos outbound file://).
///
/// Cada 6 horas escanea los directorios de todos los endpoints con URL_Base
/// file:// (incluidos inactivos, para no dejar huérfanos) y borra los archivos
/// integrarh_*.json con más de IntegraRH:SalidaJsonDiasRetencion días.
/// Con dias &lt;= 0 la purga queda desactivada.
///
/// Solo toca archivos que matchean el patrón propio (FileDestination.PatronArchivos):
/// cualquier otro contenido del directorio es intocable. Como los archivos solo se
/// escriben al consumar el dispatch (estado ENVIADO), la retención por edad nunca
/// borra datos no entregados.
/// </summary>
public class SalidaJsonCleanupWorker : BackgroundService
{
    internal static readonly TimeSpan Intervalo = TimeSpan.FromHours(6);

    private readonly IRepository _repo;
    private readonly IConfiguration _config;
    private readonly ILogger<SalidaJsonCleanupWorker> _log;

    public SalidaJsonCleanupWorker(
        IRepository repo, IConfiguration config, ILogger<SalidaJsonCleanupWorker> log)
    {
        _repo   = repo;
        _config = config;
        _log    = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var dias = DiasRetencion(_config);
        _log.LogInformation(
            "[Retencion] Worker de salidas JSON activo. Retencion: {Dias} dias (0 = purga desactivada).",
            dias);

        // Primera pasada al arrancar (liviana: solo borra si hay archivos viejos).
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
        if (dias <= 0) return;

        try
        {
            var urls = await _repo.GetFileOutputDirsAsync(ct);
            foreach (var url in urls)
            {
                ct.ThrowIfCancellationRequested();
                string dir;
                try
                {
                    dir = FileDestination.ResolverDirectorio(url);
                }
                catch (ArgumentException ex)
                {
                    _log.LogWarning("[Retencion] {Message}", ex.Message);
                    continue;
                }

                var borrados = PurgarDirectorio(dir, dias, DateTimeOffset.Now, _log);
                if (borrados > 0)
                    _log.LogInformation(
                        "[Retencion] {Dir}: {Count} archivo(s) JSON de mas de {Dias} dias eliminados.",
                        dir, borrados, dias);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // El worker no debe morir por un fallo de BD/disco: se reintenta en el próximo tick.
            _log.LogError(ex, "[Retencion] Fallo de la pasada; se reintentara en {Intervalo}.", Intervalo);
        }
    }

    public static int DiasRetencion(IConfiguration config) =>
        config.GetValue("IntegraRH:SalidaJsonDiasRetencion", 30);

    /// <summary>
    /// Borra del directorio los integrarh_*.json con LastWriteTime anterior a
    /// `ahora - dias`. Método puro (sin estado) para tests directos.
    /// Retorna la cantidad de archivos eliminados. Un archivo que no se puede
    /// borrar (bloqueado por el consumidor) se registra y se omite: no aborta la pasada.
    /// </summary>
    internal static int PurgarDirectorio(
        string dir, int dias, DateTimeOffset ahora, ILogger log)
    {
        if (dias <= 0 || !Directory.Exists(dir)) return 0;

        var umbral = ahora.AddDays(-dias).UtcDateTime;
        int borrados = 0;

        foreach (var archivo in Directory.EnumerateFiles(dir, FileDestination.PatronArchivos))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(archivo) < umbral)
                {
                    File.Delete(archivo);
                    borrados++;
                }
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "[Retencion] No se pudo borrar {Archivo}; se omitira.", archivo);
            }
        }

        return borrados;
    }
}
