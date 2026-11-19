using System.Text;
using IntegraRH.Core.Interfaces;
using CoreHttpResponse = IntegraRH.Core.Models.HttpResponse;

namespace IntegraRH.Engine.Http;

/// <summary>
/// Motor HTTP del framework IntegraRH.
/// Abstrae HttpClient, agrega headers, construye el request y normaliza la respuesta.
/// El retry con Polly se configura en el IHttpClientFactory (Program.cs).
/// </summary>
public class HttpEngine : IHttpEngine
{
    private readonly IHttpClientFactory _httpFactory;

    public HttpEngine(IHttpClientFactory httpFactory)
    {
        _httpFactory = httpFactory;
    }

    public async Task<CoreHttpResponse> SendAsync(
        string url,
        string method,
        Dictionary<string, string> headers,
        string? body = null,
        CancellationToken cancellationToken = default)
    {
        var client  = _httpFactory.CreateClient("IntegraRH.Api");
        var httpMethod = new HttpMethod(method.ToUpperInvariant());

        using var request = new HttpRequestMessage(httpMethod, url);

        // Agregar headers (Authorization, Accept, Tenant, etc.)
        foreach (var (key, value) in headers)
            request.Headers.TryAddWithoutValidation(key, value);

        // Agregar body si corresponde (POST, PUT, PATCH)
        if (!string.IsNullOrEmpty(body) &&
            httpMethod != HttpMethod.Get &&
            httpMethod != HttpMethod.Delete)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        try
        {
            var response = await client.SendAsync(request, cancellationToken);
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);

            return new CoreHttpResponse
            {
                StatusCode = (int)response.StatusCode,
                Body       = responseBody
            };
        }
        catch (HttpRequestException ex)
        {
            return new CoreHttpResponse
            {
                StatusCode    = (int)(ex.StatusCode ?? System.Net.HttpStatusCode.ServiceUnavailable),
                Body          = string.Empty,
                ErrorMessage  = ex.Message
            };
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            return new CoreHttpResponse
            {
                StatusCode   = 408, // Request Timeout
                Body         = string.Empty,
                ErrorMessage = $"Timeout: {ex.Message}"
            };
        }
    }
}
