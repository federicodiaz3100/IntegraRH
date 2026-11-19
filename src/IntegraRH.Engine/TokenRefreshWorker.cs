using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using IntegraRH.Engine.Auth;

namespace IntegraRH.Engine;

/// <summary>
/// Worker OPCIONAL que mantiene vivas las conexiones OAuth de forma proactiva.
///
/// Delega la lógica de renovación en TokenRefreshService (compartido con el paso
/// AUTH_REFRESH de las interfaces). Corre en su propio loop cada N segundos y
/// renueva anticipadamente los tokens que vencen dentro de un umbral.
///
/// Es una red de seguridad para sistemas sin interfaz asociada (ej: Visma en
/// configuración inicial). Se puede desactivar poniendo
/// IntegraRH:TokenRefreshIntervalSeconds = 0 en appsettings; en ese caso el worker
/// no se registra y el refresh queda a cargo del paso AUTH_REFRESH de la interfaz
/// de bootstrap.
/// </summary>
public class TokenRefreshWorker : BackgroundService
{
    private readonly TokenRefreshService _refreshService;
    private readonly ILogger<TokenRefreshWorker> _log;
    private readonly int _intervalSeconds;
    private readonly int _umbralMinutos;

    public TokenRefreshWorker(
        TokenRefreshService refreshService,
        ILogger<TokenRefreshWorker> log,
        int intervalSeconds = 300,
        int umbralMinutos = 15)
    {
        _refreshService = refreshService;
        _log = log;
        _intervalSeconds = intervalSeconds;
        _umbralMinutos = umbralMinutos;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _log.LogInformation(
            "[TokenRefresh] Worker activo. Revisando tokens OAuth cada {Interval}s (umbral de renovación: {Umbral} min).",
            _intervalSeconds, _umbralMinutos);

        // Primera pasada inmediata al arrancar, para dejar tokens frescos desde el inicio.
        await SafeRefreshAsync(stoppingToken);

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(_intervalSeconds));

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await SafeRefreshAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break; // salida limpia al detener el servicio
            }
        }

        _log.LogInformation("[TokenRefresh] Worker detenido.");
    }

    private async Task SafeRefreshAsync(CancellationToken ct)
    {
        try
        {
            await _refreshService.RefrescarVencidosAsync(_umbralMinutos, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "[TokenRefresh] Error en ciclo de refresh: {Msg}", ex.Message);
        }
    }
}
