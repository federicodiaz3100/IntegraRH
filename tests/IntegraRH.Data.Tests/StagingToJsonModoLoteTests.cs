using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;
using IntegraRH.Data.Repositories;
using IntegraRH.Engine.Orchestration;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Unidad de entrega de StagingToJson según el destino (Config_EndpointParams):
///   - sin 'PayloadPorLote' → un payload por entidad (comportamiento histórico, ideal para APIs);
///   - 'PayloadPorLote'=true → UN payload con el array de todas las entidades del lote
///     (destinos file://: un archivo por corrida con todas las novedades).
/// </summary>
public sealed class StagingToJsonModoLoteTests : IDisposable
{
    private readonly string _dbPath;
    private readonly string _cs;
    private readonly SqliteRepository _repo;

    public StagingToJsonModoLoteTests()
    {
        _dbPath = TestDb.NewTempDbPath();
        TestDb.CreatePlain(_dbPath);
        _cs = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString();
        _repo = new SqliteRepository(_cs);

        using var conn = new SqliteConnection(_cs);
        conn.Open();
        // Inbound (endpoint 50) con sus field mappings: employeeId (clave) y dept
        TestDb.Exec(conn,
            "INSERT INTO Config_Endpoints (EndpointID, SistemaOrigen, NombreEndpoint, URL_Base, RutaEndpoint) " +
            "VALUES (50, 'GEO', 'Punches', 'https://api.example', '/punches')");
        TestDb.Exec(conn,
            "INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, NombreCampoDestino, EsActivo) " +
            "VALUES (50, '$.id', 'Value001', 'employeeId', 1)");
        TestDb.Exec(conn,
            "INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, NombreCampoDestino, EsActivo) " +
            "VALUES (50, '$.cat', 'Value002', 'dept', 1)");
        // Dos entidades en el lote 101
        TestDb.Exec(conn,
            "INSERT INTO Staging_GenericData (EndpointID, LoteID, Value001, Value002) VALUES (50, 101, 'A', 'Oficina')");
        TestDb.Exec(conn,
            "INSERT INTO Staging_GenericData (EndpointID, LoteID, Value001, Value002) VALUES (50, 101, 'B', 'Chofer')");
        // Transform mappings de la interfaz 1
        TestDb.Exec(conn,
            "INSERT INTO Config_TransformMappings (InterfaceID, CampoDestino, EndpointIDOrigen, NombreCampoOrigen, EsClaveConsolidacion, Orden) " +
            "VALUES (1, 'employeeId', 50, 'employeeId', 1, 1)");
        TestDb.Exec(conn,
            "INSERT INTO Config_TransformMappings (InterfaceID, CampoDestino, EndpointIDOrigen, NombreCampoOrigen, EsClaveConsolidacion, Orden) " +
            "VALUES (1, 'dept', 50, 'dept', 0, 2)");
    }

    public void Dispose() => TestDb.CleanupDb(_dbPath);

    /// <summary>Destino file:// con el modo de payload pedido (null = no declara el parámetro).</summary>
    private int CrearDestino(string? modoPayloadLote, string? envelope = null)
    {
        using var conn = new SqliteConnection(_cs);
        conn.Open();
        TestDb.Exec(conn,
            "INSERT INTO Config_Endpoints (EndpointID, SistemaOrigen, NombreEndpoint, URL_Base, RutaEndpoint) " +
            "VALUES (60, 'SALIDA', 'Salida JSON', 'file://C:\\Temp\\salidas', '')");
        if (modoPayloadLote is not null)
            TestDb.Exec(conn,
                "INSERT INTO Config_EndpointParams (EndpointID, NombreParametro, ValorParametro, EsActivo) " +
                "VALUES (60, 'PayloadPorLote', $v, 1)", ("$v", modoPayloadLote));
        if (envelope is not null)
            TestDb.Exec(conn,
                "INSERT INTO Config_EndpointParams (EndpointID, NombreParametro, ValorParametro, EsActivo) " +
                "VALUES (60, 'EnvelopeInformativo', $v, 1)", ("$v", envelope));
        return 60;
    }

