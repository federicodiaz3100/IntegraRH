using System.Collections.Concurrent;
using Polly;
using Polly.CircuitBreaker;
using Polly.Extensions.Http;

namespace IntegraRH.Engine.Http;

/// <summary>
/// Registry de circuit breakers AISLADOS por host.
///
/// Antes el Engine usaba una ÚNICA instancia de <c>CircuitBreakerAsync</c> compartida por todo
/// el HttpClient con nombre "IntegraRH.Api". Como la política de Polly es stateful, un host
/// inestable (p. ej. GeoVictoria con blips de DNS/503) abría EL circuito global y bloqueaba
/// también a hosts sanos (Visma, SAP): un "noisy neighbor".
///
/// Este registry crea y cachea un breaker stateful POR HOST (<see cref="Uri.Host"/>), de modo
/// que abrir el circuito de un destino no afecta a los demás. La instancia por host se reutiliza
/// para que el estado (contadores / Open / HalfOpen) persista entre requests.
/// </summary>
public sealed class HostCircuitBreakerRegistry
{
    private readonly ConcurrentDictionary<string, AsyncCircuitBreakerPolicy<HttpResponseMessage>> _breakers =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly int      _handledEventsBeforeBreaking;
    private readonly TimeSpan _durationOfBreak;

    public HostCircuitBreakerRegistry(
        int      handledEventsBeforeBreaking = 5,
        TimeSpan? durationOfBreak            = null)
    {
        _handledEventsBeforeBreaking = handledEventsBeforeBreaking;
        _durationOfBreak             = durationOfBreak ?? TimeSpan.FromSeconds(30);
    }

    /// <summary>
    /// Devuelve (creándolo si no existe) el breaker correspondiente al host. La misma clave
    /// devuelve siempre la misma instancia stateful; hosts distintos, breakers independientes.
    /// </summary>
    public IAsyncPolicy<HttpResponseMessage> GetOrCreate(string? host) =>
        _breakers.GetOrAdd(Normalize(host), _ =>
            HttpPolicyExtensions
                .HandleTransientHttpError()
                .CircuitBreakerAsync(_handledEventsBeforeBreaking, _durationOfBreak));

    /// <summary>
    /// Estado actual del circuito de un host. <see cref="CircuitState.Closed"/> si el host aún
    /// no generó un breaker (nunca se lo usó). Expuesto para tests y diagnóstico.
    /// </summary>
    public CircuitState EstadoCircuito(string? host) =>
        _breakers.TryGetValue(Normalize(host), out var breaker) ? breaker.CircuitState : CircuitState.Closed;

    private static string Normalize(string? host) =>
        string.IsNullOrWhiteSpace(host) ? "(desconocido)" : host.Trim();
}
