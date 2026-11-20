using System.Text.Json.Nodes;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;
using IntegraRH.Data.Repositories;
using IntegraRH.Engine.Auth;
using IntegraRH.Engine.Http;
using IntegraRH.Engine.Orchestration;
using Xunit;

namespace IntegraRH.Data.Tests;

internal sealed class F3TestDb : IDisposable
{
    readonly string _path = TestDb.NewTempDbPath();
    readonly string _cs;
    public SqliteRepository Repo { get; }
    public F3TestDb()
    {
        IntegraRH.Data.Security.SqlCipherProvider.Init();
        _cs = new SqliteConnectionStringBuilder { DataSource = _path, Pooling = false }.ToString();
        Repo = new(_cs);
        using var c = Open();
        c.Execute(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "schema_sqlite.sql")));
        c.Execute("""
            INSERT INTO Config_Interfaces (InterfaceID,NombreInterface,EsActivo) VALUES (11,'F3',1),(12,'Clon',0);
            INSERT INTO Config_Endpoints (EndpointID,SistemaOrigen,NombreEndpoint,URL_Base,RutaEndpoint)
            VALUES (70,'TEST','Fuente','https://example.invalid','/fuente'),
                   (71,'TEST','Snapshot','https://example.invalid','/snapshot'),
                   (84,'TEST','Alta','https://example.invalid','/alta'),
                   (85,'TEST','Lectura','https://example.invalid','/lectura');
            UPDATE Config_Endpoints SET MetodoHTTP='POST' WHERE EndpointID=84;
            INSERT INTO Config_FieldMappings (EndpointID,JSON_Path,ColumnaStaging,NombreCampoDestino)
            VALUES (71,'$.fileNumber','Value001','fileNumber'),(71,'$.idPerson','Value002','idPerson'),
                   (71,'$.IdEmployee','Value003','IdEmployee'),(70,'$.id','Value001','id'),
                   (70,'$.nationality','Value002','nationality'),(70,'$.country','Value003','country'),
                   (85,'$.id','Value001','id');
            INSERT INTO Log_ExecutionBatches (LoteID,InterfaceID,SistemaOrigen,NombreInterface,Estado,ModoEjecucion)
            VALUES (100,11,'TEST','F3','COMPLETADO','SIMULACIÓN'),(101,11,'TEST','F3','EN_PROCESO','SIMULACIÓN'),
                   (102,12,'TEST','Clon','EN_PROCESO','SIMULACIÓN');
            """);
    }
    public SqliteConnection Open() { var c = new SqliteConnection(_cs); c.Open(); return c; }
    public void Dispose() => TestDb.CleanupDb(_path);
    public static IntegrationContext Contexto(bool simulacion = false) => new()
    {
        InterfaceID = 11,
        LoteID = 101,
        TenantPaso = "A",
        Parametros = new Dictionary<string, string> { ["empleado"] = "123", ["dryRun"] = simulacion ? "true" : "false" }
    };
    public static List<ConfigInterfaceVariable> Variables() => new()
    {
        new() { InterfaceID=11, Nombre="idPerson", EndpointIDOrigen=71, CampoOrigen="idPerson", CampoFiltro="fileNumber",
            ParametroCorrelacion="empleado", EndpointIDFallback=84, CampoCorrelacionFallback="fileNumber", RutaRespuestaFallback="$" },
        new() { InterfaceID=11, Nombre="idEmployee", EndpointIDOrigen=71, CampoOrigen="IdEmployee", CampoFiltro="fileNumber", ParametroCorrelacion="empleado" }
    };
    public void Fila(string? persona, string? empleado = "900", string? tenant = "A", long lote = 101, string clave = "123", int ep = 71)
    {
        using var c = Open();
        c.Execute("INSERT INTO Staging_GenericData (EndpointID,LoteID,TenantId,Value001,Value002,Value003) VALUES (@ep,@lote,@tenant,@clave,@persona,@empleado)",
            new { ep, lote, tenant, clave, persona, empleado });
    }
    public AuthProviderFactory Auth() => new(new SinRed(), new ExecutionLogger(Repo), Repo, new AuthLocks());
    public OutboundDispatcher Dispatcher(IHttpEngine http) => new(Repo, http, Auth(), NullLogger<OutboundDispatcher>.Instance);
    public PaginationEngine Ingest(IHttpEngine http) => new(Repo, new ExecutionLogger(Repo), http, Auth(), NullLogger<PaginationEngine>.Instance);
    sealed class SinRed : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException("Red real prohibida en F3 tests.");
    }
    public sealed class HttpPrueba : IHttpEngine
    {
        public int Status { get; set; } = 200;
        public string Respuesta { get; set; } = "701";
        public List<(string Url, string? Body)> Requests { get; } = new();
        public Task<HttpResponse> SendAsync(string url, string method, Dictionary<string, string> headers,
            string? body = null, CancellationToken cancellationToken = default)
        {
            Requests.Add((url, body));
            return Task.FromResult(new HttpResponse { StatusCode = Status, Body = Respuesta });
        }
    }
}

