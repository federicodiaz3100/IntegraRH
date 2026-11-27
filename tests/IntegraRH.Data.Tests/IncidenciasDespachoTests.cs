using System.Reflection;
using System.Runtime.ExceptionServices;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;
using IntegraRH.Data.Repositories;
using IntegraRH.Engine.Orchestration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Repositorio de prueba para el despachador: sirve el endpoint y la cola de payloads desde memoria,
/// registra los estados finales de cada despacho y reenvía el resto de llamadas al repositorio real
/// (que escribe las incidencias en la base temporal).
/// </summary>
public class ColaFalsaRepository : DispatchProxy
{
    public ConfigEndpoint Endpoint { get; set; } = new();
    public List<OutboundPayload> Pendientes { get; set; } = new();
    /// <summary>Resultado y estado de cola de cada FinalizarDespachoAsync, con formato "RESULTADO:ESTADO_COLA".</summary>
    public List<string> Finalizados { get; } = new();
    public IRepository? Real { get; set; }
    private long _siguienteDespacho = 1;

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method is null) throw new InvalidOperationException("Método no soportado por la cola falsa.");
        switch (method.Name)
        {
            case nameof(IRepository.GetEndpointAsync):
                return Completado(method, Endpoint);
            case nameof(IRepository.GetPendingOutboundAsync):
                return Completado(method, Pendientes.ToList());
            case nameof(IRepository.IniciarDespachoAsync):
                return Completado(method, _siguienteDespacho++);
            case nameof(IRepository.FinalizarDespachoAsync):
                Finalizados.Add($"{args![1]}:{args[2]}");
                return Completado(method, null);
        }

        try
        {
            return method.Invoke(Real, args);
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            throw;
        }
    }

    private static object Completado(MethodInfo metodo, object? valor)
    {
        if (metodo.ReturnType == typeof(Task))
            return Task.CompletedTask;
        var tipo = metodo.ReturnType.GetGenericArguments()[0];
        return typeof(Task).GetMethod(nameof(Task.FromResult))!
            .MakeGenericMethod(tipo)
            .Invoke(null, new[] { valor })!;
    }
}

/// <summary>Destino HTTP de prueba: responde lo indicado o lanza la excepción indicada, y cuenta las llamadas.</summary>
public sealed class HttpFalso : IHttpEngine
{
    public int Llamadas { get; private set; }
    public Func<HttpResponse>? Respuesta { get; init; }
    public Exception? Excepcion { get; init; }

    public Task<HttpResponse> SendAsync(
        string url,
        string method,
        Dictionary<string, string> headers,
        string? body = null,
        CancellationToken cancellationToken = default)
    {
        Llamadas++;
        if (Excepcion is not null)
            throw Excepcion;
        return Task.FromResult(Respuesta!());
    }
}

/// <summary>
/// Destino de despacho (M-E2). Usa el DispatchProxy de System.Reflection para la cola, sin paquetes de mocking.
/// Un payload con Intentos=2 alcanza MaxIntentos (3) con un solo fallo, así que la prueba no cambia la constante.
/// </summary>
public sealed class IncidenciasDespachoTests : IDisposable
{
    private const int Destino = 58;
    private readonly string _path = TestDb.NewTempDbPath();
    private readonly SqliteRepository _real;

