using System.Text;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;

namespace IntegraRH.Engine.Auth;

/// <summary>
/// Proveedor de autenticación HTTP Basic.
/// Codifica Username:Password en Base64 y lo coloca en el header Authorization.
/// Usado por SAP SuccessFactors Sandbox y cualquier API con Basic Auth.
/// </summary>
public class BasicAuthProvider : IAuthProvider
{
    public Task<Dictionary<string, string>> GetHeadersAsync(
        ConfigAuthentication config,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(config.Username))
            throw new InvalidOperationException(
                $"[BasicAuth] Username no configurado para SistemaOrigen '{config.SistemaOrigen}'.");

        var credentials = $"{config.Username}:{config.Password ?? string.Empty}";
        var bytes       = Encoding.UTF8.GetBytes(credentials);
        var b64         = Convert.ToBase64String(bytes);

        return Task.FromResult(new Dictionary<string, string>
        {
            ["Authorization"] = $"Basic {b64}"
        });
    }
}
