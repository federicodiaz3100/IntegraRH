using Microsoft.Extensions.Logging;
using IntegraRH.Core.Interfaces;

namespace IntegraRH.Engine.Auth;

/// <summary>
/// Servicio compartido de renovación de tokens OAuth.
/// Centraliza la lógica usada tanto por:
///   - TokenRefreshWorker (opcional): refresh proactivo de fondo
///   - Paso AUTH_REFRESH de una interfaz: refresh declarativo dentro del pipeline
///
/// Renueva todas las autenticaciones OAuth activas cuyo token esté por vencer
/// dentro de un umbral de minutos. Robusto: si un sistema falla, loguea y sigue
/// con el resto (no corta el servicio).
/// </summary>
public class TokenRefreshService
{
    private readonly IRepository _repo;
    private readonly AuthProviderFactory _authFactory;
    private readonly ILogger<TokenRefreshService> _log;

    public TokenRefreshService(
        IRepository repo,
        AuthProviderFactory authFactory,
        ILogger<TokenRefreshService> log)
    {
        _repo = repo;
        _authFactory = authFactory;
        _log = log;
    }

    /// <summary>
    /// Revisa las auth OAuth activas y renueva las que vencen dentro del umbral.
    /// Retorna (renovados, fallidos).
    /// </summary>
    public async Task<(int renovados, int fallidos)> RefrescarVencidosAsync(
        int umbralMinutos, CancellationToken ct = default)
    {
        var authIds = await _repo.GetAuthIdsOAuthActivasAsync(ct);
        if (authIds.Count == 0)
        {
            _log.LogDebug("[TokenRefresh] No hay autenticaciones OAuth activas.");
            return (0, 0);
        }

        int renovados = 0, fallidos = 0;

        foreach (var authId in authIds)
        {
            ct.ThrowIfCancellationRequested();

            var auth = await _repo.GetAuthAsync(authId, ct);
            if (auth is null) continue;

            // Vigente considerando el umbral anticipado → no se toca.
            if (auth.TokenVigente(umbralMinutos))
            {
                _log.LogDebug(
                    "[TokenRefresh] {Sistema} (AuthID {Id}): token vigente hasta {Exp:u}, sin acción.",
                    auth.SistemaOrigen, auth.AuthID, auth.FechaExpiracionToken);
                continue;
            }

            // Forzar login real: invalidar el token en memoria para que el provider
            // ejecute el flujo completo y persista el token nuevo con su expiración real.
            auth.TokenActual = null;
            auth.FechaExpiracionToken = null;

            try
            {
                _log.LogInformation(
                    "[TokenRefresh] {Sistema} (AuthID {Id}): token por vencer o ausente, renovando...",
                    auth.SistemaOrigen, auth.AuthID);

                await _authFactory.GetHeadersAsync(auth, ct);
                renovados++;

                _log.LogInformation(
                    "[TokenRefresh] {Sistema} (AuthID {Id}): token renovado. Nueva expiración: {Exp:u}.",
                    auth.SistemaOrigen, auth.AuthID, auth.FechaExpiracionToken);
            }
            catch (Exception ex)
            {
                fallidos++;
                _log.LogError(ex,
                    "[TokenRefresh] {Sistema} (AuthID {Id}): fallo al renovar token: {Msg}",
                    auth.SistemaOrigen, auth.AuthID, ex.Message);
            }
        }

        return (renovados, fallidos);
    }
}
