using System.Net;
using IntegraRH.Engine.Http;
using Polly.CircuitBreaker;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Cubre el aislamiento por host del circuit breaker (HostCircuitBreakerRegistry):
/// el bug que motiva el cambio era un breaker GLOBAL que, al abrirlo un destino
/// inestable (GeoVictoria con blips de DNS/503), bloqueaba también a hosts sanos
/// (Visma/SAP) durante la ventana de break — un "noisy neighbor".
/// </summary>
public sealed class HostCircuitBreakerRegistryTests
{
    // Breaker que abre tras 2 fallos transitorios; break largo para que no cierre solo
    // durante el test (no probamos la reapertura por tiempo, sino el aislamiento).
    private static HostCircuitBreakerRegistry NuevoRegistry() =>
        new(handledEventsBeforeBreaking: 2, durationOfBreak: TimeSpan.FromMinutes(5));

    private static Task<HttpResponseMessage> Respuesta503() =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

    private static async Task TripAsync(HostCircuitBreakerRegistry reg, string host)
    {
        var policy = reg.GetOrCreate(host);
        // 2 resultados 503 = handled events → abre el circuito de ESE host.
        for (int i = 0; i < 2; i++)
            await policy.ExecuteAsync(() => Respuesta503());
    }

    [Fact]
    public void MismoHost_DevuelveLaMismaInstancia_Stateful()
    {
        var reg = NuevoRegistry();
        var a = reg.GetOrCreate("api.geovictoria.com");
        var b = reg.GetOrCreate("api.geovictoria.com");
        Assert.Same(a, b); // misma instancia → el estado (contadores) persiste
    }

    [Fact]
    public void DistintosHosts_DevuelvenDistintasInstancias_Aisladas()
    {
        var reg = NuevoRegistry();
        var geo = reg.GetOrCreate("api.geovictoria.com");
        var visma = reg.GetOrCreate("api.vismalatam.com");
        Assert.NotSame(geo, visma);
    }

    [Fact]
    public async Task HostInestable_AbreSuCircuito()
    {
        var reg = NuevoRegistry();
        await TripAsync(reg, "api.geovictoria.com");

        Assert.Equal(CircuitState.Open, reg.EstadoCircuito("api.geovictoria.com"));

        // Un nuevo intento contra el host caído es rechazado sin ejecutar el delegate.
        // Polly lanza BrokenCircuitException<HttpResponseMessage> (derivada) → ThrowsAny.
        var policy = reg.GetOrCreate("api.geovictoria.com");
        await Assert.ThrowsAnyAsync<BrokenCircuitException>(
            () => policy.ExecuteAsync(() => Respuesta503()));
    }

    [Fact]
    public async Task CircuitoAbiertoEnUnHost_NoAfectaAotroHost()
    {
        var reg = NuevoRegistry();
        await TripAsync(reg, "api.geovictoria.com"); // GeoVictoria cae

        // Este es el corazón del fix: otro host (Visma) sigue Closed y sus llamadas pasan.
        Assert.Equal(CircuitState.Open, reg.EstadoCircuito("api.geovictoria.com"));
        Assert.Equal(CircuitState.Closed, reg.EstadoCircuito("api.vismalatam.com"));

        var visma = reg.GetOrCreate("api.vismalatam.com");
        var resp = await visma.ExecuteAsync(() =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    [Fact]
    public void HostNuloOVacio_AgrupaBajoClaveUnica()
    {
        var reg = NuevoRegistry();
        Assert.Same(reg.GetOrCreate(null), reg.GetOrCreate(""));
        Assert.NotSame(reg.GetOrCreate(null), reg.GetOrCreate("api.x.com"));
    }
}