public sealed class InterfaceVariableTests : IDisposable
{
    readonly F3TestDb _db = new();
    public void Dispose() => _db.Dispose();
    InterfaceVariableResolver Resolver(IntegrationContext? ctx = null, string? tenant = "A") => new(_db.Repo, ctx ?? F3TestDb.Contexto(), tenant);
    Task Guardar() => _db.Repo.SaveInterfaceVariablesAsync(11, F3TestDb.Variables());

    [Fact]
    public async Task Configuracion_Roundtrip_ClonInactivo_BorradoFisicoYDuplicados()
    {
        await Guardar();
        var original = await _db.Repo.GetInterfaceVariablesAsync(11);
        await _db.Repo.SaveInterfaceVariablesAsync(12, original.Select(v => v.CopiarPara(12)).ToList());
        Assert.All(await _db.Repo.GetInterfaceVariablesAsync(12), v => { Assert.Equal(12, v.InterfaceID); Assert.Equal(71, v.EndpointIDOrigen); });
        using (var lectura = _db.Open())
            Assert.Equal(0, lectura.ExecuteScalar<int>("SELECT EsActivo FROM Config_Interfaces WHERE InterfaceID=12"));
        Assert.Equal(new[] { "empleado" }, await _db.Repo.GetParametrosInterfazAsync(11));
        original.Add(original[0].CopiarPara(11)); original[^1].Nombre = original[0].Nombre.ToUpperInvariant();
        await Assert.ThrowsAsync<InvalidOperationException>(() => _db.Repo.SaveInterfaceVariablesAsync(11, original));
        Assert.Equal(2, (await _db.Repo.GetInterfaceVariablesAsync(11)).Count);
        using var c = _db.Open();
        c.Execute("PRAGMA foreign_keys=ON; DELETE FROM Config_Interfaces WHERE InterfaceID=12;");
        Assert.Empty(await _db.Repo.GetInterfaceVariablesAsync(12));
    }

    [Theory]
    [InlineData("campo")]
    [InlineData("endpoint")]
    [InlineData("tipo")]
    [InlineData("fallback")]
    [InlineData("ruta")]
    [InlineData("nombre")]
    public async Task ConfiguracionInvalida_NoSustituyeDatos(string caso)
    {
        await Guardar(); var v = F3TestDb.Variables();
        switch (caso)
        {
            case "campo": v[0].CampoOrigen = "noExiste"; break;
            case "endpoint": v[0].EndpointIDOrigen = 999; break;
            case "tipo": v[0].TipoDato = "SQL"; break;
            case "fallback": v[0].CampoCorrelacionFallback = null; break;
            case "ruta": v[0].RutaRespuestaFallback = "$.data[0].id"; break;
            case "nombre": v[0].Nombre = "id;SELECT"; break;
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => _db.Repo.SaveInterfaceVariablesAsync(11, v));
        Assert.Equal(2, (await _db.Repo.GetInterfaceVariablesAsync(11)).Count);
    }

