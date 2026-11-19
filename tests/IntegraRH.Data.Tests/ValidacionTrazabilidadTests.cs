using System.Text.Json.Nodes;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using IntegraRH.Engine.Auth;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;
using IntegraRH.Data.Repositories;
using IntegraRH.Engine.Orchestration;
using Xunit;

namespace IntegraRH.Data.Tests;

public sealed class ValidacionDatosTests
{
    [Theory]
    [InlineData("{}", false)]
    [InlineData("{\"campo\":null}", false)]
    [InlineData("{\"campo\":\"\"}", false)]
    [InlineData("{\"campo\":\"  \"}", false)]
    [InlineData("{\"campo\":\"{{idPerson}}\"}", false)]
    [InlineData("{\"campo\":false}", true)]
    [InlineData("{\"campo\":0}", true)]
    [InlineData("{\"campo\":[]}", false)]
    [InlineData("{\"campo\":[1]}", true)]
    public void Presencia_RespetaTipos(string json, bool valido)
    {
        var mapping = new TransformMapping { CampoDestino="campo", EsObligatorio=true };
        Assert.Equal(valido, EntidadJsonBuilder.ValidarObligatorios(JsonNode.Parse(json), new[] { mapping }).Count == 0);
    }

    [Theory]
    [InlineData("{}", false)]
    [InlineData("{\"person\":{\"documents\":[]}}", false)]
    [InlineData("{\"person\":{\"documents\":[{\"number\":\"12\"},{}]}}", false)]
    [InlineData("{\"person\":{\"documents\":[{\"number\":\"12\"},{\"number\":\"34\"}]}}", true)]
    public void ArregloObligatorio_ExigeTodosLosElementos(string json, bool valido)
    {
        var mapping = new TransformMapping { CampoDestino="number", RutaDestino="person.documents[]", EsObligatorio=true };
        Assert.Equal(valido, EntidadJsonBuilder.ValidarObligatorios(JsonNode.Parse(json), new[] { mapping }).Count == 0);
    }

    [Theory]
    [InlineData("digits", "--- .", false)]
    [InlineData("digits", "00.123-4", true)]
    [InlineData("sfdate_mdyyyy_iso", "no es fecha", false)]
    [InlineData("bool", "false", true)]
    public void Presencia_SeEvaluaDespuesDeTransformar(string token, string valor, bool valido)
    {
        var mapping = new TransformMapping { CampoDestino="dato", Transformacion=token, ValorConstante=valor, EsObligatorio=true };
        var json = EntidadJsonBuilder.ConstruirEntidad(new[] { mapping }, new List<StagingRow>());
        Assert.Equal(valido, EntidadJsonBuilder.ValidarObligatorios(json, new[] { mapping }).Count == 0);
    }

    [Theory]
    [InlineData("00.123-4", "001234", "digits", true)]
    [InlineData("00 1234", "00-12.34", "digits", true)]
    [InlineData("001234", "001235", "digits", false)]
    [InlineData("001234", "1234", "digits", false)]
    [InlineData("12.34", "1234", null, false)]
    [InlineData(" abc ", "abc", null, true)]
    [InlineData("abc", "ABC", "upper", true)]
    public void Normalizacion_Simetrica(string a, string b, string? token, bool iguales) =>
        Assert.Equal(iguales, Normalizacion.NormalizarComparacion(a, token) == Normalizacion.NormalizarComparacion(b, token));

    [Fact]
    public void Normalizacion_Desconocida_NoSeIgnora() =>
        Assert.Throws<FormatException>(() => Normalizacion.NormalizarComparacion("123", "inexistente"));

    [Fact]
    public void Dependencias_ContextoNoReutilizaOtroLote()
    {
        var actual = new IntegrationContext();
        Assert.NotNull(actual.MotivoDependencia(3));
        Assert.Null(actual.MotivoDependencia(null));
        actual.ResultadosReconciliacion[3] = "Documento ausente";
        Assert.Contains("Documento", actual.MotivoDependencia(3));
        actual.ResultadosReconciliacion[3] = null;
        actual.HuboErroresOutbound = true;
        Assert.Null(actual.MotivoDependencia(3));
        Assert.NotNull(new IntegrationContext().MotivoDependencia(3));
    }
}

public sealed class ConfiguracionValidacionTests : IDisposable
{
    readonly string _path = TestDb.NewTempDbPath();
    readonly string _cs;
    readonly SqliteRepository _repo;

