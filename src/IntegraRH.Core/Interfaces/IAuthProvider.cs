using IntegraRH.Core.Models;

namespace IntegraRH.Core.Interfaces;

/// <summary>
/// Contrato para todos los proveedores de autenticación.
/// Cada TipoAuth tiene su implementación concreta en IntegraRH.Engine.Auth.
/// 
/// Implementaciones:
///   BasicAuthProvider         → TipoAuth.Basic
///   ApiKeyAuthProvider        → TipoAuth.ApiKey
///   OAuthClientCredProvider   → TipoAuth.OAuthClientCredentials
///   SamlBearerAuthProvider    → TipoAuth.OAuthSamlBearer
/// </summary>
public interface IAuthProvider
{
    /// <summary>
    /// Construye el/los header(s) de autorización HTTP para la configuración dada.
    /// Para tipos OAuth, verifica y renueva el token cacheado si es necesario.
    /// </summary>
    /// <param name="config">Configuración de autenticación incluyendo parámetros extendidos.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <returns>
    /// Diccionario con los headers HTTP a agregar al request.
    /// Ej: { "Authorization": "Bearer eyJ..." }
    /// Ej: { "Authorization": "Basic dXNlcjpwYXNz" }
    /// </returns>
    Task<Dictionary<string, string>> GetHeadersAsync(
        ConfigAuthentication config,
        CancellationToken cancellationToken = default);
}