    public IncidenciasDespachoTests()
    {
        TestDb.CreatePlain(_path, interfaces: 1);
        _real = new SqliteRepository($"Data Source={_path}");
        _real.EnsureSchemaAsync().GetAwaiter().GetResult();

        // Log_Incidencias.InterfaceID tiene FK a Config_Interfaces; la prueba usa la interfaz 20.
        using var conn = new SqliteConnection($"Data Source={_path}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO Config_Interfaces (InterfaceID, NombreInterface) VALUES (20, 'IF_PRUEBA_DESPACHO')";
        cmd.ExecuteNonQuery();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { File.Delete(_path); } catch (IOException) { }
    }

    private static IntegrationContext Ctx() => new()
    {
        InterfaceID = 20,
        LoteID = 813,
        PasoOrden = 3,
        PasoNombre = "OUTBOUND_API"
    };

    private static ConfigEndpoint Endpoint() => new()
    {
        EndpointID = Destino,
        NombreEndpoint = "Destino de prueba",
        URL_Base = "http://127.0.0.1:9",
        RutaEndpoint = "api/destino",
        MetodoHTTP = "POST"
    };

    private static OutboundPayload Payload(long outboundID, long lote, int intentos = 2) => new()
    {
        OutboundID = outboundID,
        LoteID = lote,
        InterfaceID = 20,
        EndpointID_Destino = Destino,
        PayloadJSON = "{}",
        Intentos = intentos
    };

    private (IRepository Repo, ColaFalsaRepository Cola) Cola(params OutboundPayload[] pendientes)
    {
        var repo = DispatchProxy.Create<IRepository, ColaFalsaRepository>();
        var cola = (ColaFalsaRepository)(object)repo;
        cola.Real = _real;
        cola.Endpoint = Endpoint();
        cola.Pendientes = pendientes.ToList();
        return (repo, cola);
    }

    private static HttpFalso Http(int status, string body = "ok") => new()
    {
        Respuesta = () => new HttpResponse { StatusCode = status, Body = body, ErrorMessage = status >= 400 ? "rechazado" : null }
    };

    [Fact]
    public async Task DestinoRechaza_AlAgotarIntentos_RegistraDestinoRechazado()
    {
        var (repo, cola) = Cola(Payload(7, 813));
        var despachador = new OutboundDispatcher(repo, Http(500), null!, NullLogger<OutboundDispatcher>.Instance,
            new IncidenciaRegistrador(repo));

        var r = await despachador.DispatchAsync(Ctx(), Destino);

        Assert.NotNull(r.FalloResumen);
        Assert.Contains("FALLO:ERROR", cola.Finalizados);
        var inc = Assert.Single(await _real.GetIncidenciasAsync(new IncidenciaFiltro(20, null, "DESTINO_RECHAZADO", null, null, null)));
        Assert.Equal("OUTBOUND", inc.Dominio);
        Assert.Equal("OutboundID", inc.CampoDestino);
        Assert.Equal("7", inc.ValorCrudo);
        Assert.Equal(string.Empty, inc.Legajo);
    }

    [Fact]
    public async Task ExcepcionDeTransporte_AlAgotarIntentos_TambienRegistraDestinoRechazado()
    {
        var (repo, cola) = Cola(Payload(7, 813));
        var http = new HttpFalso { Excepcion = new HttpRequestException("sin conexión") };
        var despachador = new OutboundDispatcher(repo, http, null!, NullLogger<OutboundDispatcher>.Instance,
            new IncidenciaRegistrador(repo));

        await despachador.DispatchAsync(Ctx(), Destino);

        Assert.Contains("FALLO:ERROR", cola.Finalizados);
        Assert.Single(await _real.GetIncidenciasAsync(new IncidenciaFiltro(20, null, "DESTINO_RECHAZADO", null, null, null)));
    }

    [Fact]
    public async Task Reintento_NoRegistraIncidencia()
    {
        var (repo, cola) = Cola(Payload(7, 813, intentos: 0));
        var despachador = new OutboundDispatcher(repo, Http(500), null!, NullLogger<OutboundDispatcher>.Instance,
            new IncidenciaRegistrador(repo));

        await despachador.DispatchAsync(Ctx(), Destino);

        Assert.Contains("FALLO:REINTENTO", cola.Finalizados);
        Assert.Empty(await _real.GetIncidenciasAsync(new IncidenciaFiltro(20, null, "DESTINO_RECHAZADO", null, null, null)));
    }

    [Fact]
    public async Task SinRegistrador_ElDespachoNoCambia()
    {
        var (repo, cola) = Cola(Payload(7, 813));
        var despachador = new OutboundDispatcher(repo, Http(500), null!, NullLogger<OutboundDispatcher>.Instance);

        var r = await despachador.DispatchAsync(Ctx(), Destino);

        Assert.NotNull(r.FalloResumen);
        Assert.Contains("FALLO:ERROR", cola.Finalizados);
    }

    [Fact]
    public async Task SoloLoteID_DrenaSoloLosPayloadsDeEseLote()
    {
        var (repo, cola) = Cola(Payload(7, 813), Payload(8, 999));
        var http = Http(200);
        var despachador = new OutboundDispatcher(repo, http, null!, NullLogger<OutboundDispatcher>.Instance);

        await despachador.DispatchAsync(Ctx(), Destino, soloLoteID: 813);

        Assert.Equal(1, http.Llamadas);
        Assert.Equal(new[] { "ENVIADO:ENVIADO" }, cola.Finalizados);
    }

    [Fact]
    public async Task SinSoloLoteID_DrenaTodaLaCola()
    {
        var (repo, cola) = Cola(Payload(7, 813), Payload(8, 999));
        var http = Http(200);
        var despachador = new OutboundDispatcher(repo, http, null!, NullLogger<OutboundDispatcher>.Instance);

        await despachador.DispatchAsync(Ctx(), Destino);

        Assert.Equal(2, http.Llamadas);
        Assert.Equal(2, cola.Finalizados.Count);
    }
}
