using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;

namespace IntegraRH.Engine.Auth;

/// <summary>
/// Proveedor de autenticación por API Key.
/// El nombre del header y el prefijo se configuran en Config_AuthParams:
///   KeyHeaderName → nombre del header HTTP (ej: 'Authorization', 'X-Api-Key', 'api-key')
///   KeyPrefix     → prefijo antes del valor   (ej: 'Bearer ', 'Token ', '' vacío)
/// Si no están configurados, usa 'Authorization' y 'Bearer ' por default.
/// </summary>
public class ApiKeyAuthProvider : IAuthProvider
{
    public Task<Dictionary<string, string>> GetHeadersAsync(
        ConfigAuthentication config,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(config.ApiKey))
            throw new InvalidOperationException(
                $"[ApiKey] ApiKey no configurada para SistemaOrigen '{config.SistemaOrigen}'.");

        var headerName = config.GetParam("KeyHeaderName") ?? "Authorization";
        var prefix     = config.GetParam("KeyPrefix")     ?? "Bearer ";

        return Task.FromResult(new Dictionary<string, string>
        {
            [headerName] = $"{prefix}{config.ApiKey}"
        });
    }
}