    public ConfiguracionValidacionTests()
    {
        IntegraRH.Data.Security.SqlCipherProvider.Init();
        _cs = new SqliteConnectionStringBuilder { DataSource=_path, Pooling=false }.ToString();
        _repo = new SqliteRepository(_cs);
        using var conn = Open();
        conn.Execute(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "schema_sqlite.sql")));
        conn.Execute("""
            INSERT INTO Config_Interfaces (InterfaceID,NombreInterface) VALUES (1,'Prueba');
            INSERT INTO Config_Interfaces (InterfaceID,NombreInterface,EsActivo) VALUES (2,'Copia',0);
            INSERT INTO Config_Endpoints (EndpointID,SistemaOrigen,NombreEndpoint,URL_Base,RutaEndpoint,JSONPath_NodosDatos)
            VALUES (1,'TEST','Origen','https://example.invalid','/origen','$.data'),
                   (2,'TEST','Derecha','https://example.invalid','/derecha','$.data'),
                   (3,'TEST','Alta','https://example.invalid','/alta','$.data'),
                   (4,'TEST','Independiente','https://example.invalid','/independiente','$.data'),
                   (5,'TEST','Dependiente','https://example.invalid','/dependiente','$.data');
            UPDATE Config_Endpoints SET MetodoHTTP='POST' WHERE EndpointID IN (3,4);
            UPDATE Config_Endpoints SET CheckpointHabilitado=1,CheckpointCampo='id',CheckpointTipo='INT' WHERE EndpointID=1;
            INSERT INTO Config_FieldMappings (EndpointID,JSON_Path,ColumnaStaging,NombreCampoDestino)
            VALUES (1,'$.id','Value001','id'),(1,'$.doc','Value002','doc'),(2,'$.id','Value001','id');
            INSERT INTO Config_Reconciliaciones (ReconciliacionID,InterfaceID,Nombre,EndpointID_Derecha,EndpointsIzquierda,CampoClave_Izquierda,CampoClave_Derecha)
            VALUES (3,1,'Empleado',2,'1','id','id');
            INSERT INTO Config_ReconciliacionCampos (ReconciliacionID,CampoIzquierda,CampoDerecha,Normalizacion)
            VALUES (3,'doc','document','digits');
            INSERT INTO Config_ReconciliacionAcciones (ReconciliacionID,Codigo,Accion,EndpointID_Destino)
            VALUES (3,'C1','ENQUEUE',3),(3,'C6','ENQUEUE',3);
            INSERT INTO Config_TransformMappings (InterfaceID,CampoDestino,EndpointIDOrigen,NombreCampoOrigen,EsClaveConsolidacion,ReconciliacionID,EndpointID_Destino,EsObligatorio,Transformacion)
            VALUES (1,'fileNumber',1,'id',1,3,3,1,NULL),(1,'number',1,'doc',0,3,3,1,'digits');
            UPDATE Config_TransformMappings SET RutaDestino='documents[]' WHERE CampoDestino='number';
            """);
    }

    SqliteConnection Open() { var c = new SqliteConnection(_cs); c.Open(); return c; }
    public void Dispose() => TestDb.CleanupDb(_path);

    static List<ConfigInterfaceStep> Pasos(bool padreActivo=true) => new() {
        new() { OrdenPaso=1, TipoPasoRaw="INBOUND_API", EndpointID_Inbound=1 },
        new() { OrdenPaso=2, TipoPasoRaw="INBOUND_API", EndpointID_Inbound=2 },
        new() { OrdenPaso=3, TipoPasoRaw="CONSOLIDATE_TRANSFORM", TransformHandler="Reconcile", ReconciliacionID=3, EsActivo=padreActivo },
        new() { OrdenPaso=4, TipoPasoRaw="OUTBOUND_API", EndpointID_Outbound=3 },
        new() { OrdenPaso=5, TipoPasoRaw="OUTBOUND_API", EndpointID_Outbound=4 },
        new() { OrdenPaso=6, TipoPasoRaw="INBOUND_API", EndpointID_Inbound=5, RequiereReconciliacionID=3 }
    };

    [Theory]
    [InlineData(false, "invalido")]
    [InlineData(true, "invalido")]
    [InlineData(false, "sin candidato")]
    [InlineData(false, "inactivo")]
    public async Task Orquestador_OmiteDependientes_ConservaIndependientes_YNoAvanzaCheckpoint(bool simulacion, string caso)
    {
        var pasos = Pasos(caso != "inactivo");
        pasos.Last().BodyTemplate = "{{collect:configuracion-invalida-que-no-debe-evaluarse}}";
        await _repo.SaveInterfaceStepsAsync(1, pasos);
        using var conn = Open();
        await conn.ExecuteAsync("UPDATE Config_Interfaces SET ParametrosEjecucion=@p WHERE InterfaceID=1",
            new { p=simulacion ? "{\"dryRun\":\"true\"}" : null });
        var anterior = TestDb.InsertBatch(conn, "2000-01-01");
        await _repo.EnqueueOutboundAsync(anterior,1,4,"{\"valido\":true}");
        await conn.ExecuteAsync("""
            INSERT INTO Outbound_PayloadQueue (OutboundID,LoteID,InterfaceID,EndpointID_Destino,PayloadJSON,Estado,Intentos,HTTP_StatusCode,MotivoBloqueo)
            VALUES (1152,@anterior,1,3,'{"fileNumber":"103298","documents":[{"number":""}]}','BLOQUEADO',2,400,'Documento ausente');
            """, new { anterior });
        var http = new HttpSimulado { SinCandidato=caso == "sin candidato" };
        Assert.True(await CrearOrquestador(http).ExecuteAsync(1));
        var loteID = await conn.ExecuteScalarAsync<long>("SELECT MAX(LoteID) FROM Log_ExecutionBatches");
        var lote = (await _repo.GetBatchAsync(loteID))!;
        Assert.Equal("CON_ERRORES", lote.Estado);
        Assert.Equal(1, lote.Resultado.DependenciasOmitidas);
        Assert.Null(await _repo.GetCheckpointAsync(1,1));
        var omitido = Assert.Single(await _repo.GetBatchStepsAsync(loteID), s => s.NombrePaso == "DEPENDENCIA_OMITIDA");
        Assert.Equal("OMITIDO", omitido.EstadoPaso);
        Assert.False(string.IsNullOrWhiteSpace(omitido.DetalleError));
        Assert.DoesNotContain(http.Urls, u => u.Contains("/dependiente") || u.Contains("/alta"));
        if (simulacion)
        {
            Assert.Empty(await _repo.GetDespachosLoteAsync(loteID));
            var pendiente = Assert.Single(await _repo.GetPendingOutboundAsync(4));
            Assert.Equal(anterior, pendiente.LoteID);
            Assert.Equal("PENDIENTE", pendiente.Estado);
            Assert.Equal(0, pendiente.Intentos);
            Assert.DoesNotContain(http.Urls, u => u.Contains("/independiente"));
        }
        else
        {
            var independiente = Assert.Single(await _repo.GetDespachosLoteAsync(loteID));
            Assert.Equal(4, independiente.EndpointID_Destino);
            Assert.Equal("ENVIADO", independiente.Resultado);
            Assert.Empty(await _repo.GetPendingOutboundAsync(4));
            Assert.Contains(http.Urls, u => u.Contains("/independiente"));
        }
        Assert.Equal(2, await conn.ExecuteScalarAsync<int>("SELECT Intentos FROM Outbound_PayloadQueue WHERE OutboundID=1152"));
        Assert.Empty(await _repo.GetLotePayloadsAsync(loteID));
        if (caso == "invalido") Assert.Equal(1, lote.Resultado.BloqueosValidacion);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Orquestador_FlagsLecturaOCatalogo_OmitenOutbound(bool soloLectura, bool catalogo)
    {
        using var conn = Open();
        await conn.ExecuteAsync("""
            INSERT INTO Config_InterfaceTipos (TipoInterfaceID,Codigo,Nombre,SoloLectura,ModoCatalogo)
            VALUES (90,'PERSONALIZADO','Tipo sin convención',@soloLectura,@catalogo);
            UPDATE Config_Interfaces SET TipoInterfaceID=90,ParametrosEjecucion=@parametros WHERE InterfaceID=1;
            """, new { soloLectura, catalogo, parametros = "{\"dryRun\":\"true\"}" });
        await _repo.SaveInterfaceStepsAsync(1, new List<ConfigInterfaceStep> {
            new() { OrdenPaso=1, TipoPasoRaw="OUTBOUND_API", EndpointID_Outbound=4 }
        });
        var http = new HttpSimulado();
        Assert.True(await CrearOrquestador(http).ExecuteAsync(1));
        var lote = await conn.ExecuteScalarAsync<long>("SELECT MAX(LoteID) FROM Log_ExecutionBatches");
        var paso = Assert.Single(await _repo.GetBatchStepsAsync(lote));
        Assert.Equal("OUTBOUND_OMITIDO", paso.NombrePaso);
        Assert.Equal("OMITIDO", paso.EstadoPaso);
        Assert.Empty(await _repo.GetDespachosLoteAsync(lote));
        Assert.Empty(http.Urls);
    }

    [Fact]
    public async Task Orquestador_ErrorHeredado_NoBloqueaPadreValido()
    {
        await _repo.SaveInterfaceStepsAsync(1, Pasos());
        using var conn = Open();
        var anterior = TestDb.InsertBatch(conn, "2000-01-01");
        await _repo.EnqueueOutboundAsync(anterior,1,4,"{\"heredado\":true}");
        var http = new HttpSimulado { Documento="00.123-4" };
        Assert.True(await CrearOrquestador(http).ExecuteAsync(1));
        var id = await conn.ExecuteScalarAsync<long>("SELECT MAX(LoteID) FROM Log_ExecutionBatches");
        var lote = (await _repo.GetBatchAsync(id))!;
        Assert.Equal("CON_ERRORES", lote.Estado);
        Assert.Equal(1, lote.Resultado.Enviados);
        Assert.Equal(1, lote.Resultado.ErroresHeredados);
        Assert.Equal(0, lote.Resultado.DependenciasOmitidas);
        Assert.Contains(http.Urls, u => u.Contains("/dependiente"));
        Assert.Null(await _repo.GetCheckpointAsync(1,1));
    }

    [Fact]
    public async Task Configuracion_RoundTripToggleYCopia_ConservanNuevasPropiedades()
    {
        await _repo.SaveInterfaceStepsAsync(1, Pasos());
        var original = (await _repo.GetInterfaceAsync(1))!;
        Assert.Equal(3, original.Steps.Last().RequiereReconciliacionID);
        original.Steps.Last().EsActivo=false;
        await _repo.SaveInterfaceStepsAsync(1, original.Steps);
        var desactivado = (await _repo.GetInterfaceAsync(1))!;
        Assert.False(desactivado.Steps.Last().EsActivo);
        Assert.Equal(3, desactivado.Steps.Last().RequiereReconciliacionID);
        var mappings = await _repo.GetTransformMappingsAsync(1);
        await _repo.SaveTransformMappingsAsync(1, mappings);
        Assert.All(await _repo.GetTransformMappingsAsync(1), m => Assert.True(m.EsObligatorio));
        var ids = await _repo.CopiarReconciliacionesAsync(1,2);
        var nueva = ids[3];
        Assert.NotEqual(3,nueva);
        Assert.Equal("digits", Assert.Single(await _repo.GetReconciliacionCamposAsync(nueva)).Normalizacion);
        foreach (var paso in original.Steps) {
            if (paso.ReconciliacionID is int r) paso.ReconciliacionID=ids[r];
            if (paso.RequiereReconciliacionID is int d) paso.RequiereReconciliacionID=ids[d];
        }
        foreach (var m in mappings) m.ReconciliacionID=nueva;
        await _repo.SaveInterfaceStepsAsync(2, original.Steps);
        await _repo.SaveTransformMappingsAsync(2,mappings);
        Assert.All(await _repo.GetTransformMappingsAsync(2), m => {
            Assert.True(m.EsObligatorio); Assert.Equal(nueva,m.ReconciliacionID);
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => _repo.CopiarReconciliacionesAsync(1,2));
    }

    [Fact]
    public async Task Dependencias_RechazaPadrePosteriorYDeOtraInterfaz_SinPerderPasos()
    {
        await _repo.SaveInterfaceStepsAsync(1, Pasos());
        var posteriores = Pasos();
        posteriores.Last().OrdenPaso=0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => _repo.SaveInterfaceStepsAsync(1,posteriores));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _repo.SaveInterfaceStepsAsync(2,Pasos()));
        Assert.Equal(6,(await _repo.GetInterfaceAsync(1))!.Steps.Count);
    }

    [Fact]
    public async Task Migracion_AgregaColumnasHistoricas_IdempotenteYPreservaDatos()
    {
        using var conn = Open();
        await conn.ExecuteAsync("""
            ALTER TABLE Config_TransformMappings DROP COLUMN EsObligatorio;
            ALTER TABLE Config_InterfaceSteps DROP COLUMN RequiereReconciliacionID;
            ALTER TABLE Config_ReconciliacionCampos DROP COLUMN Normalizacion;
            ALTER TABLE Outbound_PayloadQueue DROP COLUMN MotivoBloqueo;
            ALTER TABLE Outbound_PayloadQueue DROP COLUMN FechaBloqueo;
            ALTER TABLE Log_ExecutionSteps DROP COLUMN BloqueosValidacion;
            DROP TABLE Log_OutboundDespachos;
            """);
        await _repo.EnsureSchemaAsync();
        await _repo.EnsureSchemaAsync();
        Assert.All(await _repo.GetTransformMappingsAsync(1), m => Assert.False(m.EsObligatorio));
        Assert.Null(Assert.Single(await _repo.GetReconciliacionCamposAsync(3)).Normalizacion);
        await _repo.SaveInterfaceStepsAsync(1,Pasos());
        Assert.Empty(await _repo.GetDespachosLoteAsync(1));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Estado='ENVIADO'")]
    [InlineData("LoteID=753")]
    [InlineData("EndpointID_Destino=39")]
    [InlineData("PayloadJSON='{\"fileNumber\":\"otro\",\"documents\":[{\"number\":\"\"}]}'")]
    [InlineData("PayloadJSON='{\"fileNumber\":\"103298\",\"documents\":[{\"number\":\"123\"}]}'")]
    public async Task IF16_AplicacionIncremental_Idempotente_OReviertePorIdentidad(string? cambio)
    {
        var script = await File.ReadAllTextAsync(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..","..","..","..","..","database","migrate_if16_validacion.sql")));
        using var conn = Open();
        await conn.ExecuteAsync("PRAGMA foreign_keys=OFF;");
        // Materializar el catálogo esperado como fixture; nunca se consulta la base instalada.
        foreach (var tabla in new[] { "IF16_PasosEsperados", "IF16_Obligatorios" }) {
            var inicio = script.IndexOf("CREATE TEMP TABLE " + tabla, StringComparison.Ordinal);
            var fin = script.IndexOf("INSERT OR ROLLBACK", inicio, StringComparison.Ordinal);
            await conn.ExecuteAsync(script[inicio..fin]);
        }
        await conn.ExecuteAsync("""
            INSERT INTO Config_Interfaces (InterfaceID,NombreInterface,ProximaEjecucion,IntervaloTiempo)
            VALUES (16,'IF_LEGAJO','2099-01-01',1440);
            UPDATE Config_Reconciliaciones SET InterfaceID=16,CampoClave_Izquierda='personIdExternal',CampoClave_Derecha='fileNumber' WHERE ReconciliacionID=3;
            INSERT INTO Config_Reconciliaciones (ReconciliacionID,InterfaceID,Nombre,EndpointID_Derecha,CampoClave_Izquierda,CampoClave_Derecha)
            VALUES (4,16,'Familia',36,'firstName','name'),(5,16,'Domicilio',40,'addressType','idAddressType'),(6,16,'Documento',43,'nationalId','documentIdentifier');
            UPDATE Config_ReconciliacionCampos SET CampoIzquierda='nationalId',CampoDerecha='document',Normalizacion=NULL WHERE ReconciliacionID=3;
            INSERT INTO Config_ReconciliacionCampos (ReconciliacionID,CampoIzquierda,CampoDerecha) VALUES (6,'nationalId','documentIdentifier');
            INSERT INTO Config_InterfaceSteps (InterfaceID,OrdenPaso,TipoPaso,EndpointID_Inbound,EndpointID_Outbound,ReconciliacionID,TransformHandler,Filtro)
            SELECT 16,OrdenPaso,TipoPaso,Entrada,Salida,Reconciliacion,CASE WHEN Reconciliacion IS NOT NULL THEN 'Reconcile' END,'filtro preservado' FROM IF16_PasosEsperados;
            INSERT INTO Config_TransformMappings (InterfaceID,ReconciliacionID,CampoDestino,RutaDestino,EndpointIDOrigen,NombreCampoOrigen,Transformacion,ValorConstante,EndpointID_Destino)
            SELECT 16,3,Campo,Ruta,Origen,NombreOrigen,Transformacion,Constante,CASE WHEN Campo='fileNumber' THEN NULL ELSE 21 END FROM IF16_Obligatorios;
            INSERT INTO Config_TransformMappings (InterfaceID,ReconciliacionID,CampoDestino,EndpointIDOrigen,NombreCampoOrigen,EndpointID_Destino)
            VALUES (16,3,'fileNumber',46,'personIdExternal',39),(16,6,'documentIdentifier',48,'nationalId',NULL),
                   (16,4,'number',34,'document',37);
            INSERT INTO Outbound_PayloadQueue (OutboundID,LoteID,InterfaceID,EndpointID_Destino,PayloadJSON,Intentos,Estado,HTTP_StatusCode,RespuestaDestino,DetalleError)
            VALUES (1152,752,16,21,'{"fileNumber":"103298","documents":[{"number":""}]}',2,'REINTENTO',400,'respuesta anterior','error anterior');
            DROP TABLE IF16_PasosEsperados;
            DROP TABLE IF16_Obligatorios;
            """);
        if (cambio is not null) await conn.ExecuteAsync("UPDATE Outbound_PayloadQueue SET " + cambio + " WHERE OutboundID=1152");
        var sentencias = "BEGIN IMMEDIATE;\n" + script + "\nCOMMIT;";
        if (cambio is not null) {
            await Assert.ThrowsAsync<SqliteException>(() => conn.ExecuteAsync(sentencias));
            Assert.Equal(0, await conn.ExecuteScalarAsync<int>("SELECT SUM(EsObligatorio) FROM Config_TransformMappings WHERE InterfaceID=16"));
            Assert.Equal(0, await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Config_InterfaceSteps WHERE InterfaceID=16 AND RequiereReconciliacionID IS NOT NULL"));
            return;
        }
        await conn.ExecuteAsync(sentencias);
        var fecha = await conn.ExecuteScalarAsync<string>("SELECT FechaBloqueo FROM Outbound_PayloadQueue WHERE OutboundID=1152");
        await conn.ExecuteAsync(sentencias);
        Assert.Equal(fecha,await conn.ExecuteScalarAsync<string>("SELECT FechaBloqueo FROM Outbound_PayloadQueue WHERE OutboundID=1152"));
        Assert.Equal("BLOQUEADO",await conn.ExecuteScalarAsync<string>("SELECT Estado FROM Outbound_PayloadQueue WHERE OutboundID=1152"));
        Assert.Equal("respuesta anterior",await conn.ExecuteScalarAsync<string>("SELECT RespuestaDestino FROM Outbound_PayloadQueue WHERE OutboundID=1152"));
        Assert.Equal(16,await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Config_TransformMappings WHERE InterfaceID=16 AND EsObligatorio=1"));
        Assert.Equal(0,await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Config_TransformMappings WHERE InterfaceID=16 AND EndpointID_Destino<>21 AND EsObligatorio=1"));
        Assert.Equal(15,await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Config_InterfaceSteps WHERE InterfaceID=16 AND RequiereReconciliacionID=3"));
        Assert.Equal(23,await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Config_InterfaceSteps WHERE InterfaceID=16 AND Filtro='filtro preservado'"));
        Assert.Equal("2099-01-01",await conn.ExecuteScalarAsync<string>("SELECT ProximaEjecucion FROM Config_Interfaces WHERE InterfaceID=16"));
        Assert.Equal(0,await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Config_InterfaceSteps WHERE InterfaceID=16 AND OrdenPaso IN (7,8) AND RequiereReconciliacionID IS NOT NULL"));
    }

    Orchestrator CrearOrquestador(HttpSimulado http)
    {
        var logger = new ExecutionLogger(_repo);
        var auth = new AuthProviderFactory(new SinRed(),logger,_repo,new AuthLocks());
        return new Orchestrator(_repo,logger,
            new PaginationEngine(_repo,logger,http,auth,NullLogger<PaginationEngine>.Instance),
            new OutboundDispatcher(_repo,http,auth,NullLogger<OutboundDispatcher>.Instance),
            new TenantSyncEngine(_repo,http,auth,NullLogger<TenantSyncEngine>.Instance),
            new TokenRefreshService(_repo,auth,NullLogger<TokenRefreshService>.Instance),
            new ITransformStep[] { new ReconcileTransform(_repo,NullLogger<ReconcileTransform>.Instance) },
            NullLogger<Orchestrator>.Instance);
    }

    sealed class SinRed : IHttpClientFactory {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException("No se permite red real en estas pruebas.");
    }
    sealed class HttpSimulado : IHttpEngine
    {
        public List<string> Urls { get; } = new();
        public string Documento { get; init; } = "---";
        public bool SinCandidato { get; init; }
        public Task<HttpResponse> SendAsync(string url,string method,Dictionary<string,string> headers,string? body=null,CancellationToken cancellationToken=default)
        {
            Urls.Add(url);
            var json = url.Contains("/origen") && !SinCandidato
                ? System.Text.Json.JsonSerializer.Serialize(new { data=new[] { new { id="100",doc=Documento } } })
                : url.Contains("/derecha") ? "{\"data\":[{\"id\":\"999\"}]}" : "{\"data\":[]}";
            return Task.FromResult(new HttpResponse { StatusCode=body == "{\"heredado\":true}" ? 400 : 200, Body=json });
        }
    }
}

public sealed class TrazabilidadDespachosTests : IDisposable
{
    readonly string _path = TestDb.NewTempDbPath();
    readonly string _cs;
    readonly SqliteRepository _repo;

    public TrazabilidadDespachosTests()
    {
        TestDb.CreatePlain(_path, interfaces: 1, endpoints: 1);
        _cs = new SqliteConnectionStringBuilder { DataSource=_path, Pooling=false }.ToString();
        _repo = new SqliteRepository(_cs);
    }

    SqliteConnection Open() { var c = new SqliteConnection(_cs); c.Open(); return c; }
    public void Dispose() => TestDb.CleanupDb(_path);
    async Task<long> EncolarAsync(long lote, int interfaz, int endpoint, string json)
    {
        await _repo.EnqueueOutboundAsync(lote, interfaz, endpoint, json);
        using var conn = Open();
        return await conn.ExecuteScalarAsync<long>("SELECT MAX(OutboundID) FROM Outbound_PayloadQueue");
    }

    [Fact]
    public async Task Caso752_753_EntregaPropiaYFalloHeredado_PermanecenSeparados()
    {
        using var conn = Open();
        var origen = TestDb.InsertBatch(conn, "2026-01-01");
        var ejecucion = TestDb.InsertBatch(conn, "2026-01-02");
        var payload = await EncolarAsync(origen, 1, 1, "{\"fileNumber\":\"103298\"}");
        var traza = await _repo.IniciarDespachoAsync(new() { LoteID_Ejecucion=ejecucion, OutboundID=payload });
        await _repo.FinalizarDespachoAsync(traza, "FALLO", "REINTENTO", 400, "respuesta anterior", "Documento obligatorio");
        for (var i=0; i<4; i++)
        {
            var propio = await EncolarAsync(ejecucion, 1, 1, "{}");
            var envio = await _repo.IniciarDespachoAsync(new() { LoteID_Ejecucion=ejecucion, OutboundID=propio });
            await _repo.FinalizarDespachoAsync(envio, "ENVIADO", "ENVIADO", 200);
        }
        Assert.True(await _repo.BloquearOutboundAsync(payload, "Documentación ausente"));
        Assert.False(await _repo.BloquearOutboundAsync(payload, "No reemplazar motivo"));
        var bloqueado = Assert.Single(await _repo.GetLotePayloadsAsync(origen));
        Assert.Equal("BLOQUEADO", bloqueado.Estado);
        Assert.Equal(1, bloqueado.Intentos);
        Assert.Equal(400, bloqueado.HTTP_StatusCode);
        Assert.Equal("respuesta anterior", bloqueado.RespuestaDestino);
        Assert.Equal("Documento obligatorio", bloqueado.DetalleError);
        Assert.Contains("103298", bloqueado.PayloadJSON);
        Assert.Empty(await _repo.GetPendingOutboundAsync(1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _repo.IniciarDespachoAsync(new() { LoteID_Ejecucion=ejecucion, OutboundID=payload }));
        var lote = await _repo.GetBatchAsync(ejecucion);
        Assert.Equal(4, lote!.Resultado.Enviados);
        Assert.Equal(4, lote.Resultado.TotalPayloads);
        Assert.Equal(1, lote.Resultado.ErroresHeredados);
        Assert.Equal(1, lote.Resultado.PayloadsHeredadosConError);
        Assert.Equal(0, lote.Resultado.ErroresPropiosDespacho);
        var fallo = Assert.Single(await _repo.GetDespachosLoteAsync(ejecucion), d => d.EsHeredado);
        Assert.Equal("FALLO", fallo.Resultado);
        Assert.Equal(400, fallo.HTTP_StatusCode);
        Assert.False(fallo.Reconstruido);
        var anterior = await _repo.GetBatchAsync(origen);
        Assert.Equal(1, anterior!.Resultado.Bloqueados);
        Assert.Equal(0, anterior.Resultado.Pendientes);
    }

    [Fact]
    public async Task ReintentoPosterior_NoReescribeElFalloNiDuplicaPayloads()
    {
        using var conn = Open();
        var origen = TestDb.InsertBatch(conn, "2026-01-01");
        var ejecucion = TestDb.InsertBatch(conn, "2026-01-02");
        var posterior = TestDb.InsertBatch(conn, "2026-01-03");
        var p = await EncolarAsync(origen, 1, 1, "{}");
        for (var i=0; i<2; i++)
        {
            var t = await _repo.IniciarDespachoAsync(new() { LoteID_Ejecucion=ejecucion, OutboundID=p });
            await _repo.FinalizarDespachoAsync(t, "FALLO", "REINTENTO", 400);
        }
        var final = await _repo.IniciarDespachoAsync(new() { LoteID_Ejecucion=posterior, OutboundID=p });
        await _repo.FinalizarDespachoAsync(final, "ENVIADO", "ENVIADO", 200);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _repo.FinalizarDespachoAsync(final, "ENVIADO", "ENVIADO", 200));
        var historico = (await _repo.GetBatchAsync(ejecucion))!.Resultado;
        Assert.Equal(2, historico.ErroresHeredados);
        Assert.Equal(1, historico.PayloadsHeredadosConError);
        Assert.All(await _repo.GetDespachosLoteAsync(ejecucion), d => Assert.Equal("FALLO", d.Resultado));
    }

    [Fact]
    public async Task AplazamientoYTrazaIncompleta_NoConsumenIntentosNiAcreditanEntrega()
    {
        using var conn = Open();
        var lote = TestDb.InsertBatch(conn, "2026-01-01");
        var p = await EncolarAsync(lote, 1, 1, "{}");
        var traza = await _repo.IniciarDespachoAsync(new() { LoteID_Ejecucion=lote, OutboundID=p });
        Assert.Equal("INICIADO", Assert.Single(await _repo.GetDespachosLoteAsync(lote)).Resultado);
        await _repo.FinalizarDespachoAsync(traza, "APLAZADO", detalle:"Circuito abierto");
        Assert.Equal(0, Assert.Single(await _repo.GetLotePayloadsAsync(lote)).Intentos);
        var otra = await _repo.IniciarDespachoAsync(new() { LoteID_Ejecucion=lote, OutboundID=p });
        await _repo.BloquearOutboundAsync(p, "Bloqueo concurrente");
        await Assert.ThrowsAsync<InvalidOperationException>(() => _repo.FinalizarDespachoAsync(otra, "ENVIADO", "ENVIADO", 200));
        Assert.Equal("INICIADO", (await _repo.GetDespachosLoteAsync(lote)).Last().Resultado);
        Assert.Equal("BLOQUEADO", Assert.Single(await _repo.GetLotePayloadsAsync(lote)).Estado);
    }

    [Fact]
    public async Task Historico_ReconstruyeSoloReferenciasVerificables_SinInferirHTTPoTiempos()
    {
        using var conn = Open();
        var origen = TestDb.InsertBatch(conn, "2026-01-01");
        var lote = TestDb.InsertBatch(conn, "2026-01-02");
        var p = await EncolarAsync(origen, 1, 1, "{}");
        await conn.ExecuteAsync("INSERT INTO Log_ExecutionSteps (LoteID,PasoNumero,NombrePaso,DetalleError) VALUES (@lote,70,'OUTBOUND_DISPATCH',@detalle)",
            new { lote, detalle=$"2 payload(s) no entregado(s): payload {p} → HTTP 400: rechazo | payload 999999 → sin evidencia" });
        await _repo.BloquearOutboundAsync(p, "Bloqueado después");
        var d = Assert.Single(await _repo.GetDespachosLoteAsync(lote));
        Assert.True(d.Reconstruido);
        Assert.True(d.EsHeredado);
        Assert.Equal("FALLO", d.Resultado);
        Assert.Null(d.FechaInicio);
        Assert.Null(d.FechaFin);
        Assert.Null(d.HTTP_StatusCode);
        Assert.Equal(1, (await _repo.GetBatchAsync(lote))!.Resultado.ErroresHeredados);
    }

    [Fact]
    public async Task Purga_PorEjecutor_ConservaReferenciaAlOrigenEliminado()
    {
        using var conn = Open();
        var origen = TestDb.InsertBatch(conn, "2000-01-01");
        var actual = TestDb.InsertBatch(conn, "2099-01-01");
        var p = await EncolarAsync(origen, 1, 1, "{}");
        var d = await _repo.IniciarDespachoAsync(new() { LoteID_Ejecucion=actual, OutboundID=p });
        await _repo.FinalizarDespachoAsync(d, "ENVIADO", "ENVIADO", 200);
        Assert.Equal(0, (await _repo.GetPurgaPreviewAsync(30)).LogOutboundDespachos);
        await _repo.PurgarHistoricoAsync(30, vacuum:false);
        Assert.Null(await _repo.GetBatchAsync(origen));
        Assert.Empty(await _repo.GetLotePayloadsAsync(origen));
        Assert.Equal(origen, Assert.Single(await _repo.GetDespachosLoteAsync(actual)).LoteID_Origen);
        await conn.ExecuteAsync("UPDATE Log_ExecutionBatches SET FechaInicio='2000-01-01' WHERE LoteID=@actual", new { actual });
        Assert.Equal(1, (await _repo.GetPurgaPreviewAsync(30)).LogOutboundDespachos);
        Assert.Equal(1, (await _repo.PurgarHistoricoAsync(30, vacuum:false)).LogOutboundDespachos);
    }
}
