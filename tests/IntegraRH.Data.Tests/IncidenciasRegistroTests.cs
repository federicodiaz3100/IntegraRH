using IntegraRH.Core.Exceptions;
using IntegraRH.Core.Models;
using IntegraRH.Data.Repositories;
using IntegraRH.Engine.Orchestration;
using Microsoft.Data.Sqlite;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>Registro idempotente de incidencias en el repositorio (diseño 3.3), sobre base temporal.</summary>
public sealed class IncidenciasRegistroTests : IDisposable
{
    private const string Motivo = "SIN_EQUIVALENCIA";
    private readonly string _path = TestDb.NewTempDbPath();
    private readonly SqliteRepository _repo;

    public IncidenciasRegistroTests()
    {
        TestDb.CreatePlain(_path, interfaces: 1);
        _repo = new SqliteRepository($"Data Source={_path}");
        _repo.EnsureSchemaAsync().GetAwaiter().GetResult();

        // Log_Incidencias.InterfaceID tiene FK a Config_Interfaces y las pruebas usan la interfaz 20.
        // Sin esta fila padre el INSERT falla con FOREIGN KEY constraint failed.
        using var conn = new SqliteConnection($"Data Source={_path}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO Config_Interfaces (InterfaceID, NombreInterface) VALUES (20, 'IF_PRUEBA_INCIDENCIAS')";
        cmd.ExecuteNonQuery();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { File.Delete(_path); } catch (IOException) { }
    }

    private static IncidenciaRegistro Registro(long lote, string valor = "A", string motivo = Motivo)
    {
        var modo = IncidenciaReglas.ModoEjecucion(esSimulacion: true);
        var clave = IncidenciaReglas.ClaveIdempotencia(20, "3710", "10000002", "contrato", "contract", motivo, valor, modo);
        return new IncidenciaRegistro(
            ClaveIdempotencia: clave,
            InterfaceID: 20,
            TenantId: "3710",
            Legajo: "10000002",
            Dominio: "contrato",
            DominioID: null,
            CampoDestino: "contract",
            CampoLogico: "contrato",
            ValorCrudo: valor,
            MotivoCodigo: motivo,
            Detalle: "prueba",
            Origen: "TRANSFORM",
            LoteID: lote,
            PasoOrden: 3,
            PasoNombre: "TRANSFORM_EstructurasVisma",
            ModoEjecucion: modo,
            ReconciliacionID: null,
            EndpointID_Destino: null,
            CausaDetalle: null,
            CausaPasoOrden: null);
    }

    private async Task MarcarResueltaAsync(long id)
    {
        using var conn = new SqliteConnection($"Data Source={_path}");
        await conn.OpenAsync();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE Log_Incidencias SET Estado = 'RESUELTA', TipoResolucion = 'RESUELTA_MANUAL' WHERE IncidenciaID = $id";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Alta_CreaFilaConEstadoAbiertaYEventoRegistrada()
    {
        var (id, creada) = await _repo.RegistrarIncidenciaAsync(Registro(813));

        Assert.True(creada);
        var inc = await _repo.GetIncidenciaAsync(id);
        Assert.NotNull(inc);
        Assert.Equal("ABIERTA", inc!.Estado);
        Assert.Equal(1, inc.Ocurrencias);
        Assert.Equal("SIMULACIÓN", inc.ModoEjecucion);
        var eventos = await _repo.GetIncidenciaEventosAsync(id);
        Assert.Single(eventos);
        Assert.Equal("REGISTRADA", eventos[0].Evento);
    }

    [Fact]
    public async Task MismoBloqueoEnMismoLote_NoIncrementaNiRegistraEvento()
    {
        var primera = await _repo.RegistrarIncidenciaAsync(Registro(813));
        var segunda = await _repo.RegistrarIncidenciaAsync(Registro(813));

        Assert.False(segunda.Creada);
        Assert.Equal(primera.IncidenciaID, segunda.IncidenciaID);
        var inc = await _repo.GetIncidenciaAsync(primera.IncidenciaID);
        Assert.Equal(1, inc!.Ocurrencias);
        Assert.Single(await _repo.GetIncidenciaEventosAsync(primera.IncidenciaID));
    }

    [Fact]
    public async Task MismoBloqueoEnOtroLote_IncrementaYRegistraReocurrencia()
    {
        var primera = await _repo.RegistrarIncidenciaAsync(Registro(813));
        var segunda = await _repo.RegistrarIncidenciaAsync(Registro(814));

        Assert.False(segunda.Creada);
        Assert.Equal(primera.IncidenciaID, segunda.IncidenciaID);
        var inc = await _repo.GetIncidenciaAsync(primera.IncidenciaID);
        Assert.Equal(2, inc!.Ocurrencias);
        Assert.Equal(814, inc.LoteID_Ultimo);
        var eventos = await _repo.GetIncidenciaEventosAsync(primera.IncidenciaID);
        Assert.Contains(eventos, e => e.Evento == "REOCURRENCIA");
    }

    [Fact]
    public async Task IncidenciaResuelta_SeguidaDelMismoBloqueo_CreaFilaNueva()
    {
        var primera = await _repo.RegistrarIncidenciaAsync(Registro(813));
        await MarcarResueltaAsync(primera.IncidenciaID);

        var nueva = await _repo.RegistrarIncidenciaAsync(Registro(814));

        Assert.True(nueva.Creada);
        Assert.NotEqual(primera.IncidenciaID, nueva.IncidenciaID);
    }

    [Fact]
    public async Task MotivoInexistente_LanzaIncidenciaConfiguracionException()
    {
        await Assert.ThrowsAsync<IncidenciaConfiguracionException>(
            () => _repo.RegistrarIncidenciaAsync(Registro(813, motivo: "NO_EXISTE")));
    }

    [Fact]
    public async Task SegundaAbiertaConMismaClave_FallaPorIndiceParcial()
    {
        var registro = Registro(813);
        await _repo.RegistrarIncidenciaAsync(registro);

        using var conn = new SqliteConnection($"Data Source={_path}");
        await conn.OpenAsync();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"INSERT INTO Log_Incidencias
                (ClaveIdempotencia, InterfaceID, Dominio, MotivoCodigo, Origen, LoteID_Origen, LoteID_Ultimo, PasoOrden, PasoNombre, ModoEjecucion)
                VALUES ($clave, 20, 'contrato', 'SIN_EQUIVALENCIA', 'TRANSFORM', 813, 813, 3, 'X', 'SIMULACIÓN')";
        cmd.Parameters.AddWithValue("$clave", registro.ClaveIdempotencia);

        var ex = await Assert.ThrowsAsync<SqliteException>(() => cmd.ExecuteNonQueryAsync());
        Assert.Equal(19, ex.SqliteErrorCode);
    }

    [Fact]
    public async Task EnsureSchemaDosVeces_NoFallaYSembraQuinceMotivos()
    {
        await _repo.EnsureSchemaAsync();

        var motivos = await _repo.GetIncidenciaMotivosAsync();
        Assert.Equal(15, motivos.Count);
    }

    [Fact]
    public async Task AccionesPermitidas_SinEquivalencia_IncluyenResueltaYDescartada()
    {
        var acciones = await _repo.GetAccionesPermitidasAsync(Motivo);

        Assert.Contains("RESUELTA_MANUAL", acciones);
        Assert.Contains("DESCARTADA_MANUAL", acciones);
    }

    // ── Registrador del Engine (E1) ───────────────────────────────────────────

    private static IntegrationContext Ctx(bool simulacion) => new()
    {
        InterfaceID = 20,
        LoteID = 813,
        Parametros = simulacion
            ? new Dictionary<string, string> { ["dryRun"] = "true" }
            : new Dictionary<string, string>()
    };

    private static IncidenciaBloqueo Bloqueo(string motivo = Motivo, string valor = "A") => new(
        Dominio: "contrato",
        DominioID: null,
        CampoDestino: "contract",
        CampoLogico: "contrato",
        ValorCrudo: valor,
        MotivoCodigo: motivo,
        Detalle: "prueba",
        Origen: "TRANSFORM",
        PasoOrden: 3,
        PasoNombre: "TRANSFORM_EstructurasVisma",
        ReconciliacionID: null,
        EndpointID_Destino: null,
        CausaDetalle: null,
        CausaPasoOrden: null);

    [Fact]
    public async Task Registrador_SimulacionYReal_EscribenElModoCorrecto()
    {
        var registrador = new IncidenciaRegistrador(_repo);

        var idSim = await registrador.RegistrarAsync(Ctx(simulacion: true), "3710", "10000002", Bloqueo(), default);
        var idReal = await registrador.RegistrarAsync(Ctx(simulacion: false), "3710", "10000002", Bloqueo(), default);

        Assert.NotNull(idSim);
        Assert.NotNull(idReal);
        Assert.NotEqual(idSim, idReal);
        Assert.Equal("SIMULACIÓN", (await _repo.GetIncidenciaAsync(idSim!.Value))!.ModoEjecucion);
        Assert.Equal("REAL", (await _repo.GetIncidenciaAsync(idReal!.Value))!.ModoEjecucion);
    }

    [Fact]
    public async Task Registrador_MotivoInexistente_DevuelveNull_YLaClaveQuedaEnElContexto()
    {
        var registrador = new IncidenciaRegistrador(_repo);
        var ctx = Ctx(simulacion: true);

        var id = await registrador.RegistrarAsync(ctx, "3710", "10000002", Bloqueo(motivo: "NO_EXISTE"), default);

        Assert.Null(id);
        Assert.Single(ctx.ClavesIncidenciaRegistradas);
    }

    [Fact]
    public async Task Registrador_ValorCrudoLargo_SeTruncaA500ConPuntosSuspensivos()
    {
        var registrador = new IncidenciaRegistrador(_repo);
        var largo = new string('x', 600);

        var id = await registrador.RegistrarAsync(Ctx(simulacion: true), "3710", "10000002", Bloqueo(valor: largo), default);

        var valor = (await _repo.GetIncidenciaAsync(id!.Value))!.ValorCrudo;
        Assert.Equal(IncidenciaRegistrador.LargoMaximoValorCrudo, valor.Length);
        Assert.EndsWith("…", valor);
    }

    [Fact]
    public async Task Registrador_CausaSinConsumir_SeEscribeComoFilaDeVariable()
    {
        var registrador = new IncidenciaRegistrador(_repo);
        var ctx = Ctx(simulacion: true);
        ctx.CausasIngesta[58] = new CausaIngesta("pickContrato", "DATO_PENDIENTE", 26, "INBOUND_PAGE_0", "dato pendiente", false);

        await registrador.EscribirCausasSinConsumirAsync(ctx, "3710", "10000002", default);

        var filas = await _repo.GetIncidenciasAsync(new IncidenciaFiltro(20, null, null, null, null, null));
        var fila = Assert.Single(filas);
        Assert.Equal("VARIABLE", fila.Dominio);
        Assert.Equal("pickContrato", fila.CampoDestino);
        Assert.Equal("DATO_PENDIENTE", fila.MotivoCodigo);
    }
}