    [Fact]
    public async Task DosIdentificadores_TiposJson_AliasYVariablesSoloEnRuta()
    {
        await Guardar(); _db.Fila("701");
        var (json, path) = await Resolver().ResolverJsonAsync("""{"person":"{{idPerson}}","nested":[{"employee":"{{var:idEmployee}}","texto":"ID={{var:idPerson}}"}]}""",
            "https://example.invalid/{idEmployee}/{{var:idPerson}}");
        var nodo = JsonNode.Parse(json)!;
        Assert.Equal(701, nodo["person"]!.GetValue<int>());
        Assert.Equal(900, nodo["nested"]![0]!["employee"]!.GetValue<int>());
        Assert.Equal("ID=701", nodo["nested"]![0]!["texto"]!.GetValue<string>());
        Assert.Equal("900", JsonNode.Parse(path!)!["idEmployee"]!.GetValue<string>());
        Assert.NotNull((await Resolver().ResolverJsonAsync("{}", "https://example.invalid/{idPerson}")).PathVariables);
    }

    [Theory]
    [InlineData("B", 101, "123", 71)]
    [InlineData("A", 100, "123", 71)]
    [InlineData("A", 101, "999", 71)]
    [InlineData("A", 101, "123", 70)]
    [InlineData(null, 101, "123", 71)]
    public async Task Snapshot_NoCruzaAmbitos(string? tenant, long lote, string clave, int ep)
    {
        await Guardar(); _db.Fila("701", tenant: tenant, lote: lote, clave: clave, ep: ep);
        Assert.True((await Assert.ThrowsAsync<VariableNoDisponibleException>(() => Resolver().ResolverJsonAsync("\"{{idPerson}}\""))).Pendiente);
    }