    private async Task<List<string>> EjecutarYLeerPayloads(
        int destinoID, string? filtro = null, StagingResult? auditoria = null)
    {
        var transform = new StagingToJsonTransform(_repo, NullLogger<StagingToJsonTransform>.Instance);
        var ctx = new IntegrationContext
        {
            LoteID = 101, InterfaceID = 1, NombreInterface = "Geo",
            FiltroPaso = filtro, Auditoria = auditoria ?? default,
        };

        var resultado = await transform.ExecuteAsync(ctx, destinoID);
        Assert.True(resultado.Exitoso, resultado.DetalleError);

        using var conn = new SqliteConnection(_cs);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT PayloadJSON FROM Outbound_PayloadQueue ORDER BY OutboundID";
        var payloads = new List<string>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) payloads.Add(reader.GetString(0));
        return payloads;
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("true", false)]
    [InlineData("true", true)]
    public async Task Obligatorio_ExcluyeInvalidoDelPayload_SoloEnSuDestino(string? modo, bool simulacion)
    {
        var destino = CrearDestino(modo);
        using var conn = new SqliteConnection(_cs);
        conn.Open();
        TestDb.Exec(conn, "UPDATE Staging_GenericData SET Value002=NULL WHERE Value001='B'");
        TestDb.Exec(conn, "UPDATE Config_TransformMappings SET EndpointID_Destino=60, EsObligatorio=1 WHERE CampoDestino='dept'");
        var transform = new StagingToJsonTransform(_repo, NullLogger<StagingToJsonTransform>.Instance);
        var ctx = new IntegrationContext {
            LoteID=101, InterfaceID=1,
            Parametros=new Dictionary<string,string> { ["dryRun"]=simulacion ? "true" : "false" }
        };
        var resultado = await transform.ExecuteAsync(ctx, destino);
        Assert.True(ctx.HuboErroresValidacion);
        Assert.Equal(1, resultado.BloqueosValidacion);
        Assert.Equal(1, resultado.RegistrosSalida);
        var payload = Assert.Single(await _repo.GetLotePayloadsAsync(101));
        Assert.Contains("\"A\"", payload.PayloadJSON);
        Assert.DoesNotContain("\"B\"", payload.PayloadJSON);

        TestDb.Exec(conn, "INSERT INTO Config_Endpoints (EndpointID,SistemaOrigen,NombreEndpoint,URL_Base,RutaEndpoint) VALUES (61,'SALIDA','Otro','https://example.invalid','/otro')");
        var otroContexto = new IntegrationContext { LoteID=101, InterfaceID=1 };
        var otro = await transform.ExecuteAsync(otroContexto, 61);
        Assert.False(otroContexto.HuboErroresValidacion);
        Assert.Equal(0, otro.BloqueosValidacion);
        Assert.Equal(2, otro.RegistrosSalida);
    }

    [Fact]
    public async Task SinParamento_UnPayloadPorEntidad_ComportamientoHistorico()
    {
        var payloads = await EjecutarYLeerPayloads(CrearDestino(modoPayloadLote: null));

        Assert.Equal(2, payloads.Count);
        Assert.All(payloads, p => Assert.Equal(JsonValueKind.Object, JsonDocument.Parse(p).RootElement.ValueKind));
        Assert.Contains(payloads, p => p.Contains("\"employeeId\":\"A\""));
        Assert.Contains(payloads, p => p.Contains("\"employeeId\":\"B\""));
    }

    [Theory]
    [InlineData("true")]
    [InlineData("1")]
    [InlineData("SI")]
    public async Task PayloadPorLote_UnSoloPayloadConArrayDeEntidades(string valor)
    {
        var payloads = await EjecutarYLeerPayloads(CrearDestino(valor));

        Assert.Single(payloads);
        var raiz = JsonDocument.Parse(payloads[0]).RootElement;
        Assert.Equal(JsonValueKind.Array, raiz.ValueKind);
        Assert.Equal(2, raiz.GetArrayLength());
        Assert.Contains("employeeId", payloads[0]);
        Assert.Contains("\"A\"", payloads[0]);
        Assert.Contains("\"B\"", payloads[0]);
    }

    [Fact]
    public async Task Filtro_DescartaEntidadesQueNoCumplen_ModoLote()
    {
        var payloads = await EjecutarYLeerPayloads(CrearDestino("true"), filtro: "dept ~= Oficina");

        Assert.Single(payloads);
        var raiz = JsonDocument.Parse(payloads[0]).RootElement;
        Assert.Equal(1, raiz.GetArrayLength());                    // solo la entidad A
        Assert.Contains("\"A\"", payloads[0]);
        Assert.DoesNotContain("\"B\"", payloads[0]);
    }

    [Fact]
    public async Task Filtro_TambienAplicaEnModoEntidad()
    {
        var payloads = await EjecutarYLeerPayloads(CrearDestino(modoPayloadLote: null), filtro: "dept = Chofer");

        Assert.Single(payloads);
        Assert.Contains("\"employeeId\":\"B\"", payloads[0]);
    }

    [Fact]
    public async Task Filtro_TodasDescartadas_NoEncolaNada()
    {
        var payloads = await EjecutarYLeerPayloads(CrearDestino("true"), filtro: "dept = Inexistente");
        Assert.Empty(payloads);   // lote con 0 entidades → sin payload (no genera archivo vacío)
    }

    [Fact]
    public async Task Paso_ReportaEmbudo_EntradaSalidaDescartados()
    {
        var transform = new StagingToJsonTransform(_repo, NullLogger<StagingToJsonTransform>.Instance);
        var ctx = new IntegrationContext { LoteID = 101, InterfaceID = 1, FiltroPaso = "dept ~= Chofer" };

        var r = await transform.ExecuteAsync(ctx, CrearDestino("true"));

        Assert.True(r.Exitoso, r.DetalleError);
        Assert.Equal(2, r.RegistrosEntrada);       // A y B consolidadas
        Assert.Equal(1, r.RegistrosSalida);        // solo B pasa el filtro
        Assert.Equal(1, r.RegistrosDescartados);   // A descartada
        Assert.Equal(1, r.RegistrosAfectados);     // 1 payload (modo lote)
    }

    [Fact]
    public async Task Filtro_Invalido_FallaConMensajeClaro()
    {
        var transform = new StagingToJsonTransform(_repo, NullLogger<StagingToJsonTransform>.Instance);
        var ctx = new IntegrationContext { LoteID = 101, InterfaceID = 1, FiltroPaso = "mal formado" };

        var resultado = await transform.ExecuteAsync(ctx, CrearDestino("true"));

        Assert.False(resultado.Exitoso);
        Assert.Contains("Filtro inválido", resultado.DetalleError);
    }

    // ── EnvelopeInformativo (cabecera meta en modo lote) ──────────────────────

    [Fact]
    public async Task Envelope_AgregaMeta_conContadoresYRegistros()
    {
        var payloads = await EjecutarYLeerPayloads(
            CrearDestino("true", envelope: "1"),
            filtro: "dept ~= Chofer",
            auditoria: new StagingResult(Recibidos: 5, Nuevos: 3, Modificados: 1, SinCambios: 1, Insertados: 0));

        Assert.Single(payloads);
        using var doc = JsonDocument.Parse(payloads[0]);
        var meta = doc.RootElement.GetProperty("meta");
        Assert.Equal(101, meta.GetProperty("loteID").GetInt32());
        Assert.Equal("Geo", meta.GetProperty("interfaz").GetString());
        Assert.Equal(5, meta.GetProperty("recibidos").GetInt32());
        Assert.Equal(3, meta.GetProperty("nuevos").GetInt32());
        Assert.Equal(1, meta.GetProperty("modificados").GetInt32());
        Assert.Equal(1, meta.GetProperty("sinCambios").GetInt32());
        Assert.Equal(1, meta.GetProperty("entidadesEntregadas").GetInt32());
        Assert.Equal(1, meta.GetProperty("descartadasPorFiltro").GetInt32());
        Assert.False(string.IsNullOrEmpty(meta.GetProperty("generadoEn").GetString()));

        var registros = doc.RootElement.GetProperty("registros");
        Assert.Equal(1, registros.GetArrayLength());
        Assert.Equal("B", registros[0].GetProperty("employeeId").GetString());
    }

    [Fact]
    public async Task SinEnvelope_ElPayloadSigueSiendoArrayCrudo()
    {
        var payloads = await EjecutarYLeerPayloads(CrearDestino("true"));

        Assert.Single(payloads);
        Assert.Equal(JsonValueKind.Array, JsonDocument.Parse(payloads[0]).RootElement.ValueKind);
    }

    [Fact]
    public async Task Envelope_SeIgnoraEnModoEntidad()
    {
        var payloads = await EjecutarYLeerPayloads(CrearDestino(modoPayloadLote: null, envelope: "1"));

        Assert.Equal(2, payloads.Count);
        Assert.All(payloads, p =>
        {
            var raiz = JsonDocument.Parse(p).RootElement;
            Assert.Equal(JsonValueKind.Object, raiz.ValueKind);
            Assert.False(raiz.TryGetProperty("meta", out _));
        });
    }
}
