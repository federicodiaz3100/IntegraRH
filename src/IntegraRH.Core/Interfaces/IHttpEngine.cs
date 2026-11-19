using IntegraRH.Core.Models;

namespace IntegraRH.Core.Interfaces;

/// <summary>
/// Motor HTTP: ejecuta requests hacia APIs externas.
/// Abstrae HttpClient, manejo de headers, construcción de URL y retry.
/// </summary>
public interface IHttpEngine
{
    /// <summary>
    /// Ejecuta un HTTP request con los headers y parámetros dados.
    /// </summary>
    /// <param name="url">URL completa (base + ruta + query string ya construido).</param>
    /// <param name="method">Método HTTP: GET, POST, PUT, PATCH, DELETE.</param>
    /// <param name="headers">Headers HTTP a incluir (incluyendo Authorization).</param>
    /// <param name="body">Body del request (null para GET).</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <returns>HttpResponse con StatusCode y Body de la respuesta.</returns>
    Task<HttpResponse> SendAsync(
        string url,
        string method,
        Dictionary<string, string> headers,
        string? body = null,
        CancellationToken cancellationToken = default);
}