    [Fact]
    public async Task TenantVacioNoEsComodin_LoteDeOtraInterfazNoEsElegible()
    {
        await Guardar(); _db.Fila("701");
        await Assert.ThrowsAsync<VariableNoDisponibleException>(() => Resolver(tenant: null).ResolverJsonAsync("\"{{idPerson}}\""));
        _db.Fila("702", tenant: null);
        Assert.Equal("702", (await Resolver(tenant: "").ResolverJsonAsync("\"{{idPerson}}\"")).Json);
        var ctx = F3TestDb.Contexto(); ctx.LoteID = 102;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Resolver(ctx).ResolverJsonAsync("\"{{idPerson}}\""));
    }

    [Theory]
    [InlineData("duplicado")]
    [InlineData("tipo")]
    public async Task AmbiguedadOTipoInvalido_NoUsaFallback(string caso)
    {
        await Guardar(); _db.Fila(caso == "tipo" ? "abc" : "701");
        if (caso == "duplicado") _db.Fila("701");
        var ctx = F3TestDb.Contexto(); ctx.RespuestasConfirmadas.Add(new(11, 101, 101, 84, "A", "{\"fileNumber\":\"123\"}", "702"));
        Assert.False((await Assert.ThrowsAsync<VariableNoDisponibleException>(() => Resolver(ctx).ResolverJsonAsync("\"{{idPerson}}\""))).Pendiente);
    }

    [Fact]
    public async Task PendienteNoSeCachea_AltaConfirmadaSoloProveePersona()
    {
        await Guardar(); var ctx = F3TestDb.Contexto(); var resolver = Resolver(ctx);
        await Assert.ThrowsAsync<VariableNoDisponibleException>(() => resolver.ResolverJsonAsync("\"{{idPerson}}\""));
        var http = new F3TestDb.HttpPrueba();
        await _db.Repo.EnqueueOutboundAsync(101, 11, 84, "{\"fileNumber\":\"123\"}");
        Assert.Equal(1, (await _db.Dispatcher(http).DispatchAsync(ctx, 84, "A")).Enviados);
        Assert.Single(ctx.RespuestasConfirmadas);
        Assert.Equal("701", (await resolver.ResolverJsonAsync("\"{{idPerson}}\"")).Json);
        await Assert.ThrowsAsync<VariableNoDisponibleException>(() => Resolver(ctx).ResolverJsonAsync("\"{{idEmployee}}\""));
        _db.Fila("701", "900");
        Assert.Equal("900", (await Resolver(ctx).ResolverJsonAsync("\"{{idEmployee}}\"")).Json);
    }

    [Theory]
    [InlineData("simulado")]
    [InlineData("error")]
    [InlineData("vacio")]
    [InlineData("heredado")]
    [InlineData("interfaz")]
    [InlineData("tenant-distinto")]
    [InlineData("tenant-ambiguo")]
    [InlineData("persistencia")]
    public async Task Dispatcher_NoAcreditaEvidenciaInvalida(string caso)
    {
        await Guardar(); var ctx = F3TestDb.Contexto(caso == "simulado");
        var http = new F3TestDb.HttpPrueba { Status = caso == "error" ? 500 : 200, Respuesta = caso == "vacio" ? "" : "701" };
        using var c = _db.Open();
        if (caso.StartsWith("tenant")) c.Execute("INSERT INTO Config_EndpointHeaders (EndpointID,HeaderNombre,HeaderValor) VALUES (84,'x-tenant-id','B')");
        if (caso == "tenant-ambiguo") c.Execute("INSERT INTO Config_EndpointHeaders (EndpointID,HeaderNombre,HeaderValor) VALUES (84,'X-Tenant-Id','A')");
        await _db.Repo.EnqueueOutboundAsync(caso == "heredado" ? 100 : 101, caso == "interfaz" ? 12 : 11, 84, "{\"fileNumber\":\"123\"}");
        if (caso == "persistencia")
        {
            c.Execute("CREATE TRIGGER fallo BEFORE UPDATE ON Outbound_PayloadQueue BEGIN SELECT RAISE(ABORT,'prueba de persistencia'); END;");
            await Assert.ThrowsAsync<SqliteException>(() => _db.Dispatcher(http).DispatchAsync(ctx, 84, "A"));
        }
        else await _db.Dispatcher(http).DispatchAsync(ctx, 84, "A");
        Assert.Empty(ctx.RespuestasConfirmadas);
        await Assert.ThrowsAsync<VariableNoDisponibleException>(() => Resolver(ctx).ResolverJsonAsync("\"{{idPerson}}\""));
    }

    [Theory]
    [InlineData("interfaz")]
    [InlineData("lote-origen")]
    [InlineData("lote-ejecucion")]
    [InlineData("endpoint")]
    [InlineData("tenant")]
    [InlineData("correlacion")]
    public async Task FallbackFiltraTodosLosAmbitos(string caso)
    {
        await Guardar(); var ctx = F3TestDb.Contexto();
        ctx.RespuestasConfirmadas.Add(new(caso == "interfaz" ? 12 : 11, caso == "lote-origen" ? 100 : 101,
            caso == "lote-ejecucion" ? 100 : 101, caso == "endpoint" ? 85 : 84, caso == "tenant" ? "B" : "A",
            caso == "correlacion" ? "{\"fileNumber\":\"999\"}" : "{\"fileNumber\":\"123\"}", "701"));
        await Assert.ThrowsAsync<VariableNoDisponibleException>(() => Resolver(ctx).ResolverJsonAsync("\"{{idPerson}}\""));
    }

    [Fact]
    public async Task StringEscapado_NoInyectaJsonNiUrl_NoDobleEncoding()
    {
        var vars = F3TestDb.Variables(); vars[0].TipoDato = "STRING";
        await _db.Repo.SaveInterfaceVariablesAsync(11, vars);
        const string valor = "ñ/\" &?x=#%{{idEmployee}}"; _db.Fila(valor);
        var (json, path) = await Resolver().ResolverJsonAsync("{\"id\":\"{{idPerson}}\",\"txt\":\"ID={{idPerson}}\"}", "https://example.invalid/{idPerson}");
        Assert.Equal(valor, JsonNode.Parse(json)!["id"]!.GetValue<string>());
        Assert.Equal("ID=" + valor, JsonNode.Parse(json)!["txt"]!.GetValue<string>());
        var ep = (await _db.Repo.GetEndpointAsync(85))!;
        ep.Params.Add(new() { NombreParametro = "q", ValorParametro = "{{var:idPerson}}", EsActivo = true });
        var url = await Resolver().ResolverUrlAsync(UrlBuilder.Build(ep));
        Assert.Equal("https://example.invalid/lectura?q=" + Uri.EscapeDataString(valor), url);
        using var c = _db.Open(); c.Execute("UPDATE Config_Endpoints SET RutaEndpoint='/{idPerson}' WHERE EndpointID=84");
        await _db.Repo.EnqueueOutboundAsync(101, 11, 84, json, path);
        var http = new F3TestDb.HttpPrueba(); await _db.Dispatcher(http).DispatchAsync(F3TestDb.Contexto(), 84, "A");
        Assert.Equal("https://example.invalid/" + Uri.EscapeDataString(valor), Assert.Single(http.Requests).Url);
    }

    [Theory]
    [InlineData("https://{{idPerson}}/x")]
    [InlineData("{{idPerson}}://example.invalid/x")]
    [InlineData("https://example.invalid/?{{idPerson}}=x")]
    [InlineData("https://example.invalid/#{{idPerson}}")]
    public async Task Url_NoPermiteCambiarAutoridadNiClaves(string url)
    {
        await Guardar(); _db.Fila("701");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Resolver().ResolverUrlAsync(url));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Inbound_PendienteNoEnvia_YRegistraMotivo(bool simulacion)
    {
        await Guardar(); using var c = _db.Open();
        c.Execute("UPDATE Config_Endpoints SET RutaEndpoint='/{{var:idEmployee}}',BodyTemplate='{\"id\":\"{{var:idPerson}}\"}' WHERE EndpointID=85");
        var http = new F3TestDb.HttpPrueba(); var ctx = F3TestDb.Contexto(simulacion);
        var result = await _db.Ingest(http).IngestAsync(ctx, 85, "A", false);
        Assert.Empty(http.Requests); Assert.Equal(!simulacion, result.TieneErrores);
        var paso = Assert.Single(await _db.Repo.GetBatchStepsAsync(101));
        Assert.Equal(simulacion ? "OMITIDO" : "CON_ERRORES", paso.EstadoPaso); Assert.Contains("idEmployee", paso.DetalleError);
    }

    [Fact]
    public async Task Inbound_ResuelveRutaYBodyUsandoTenantDelPaso()
    {
        await Guardar(); _db.Fila("701"); using var c = _db.Open();
        c.Execute("UPDATE Config_Endpoints SET RutaEndpoint='/{{var:idEmployee}}',BodyTemplate='{\"id\":\"{{var:idPerson}}\"}' WHERE EndpointID=85");
        var ctx = F3TestDb.Contexto(true); ctx.TenantPaso = "OTRO";
        var http = new F3TestDb.HttpPrueba { Respuesta = "{\"data\":[]}" };
        Assert.False((await _db.Ingest(http).IngestAsync(ctx, 85, "A", false)).TieneErrores);
        var request = Assert.Single(http.Requests); Assert.EndsWith("/900", request.Url);
        Assert.Equal(701, JsonNode.Parse(request.Body!)!["id"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("campo")]
    [InlineData("origen")]
    [InlineData("fallback")]
    public async Task ReferenciasModificadas_SeValidanTambienAlEjecutar(string caso)
    {
        await Guardar(); _db.Fila("701"); using var c = _db.Open();
        c.Execute(caso switch
        {
            "campo" => "UPDATE Config_FieldMappings SET EsActivo=0 WHERE EndpointID=71 AND NombreCampoDestino='idPerson'",
            "origen" => "UPDATE Config_Endpoints SET TablaStagingDestino='Staging_Catalogo' WHERE EndpointID=71",
            _ => "UPDATE Config_Endpoints SET EsActivo=0 WHERE EndpointID=84"
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Resolver().ResolverJsonAsync("\"{{idPerson}}\""));
    }

    [Theory]
    [InlineData("$.data.id", "{\"data\":{\"id\":702}}", true)]
    [InlineData("$", "\"702\"", true)]
    [InlineData("$", "[702]", false)]
    [InlineData("$", "null", false)]
    [InlineData("$.data.id", "{\"data\":[{\"id\":702}]}", false)]
    public async Task Fallback_LeeSoloEscalarORutaDeObjeto(string ruta, string respuesta, bool disponible)
    {
        var vars = F3TestDb.Variables(); vars[0].RutaRespuestaFallback = ruta;
        await _db.Repo.SaveInterfaceVariablesAsync(11, vars); _db.Fila(null);
        var ctx = F3TestDb.Contexto();
        ctx.RespuestasConfirmadas.Add(new(11, 101, 101, 84, "A", "{\"fileNumber\":\"123\"}", respuesta));
        if (disponible) Assert.Equal("702", (await Resolver(ctx).ResolverJsonAsync("\"{{idPerson}}\"")).Json);
        else Assert.True((await Assert.ThrowsAsync<VariableNoDisponibleException>(() => Resolver(ctx).ResolverJsonAsync("\"{{idPerson}}\""))).Pendiente);
    }

    [Fact]
    public async Task Fallback_RutaRaiz_CuerpoTextoPlano_DevuelveElValor()
    {
        // P4: el alta responde el id como texto plano (sin objeto JSON). La ruta "$" devuelve "2207".
        var vars = F3TestDb.Variables(); vars[0].RutaRespuestaFallback = "$";
        await _db.Repo.SaveInterfaceVariablesAsync(11, vars); _db.Fila(null);
        var ctx = F3TestDb.Contexto();
        ctx.RespuestasConfirmadas.Add(new(11, 101, 101, 84, "A", "{\"fileNumber\":\"123\"}", "2207"));
        Assert.Equal("2207", (await Resolver(ctx).ResolverJsonAsync("\"{{idPerson}}\"")).Json);
    }

    [Fact]
    public async Task Fallback_Ambiguo_NoSeleccionaPrimerResultado()
    {
        await Guardar(); var ctx = F3TestDb.Contexto();
        ctx.RespuestasConfirmadas.Add(new(11, 101, 101, 84, "A", "{\"fileNumber\":\"123\"}", "701"));
        ctx.RespuestasConfirmadas.Add(new(11, 101, 101, 84, "A", "{\"fileNumber\":\"123\"}", "701"));
        Assert.False((await Assert.ThrowsAsync<VariableNoDisponibleException>(() => Resolver(ctx).ResolverJsonAsync("\"{{idPerson}}\""))).Pendiente);
    }

    [Theory]
    [InlineData("{{var:nombre-invalido}}")]
    [InlineData("{{var:idPerson}")]
    [InlineData("{{idPerson}")]
    public async Task SintaxisInvalida_NoQuedaLiteralEnJsonNiUrl(string token)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Resolver().ResolverJsonAsync(System.Text.Json.JsonSerializer.Serialize(token)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Resolver().ResolverUrlAsync("https://example.invalid/" + token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Resolver().ResolverUrlAsync("https://example.invalid/?q=" + Uri.EscapeDataString(token)));
    }

    [Fact]
    public async Task NombreDePropiedadJson_NoAdmiteVariables()
    {
        await Guardar(); _db.Fila("701");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Resolver().ResolverJsonAsync("{\"{{var:idPerson}}\":1}"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Inbound_ConfiguracionInvalidaCierraTraza_IndependienteContinua(bool simulacion)
    {
        using var c = _db.Open();
        c.Execute("UPDATE Config_Endpoints SET RutaEndpoint='/{{var:sinConfig}}' WHERE EndpointID=85");
        var http = new F3TestDb.HttpPrueba { Respuesta = "{\"data\":[]}" };
        var ctx = F3TestDb.Contexto(simulacion);
        Assert.True((await _db.Ingest(http).IngestAsync(ctx, 85, "A", false)).TieneErrores);
        Assert.Empty(http.Requests); Assert.True(ctx.HuboErroresValidacion);
        Assert.Equal("ERROR", Assert.Single(await _db.Repo.GetBatchStepsAsync(101)).EstadoPaso);
        Assert.False((await _db.Ingest(http).IngestAsync(ctx, 70, null, false)).TieneErrores);
        Assert.Single(http.Requests);
    }

    [Fact]
    public async Task MigracionEsquema_RepetibleYPreservaDatos()
    {
        using var c = _db.Open();
        c.Execute("DROP TABLE Config_InterfaceVariables; ALTER TABLE Config_TransformMappings DROP COLUMN ExigirEquivalencia; ALTER TABLE Config_TransformMappings DROP COLUMN TratamientoVacio;");
        await _db.Repo.EnsureVariablesSchemaAsync(); await Guardar();
        var ids = (await _db.Repo.GetInterfaceVariablesAsync(11)).Select(v => v.InterfaceVariableID).ToArray();
        await _db.Repo.EnsureVariablesSchemaAsync();
        Assert.Equal(ids, (await _db.Repo.GetInterfaceVariablesAsync(11)).Select(v => v.InterfaceVariableID));
        Assert.Equal("ok", c.ExecuteScalar<string>("PRAGMA integrity_check"));
    }
}
