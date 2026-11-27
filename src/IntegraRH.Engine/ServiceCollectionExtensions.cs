using Microsoft.Extensions.DependencyInjection;
using IntegraRH.Core.Interfaces;
using IntegraRH.Engine.Auth;
using IntegraRH.Engine.Http;
using IntegraRH.Engine.Orchestration;
using Polly;
using Polly.Extensions.Http;

namespace IntegraRH.Engine;

/// <summary>
/// Extensiones de DI para registrar todos los servicios de IntegraRH.Engine.
/// Uso en Program.cs:
///   builder.Services.AddIntegraRHEngine(schedulerIntervalSeconds: 30,
///                                     maxInterfacesEnParalelo: 2,
///                                     leaseEjecucionSegundos: 300);
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddIntegraRHEngine(
        this IServiceCollection services,
        int schedulerIntervalSeconds = 30,
        int tokenRefreshIntervalSeconds = 300,
        int tokenRefreshUmbralMinutos = 15,
        int maxInterfacesEnParalelo = 1,
        int leaseEjecucionSegundos = 300,
        bool schedulerHabilitado = true)
    {
        // ── HTTP Clients con Polly retry + circuit breaker ─────────────────────

        // Breakers AISLADOS por host: un destino inestable no puede abrir un circuito global y
        // bloquear a los demás (ver HostCircuitBreakerRegistry). Es singleton porque cada breaker
        // de Polly es stateful y su instancia debe sobrevivir entre requests.
        var circuitBreakers = new HostCircuitBreakerRegistry();
        services.AddSingleton(circuitBreakers);

        // Cliente para llamadas a APIs externas (con retry + backoff + breaker por host).
        // El retry es stateless → una sola instancia basta. El breaker se resuelve por host en
        // cada request vía el delegate; se conserva el orden retry→breaker de antes.
        services.AddHttpClient("IntegraRH.Api")
            .SetHandlerLifetime(TimeSpan.FromMinutes(5))
            .AddPolicyHandler(GetRetryPolicy())
            .AddPolicyHandler((_, request) =>
                circuitBreakers.GetOrCreate(request.RequestUri?.Host));

        // Cliente para llamadas de autenticación (sin retry agresivo: 401 no debe reintentarse)
        services.AddHttpClient("IntegraRH.Auth")
            .SetHandlerLifetime(TimeSpan.FromMinutes(5))
            .AddPolicyHandler(GetAuthRetryPolicy());

        // ── Motor HTTP ────────────────────────────────────────────────────────
        services.AddSingleton<IHttpEngine, HttpEngine>();

        // ── Auth Factory + servicio de refresh de tokens ──────────────────────
        // AuthLocks: mutex por AuthID para que dos corridas paralelas no renueven la misma
        // credencial a la vez (§10.6).
        services.AddSingleton<AuthLocks>();
        services.AddSingleton<AuthProviderFactory>();
        services.AddSingleton<TokenRefreshService>();

        // ── Orchestration ─────────────────────────────────────────────────────
        services.AddSingleton<PaginationEngine>();
        services.AddSingleton<OutboundDispatcher>();
        services.AddSingleton<TenantSyncEngine>();
        services.AddSingleton<FieldMappingAutoConfigurator>();
        services.AddSingleton<IncidenciaRegistrador>();

        // Transform genérico configurable (consolidación staging -> JSON por plantilla)
        services.AddSingleton<IntegraRH.Core.Interfaces.ITransformStep,
            IntegraRH.Engine.Orchestration.StagingToJsonTransform>();

        // Primitiva de reconciliación origen->destino (anti-join + clasificación + enrutado por matriz)
        services.AddSingleton<IntegraRH.Core.Interfaces.ITransformStep,
            IntegraRH.Engine.Orchestration.ReconcileTransform>();
        services.AddSingleton<IntegraRH.Core.Interfaces.ITransformStep,
            IntegraRH.Engine.Orchestration.EstructurasVismaTransform>();

        services.AddSingleton<Orchestrator>(sp => new Orchestrator(
            sp.GetRequiredService<IRepository>(),
            sp.GetRequiredService<IExecutionLogger>(),
            sp.GetRequiredService<PaginationEngine>(),
            sp.GetRequiredService<OutboundDispatcher>(),
            sp.GetRequiredService<TenantSyncEngine>(),
            sp.GetRequiredService<TokenRefreshService>(),
            sp.GetRequiredService<IEnumerable<ITransformStep>>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Orchestrator>>(),
            leaseEjecucionSegundos,
            sp.GetService<IncidenciaRegistrador>()));

        // ── Worker (scheduler loop) ───────────────────────────────────────────
        services.AddSingleton<EngineWorker>(sp => new EngineWorker(
            sp.GetRequiredService<IRepository>(),
            sp.GetRequiredService<Orchestrator>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<EngineWorker>>(),
            schedulerIntervalSeconds,
            maxInterfacesEnParalelo,
            schedulerHabilitado));

        services.AddHostedService(sp => sp.GetRequiredService<EngineWorker>());

        // ── Worker de refresh de tokens OAuth (OPCIONAL, keep-alive de conexiones) ──
        // Se registra solo si el intervalo es > 0. Con 0 queda desactivado y el
        // refresh pasa a estar a cargo del paso AUTH_REFRESH de la interfaz de bootstrap.
        if (tokenRefreshIntervalSeconds > 0)
        {
            services.AddSingleton<TokenRefreshWorker>(sp => new TokenRefreshWorker(
                sp.GetRequiredService<TokenRefreshService>(),
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<TokenRefreshWorker>>(),
                tokenRefreshIntervalSeconds,
                tokenRefreshUmbralMinutos));

            services.AddHostedService(sp => sp.GetRequiredService<TokenRefreshWorker>());
        }

        // ── Worker de retención de salidas JSON (destinos outbound file://) ────
        // Purga integrarh_*.json de más de IntegraRH:SalidaJsonDiasRetencion días
        // (0 o menos desactiva la purga; el worker sigue registrado y no hace nada).
        services.AddHostedService<SalidaJsonCleanupWorker>();

        // ── Worker de retención de histórico en BD (lotes + cascada) ──────────
        // Purga lotes con FechaInicio más antigua que IntegraRH:LotesDiasRetencion días
        // mediante DELETE (sin VACUUM). Con 0 o menos desactiva la purga (opt-in);
        // el worker sigue registrado y no hace nada. El VACUUM queda para /mantenimiento.
        services.AddHostedService<PurgaHistoricaWorker>();

        return services;
    }

    // ── Políticas Polly ───────────────────────────────────────────────────────

    /// <summary>
    /// Retry con backoff exponencial para errores transitorios (5xx, timeout, network).
    /// 3 reintentos: 2s, 4s, 8s.
    /// </summary>
    private static IAsyncPolicy<HttpResponseMessage> GetRetryPolicy() =>
        HttpPolicyExtensions
            .HandleTransientHttpError()
            .OrResult(r => r.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
            .WaitAndRetryAsync(
                retryCount: 3,
                sleepDurationProvider: attempt => TimeSpan.FromSeconds(Math.Pow(2, attempt)),
                onRetry: (outcome, timespan, attempt, _) =>
                {
                    Console.WriteLine(
                        $"[Polly] Reintento {attempt} después de {timespan.TotalSeconds}s. " +
                        $"HTTP: {outcome.Result?.StatusCode}");
                });

    /// <summary>
    /// Para auth: solo 1 reintento (evitar bloqueos por reintentar 401).
    /// </summary>
    private static IAsyncPolicy<HttpResponseMessage> GetAuthRetryPolicy() =>
        HttpPolicyExtensions
            .HandleTransientHttpError()
            .WaitAndRetryAsync(1, _ => TimeSpan.FromSeconds(2));
}
