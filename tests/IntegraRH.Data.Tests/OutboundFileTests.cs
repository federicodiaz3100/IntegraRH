using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;
using IntegraRH.Data.Repositories;
using IntegraRH.Engine;
using IntegraRH.Engine.Auth;
using IntegraRH.Engine.Http;
using IntegraRH.Engine.Orchestration;
// Alias para evitar ambigÃ¼edad con System.Threading.ExecutionContext
using IntegrationContext = IntegraRH.Core.Models.IntegrationContext;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Tests puros del helper de destinos outbound "archivo" (file://):
/// detecciÃ³n de esquema, resoluciÃ³n de directorios, nombre de archivo
/// y escritura atÃ³mica con JSON indentado (UTF-8 sin BOM).
/// </summary>
public sealed class FileDestinationTests
{
    [Theory]
    [InlineData("file://C:\\salidas\\json", true)]
    [InlineData("FILE://C:\\salidas", true)]           // case-insensitive
    [InlineData("https://api.x.com", false)]
    [InlineData("http://api.x.com", false)]
    [InlineData(null, false)]
    [InlineData("", false)]
    public void EsRutaArchivo_DetectaSoloEsquemaFile(string? url, bool esperado) =>
        Assert.Equal(esperado, FileDestination.EsRutaArchivo(url));

    [Fact]
    public void ResolverDirectorio_RutaConUnidad() =>
        Assert.Equal(@"C:\salidas\json", FileDestination.ResolverDirectorio(@"file://C:\salidas\json"));

    [Fact]
    public void ResolverDirectorio_RutaUNC() =>
        Assert.Equal(@"\\servidor\share\json", FileDestination.ResolverDirectorio(@"file://\\servidor\share\json"));

    [Fact]
    public void ResolverDirectorio_TrimaSeparadoresYEspacios()
    {
        Assert.Equal(@"C:\salidas", FileDestination.ResolverDirectorio(@"  file://C:\salidas\  "));
        Assert.Equal(@"C:\salidas", FileDestination.ResolverDirectorio(@"file://C:\salidas/"));
    }

    [Fact]
    public void ResolverDirectorio_RechazaUrlNoFile() =>
        Assert.Throws<ArgumentException>(() => FileDestination.ResolverDirectorio("https://x"));

    [Fact]
    public void NombreArchivo_PatronOrdenable_YUnicoPorOutboundID()
    {
        var ts = new DateTimeOffset(2026, 10, 17, 14, 30, 5, TimeSpan.FromHours(-3));
        Assert.Equal("integrarh_20261017-143005_42.json", FileDestination.NombreArchivo(42, ts));
        // Dos payloads del mismo segundo: el OutboundID evita colisiÃ³n.
        Assert.NotEqual(FileDestination.NombreArchivo(42, ts), FileDestination.NombreArchivo(43, ts));
    }

    [Fact]
    public async Task EscribirAsync_CreaDirectorio_EscribeIndentadoSinBom_SinTmp()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"integrarh-fd-{Guid.NewGuid():N}", "sub");
        try
        {
            var ruta = await FileDestination.EscribirAsync(dir, 7, "{\"a\":1,\"b\":[2,3]}");

            Assert.True(File.Exists(ruta));
            Assert.StartsWith("integrarh_", Path.GetFileName(ruta));
            Assert.Equal(dir, Path.GetDirectoryName(ruta));

            var bytes = await File.ReadAllBytesAsync(ruta);
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF,
                "el archivo no debe tener BOM");

            var texto = File.ReadAllText(ruta);
            Assert.Contains("\n", texto); // indentado (multilÃ­nea)
            using var doc = JsonDocument.Parse(texto);
            Assert.Equal(1, doc.RootElement.GetProperty("a").GetInt32());

            Assert.Empty(Directory.GetFiles(dir, "*.tmp")); // escritura atÃ³mica: no queda temporal
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(dir)!, recursive: true); } catch { /* temp */ }
        }
    }

    [Fact]
    public async Task EscribirAsync_PayloadNoValido_SeEscribeTalCual()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"integrarh-fd-{Guid.NewGuid():N}");
        try
        {
            var ruta = await FileDestination.EscribirAsync(dir, 1, "no-es-json");
            Assert.Equal("no-es-json", await File.ReadAllTextAsync(ruta));
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { /* temp */ } }
    }
}

/// <summary>
/// Tests del OutboundDispatcher en modo archivo sobre una BD temporal:
/// Ã©xito (ENVIADO + archivo en disco), fallo de IO (REINTENTO/ERROR segÃºn
/// intentos) y no-colisiÃ³n entre payloads del mismo lote.
/// </summary>
public sealed class OutboundFileDispatcherTests : IDisposable
{
    private readonly string _dbPath;
    private readonly string _salidaDir;
    private string Cs =>
        new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString();

    public OutboundFileDispatcherTests()
    {
        _dbPath = TestDb.NewTempDbPath();
        _salidaDir = Path.Combine(Path.GetTempPath(), $"integrarh-disp-{Guid.NewGuid():N}");
        CrearDb();
    }

    // Schema con el set COMPLETO de columnas que lee GetEndpointAsync (la tabla
    // mÃ­nima de TestDb no alcanza) + tablas hijas que consulta.
    private void CrearDb()
    {
        using var conn = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = _dbPath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false,
            }.ConnectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
CREATE TABLE Config_Endpoints (
    EndpointID INTEGER PRIMARY KEY AUTOINCREMENT,
    SistemaOrigen TEXT NOT NULL DEFAULT 'SYS',
    AuthID INTEGER NULL,
    Tratar404ComoFallida INTEGER NOT NULL DEFAULT 0,
    NombreEndpoint TEXT NOT NULL DEFAULT 'ep',
    URL_Base TEXT NOT NULL,
    RutaEndpoint TEXT NOT NULL DEFAULT '/x',
    MetodoHTTP TEXT NOT NULL DEFAULT 'POST',
    TablaStagingDestino TEXT NOT NULL DEFAULT 'Staging_GenericData',
    SinApi INTEGER NOT NULL DEFAULT 0,
    TipoBody TEXT NOT NULL DEFAULT 'NONE',
    BodyTemplate TEXT NULL,
    TenantCode TEXT NULL,
    SoportaPaginacion INTEGER NOT NULL DEFAULT 0,
    TipoPaginacion TEXT NULL,
    JSONPath_PaginaActual TEXT NULL,
    JSONPath_TotalPaginas TEXT NULL,
    JSONPath_TotalRegistros TEXT NULL,
    JSONPath_EsUltimaPagina TEXT NULL,
    JSONPath_CursorSiguiente TEXT NULL,
    NombreParamPagina TEXT NULL,
    NombreParamTamano TEXT NULL,
    TamanoPagina INTEGER NULL,
    JSONPath_NodosDatos TEXT NULL,
    PaginaInicial INTEGER NOT NULL DEFAULT 1,
    CheckpointHabilitado INTEGER NOT NULL DEFAULT 0,
    CheckpointCampo TEXT NULL,
    CheckpointTipo TEXT NULL,
    CheckpointOperador TEXT NULL,
    EsActivo INTEGER NOT NULL DEFAULT 1
);
CREATE TABLE Config_EndpointHeaders (HeaderID INTEGER PRIMARY KEY, EndpointID INTEGER,
    HeaderNombre TEXT, HeaderValor TEXT, EsDinamico INTEGER, EsActivo INTEGER);
CREATE TABLE Config_EndpointParams (ParamID INTEGER PRIMARY KEY, EndpointID INTEGER,
    NombreParametro TEXT, ValorParametro TEXT, EsDinamico INTEGER, EsActivo INTEGER);
CREATE TABLE Config_FieldMappings (MappingID INTEGER PRIMARY KEY, EndpointID INTEGER,
    JSON_Path TEXT, ColumnaStaging TEXT, TipoDato TEXT, NombreCampoDestino TEXT,
    EsClaveNegocio INTEGER NOT NULL DEFAULT 0, EsActivo INTEGER);
CREATE TABLE Config_EndpointColumnMappings (MappingID INTEGER PRIMARY KEY AUTOINCREMENT, EndpointID INTEGER,
    RutaJSON TEXT, NombreColumna TEXT, TipoDato TEXT, EsClave INTEGER, Orden INTEGER, EsActivo INTEGER);
CREATE TABLE Config_Authentication (AuthID INTEGER PRIMARY KEY, SistemaOrigen TEXT,
    TipoAuth TEXT, EsActivo INTEGER NOT NULL DEFAULT 1);
CREATE TABLE Outbound_PayloadQueue (
    OutboundID INTEGER PRIMARY KEY AUTOINCREMENT,
    LoteID INTEGER NOT NULL,
    InterfaceID INTEGER NOT NULL,
    EndpointID_Destino INTEGER NOT NULL,
    PayloadJSON TEXT NOT NULL,
    Estado TEXT NOT NULL DEFAULT 'PENDIENTE',
    Intentos INTEGER NOT NULL DEFAULT 0,
    HTTP_StatusCode INTEGER NULL,
    RespuestaDestino TEXT NULL,
    DetalleError TEXT NULL,
    FechaCreacion TEXT NOT NULL DEFAULT (datetime('now')),
    FechaEnvio TEXT NULL,
    PathVariables TEXT NULL,
    MotivoBloqueo TEXT NULL,
    FechaBloqueo TEXT NULL
);
CREATE TABLE Log_OutboundDespachos (
    DespachoID INTEGER PRIMARY KEY AUTOINCREMENT,
    LoteID_Ejecucion INTEGER NOT NULL, StepID INTEGER NULL,
    OutboundID INTEGER NOT NULL, LoteID_Origen INTEGER NOT NULL,
    EndpointID_Destino INTEGER NOT NULL, FechaInicio TEXT NOT NULL,
    FechaFin TEXT NULL, Resultado TEXT NOT NULL DEFAULT 'INICIADO',
    HTTP_StatusCode INTEGER NULL, Detalle TEXT NULL
);";
        cmd.ExecuteNonQuery();
    }

    private int InsertEndpoint(string urlBase)
    {
        using var conn = new SqliteConnection(Cs);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "INSERT INTO Config_Endpoints (URL_Base) VALUES ($u); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$u", urlBase);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private long InsertPayload(int destino, string payloadJson, int intentos = 0)
    {
        using var conn = new SqliteConnection(Cs);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            @"INSERT INTO Outbound_PayloadQueue (LoteID, InterfaceID, EndpointID_Destino, PayloadJSON, Estado, Intentos)
              VALUES (1, 1, $d, $p, 'PENDIENTE', $n); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$d", destino);
        cmd.Parameters.AddWithValue("$p", payloadJson);
        cmd.Parameters.AddWithValue("$n", intentos);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private (string estado, object intentos, object fechaEnvio, object httpStatus, object respuesta)
        ReadPayload(long outboundID)
    {
        using var conn = new SqliteConnection(Cs);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "SELECT Estado, Intentos, FechaEnvio, HTTP_StatusCode, RespuestaDestino FROM Outbound_PayloadQueue WHERE OutboundID=$id;";
        cmd.Parameters.AddWithValue("$id", outboundID);
        using var r = cmd.ExecuteReader();
        r.Read();
        return (r.GetString(0), r.GetValue(1), r.GetValue(2), r.GetValue(3), r.GetValue(4));
    }

    private static OutboundDispatcher NewDispatcher(SqliteRepository repo) =>
        new(repo, new NoopHttp(),
            new AuthProviderFactory(new NoopHttpFactory(), new NoopExecLogger(), repo, new AuthLocks()),
            NullLogger<OutboundDispatcher>.Instance);

    [Fact]
    public async Task ModoArchivo_PayloadExitoso_EscribeJson_YMarcaEnviadoSinStatusCode()
    {
        var destino = InsertEndpoint($"file://{_salidaDir}");
        var id = InsertPayload(destino, "{\"orden\":1}");

        var repo = new SqliteRepository(Cs);
        var (_, enviados, _) = await NewDispatcher(repo).DispatchAsync(new IntegrationContext(), destino);

        Assert.Equal(1, enviados);
        var archivos = Directory.GetFiles(_salidaDir, "integrarh_*.json");
        Assert.Single(archivos);
        using (var doc = JsonDocument.Parse(File.ReadAllText(archivos[0])))
            Assert.Equal(1, doc.RootElement.GetProperty("orden").GetInt32());

        var fila = ReadPayload(id);
        Assert.Equal("ENVIADO", fila.estado);
        Assert.NotEqual(DBNull.Value, fila.fechaEnvio);
        Assert.Equal(DBNull.Value, fila.httpStatus);          // modo archivo: sin status HTTP
        Assert.StartsWith("archivo:", (string)fila.respuesta); // auditorÃ­a con la ruta escrita
    }

    [Fact]
    public async Task ModoArchivo_DosPayloadsMismoLote_NoColisionan()
    {
        var destino = InsertEndpoint($"file://{_salidaDir}");
        InsertPayload(destino, "{\"n\":1}");
        InsertPayload(destino, "{\"n\":2}");

        var (_, enviados, _) = await NewDispatcher(new SqliteRepository(Cs))
            .DispatchAsync(new IntegrationContext(), destino);

        Assert.Equal(2, enviados);
        Assert.Equal(2, Directory.GetFiles(_salidaDir, "integrarh_*.json").Length);
    }

    [Fact]
    public async Task ModoArchivo_FalloIO_PrimerIntentoMarcaReintento()
    {
        // Directorio invÃ¡lido: la ruta de salida estÃ¡ "debajo" de un archivo â†’ IOException.
        var blocker = Path.Combine(Path.GetTempPath(), $"integrarh-blocker-{Guid.NewGuid():N}.bin");
        File.WriteAllText(blocker, "x");
        try
        {
            var destino = InsertEndpoint($"file://{Path.Combine(blocker, "salidas")}");
            var id = InsertPayload(destino, "{}", intentos: 0);

            var (_, enviados, _) = await NewDispatcher(new SqliteRepository(Cs))
                .DispatchAsync(new IntegrationContext(), destino);
            
            Assert.Equal(0, enviados);
            var fila = ReadPayload(id);
            Assert.Equal("REINTENTO", fila.estado);
            Assert.Equal(1, Convert.ToInt64(fila.intentos));
            Assert.Equal(DBNull.Value, fila.fechaEnvio);
            Assert.False(string.IsNullOrWhiteSpace(ReadDetalle(id))); // DetalleError con el fallo de IO
        }
        finally { File.Delete(blocker); }
    }

    [Fact]
    public async Task ModoArchivo_FalloIO_AgotarIntentosMarcaError_DeadLetter()
    {
        var blocker = Path.Combine(Path.GetTempPath(), $"integrarh-blocker-{Guid.NewGuid():N}.bin");
        File.WriteAllText(blocker, "x");
        try
        {
            var destino = InsertEndpoint($"file://{Path.Combine(blocker, "salidas")}");
            var id = InsertPayload(destino, "{}", intentos: 2); // prÃ³ximo fallo = intento 3

            await NewDispatcher(new SqliteRepository(Cs))
                .DispatchAsync(new IntegrationContext(), destino);

            var fila = ReadPayload(id);
            Assert.Equal("ERROR", fila.estado);
            Assert.Equal(3, Convert.ToInt64(fila.intentos));
        }
        finally { File.Delete(blocker); }
    }

    private string? ReadDetalle(long outboundID)
    {
        using var conn = new SqliteConnection(Cs);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT DetalleError FROM Outbound_PayloadQueue WHERE OutboundID=$id;";
        cmd.Parameters.AddWithValue("$id", outboundID);
        return cmd.ExecuteScalar() as string;
    }

    public void Dispose()
    {
        TestDb.CleanupDb(_dbPath);
        try { if (Directory.Exists(_salidaDir)) Directory.Delete(_salidaDir, recursive: true); }
        catch { /* temp */ }
    }

    // â”€â”€ Fakes â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€
    private sealed class NoopHttp : IHttpEngine
    {
        public Task<Core.Models.HttpResponse> SendAsync(
            string url, string method, Dictionary<string, string> headers,
            string? body = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("modo archivo: no debe haber HTTP");
    }

    private sealed class NoopHttpFactory : System.Net.Http.IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    private sealed class NoopExecLogger : IExecutionLogger
    {
        public Task<long> IniciarLoteAsync(int interfaceID, string nombreInterface, string sistemaOrigen,
            int? endpointID = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task FinalizarLoteAsync(long loteID, string estado, int totalRegistros = 0,
            string? mensajeError = null, StagingResult? auditoria = null,
            int paginasConError = 0, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<long> IniciarPasoAsync(long loteID, int pasoNumero, string nombrePaso,
            string? contextPayload = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task FinalizarPasoAsync(long stepID, string estado, int registrosAfectados = 0,
            int? httpStatusCode = null, string? detalleError = null,
            StagingResult? auditoria = null, int? entrada = null, int? salida = null,
            int? descartados = null, int? nuevos = null, int? modificados = null,
            int? sinCambios = null, string? resumen = null,
            CancellationToken ct = default, int? bloqueosValidacion = null) => throw new NotSupportedException();
        public Task<long> IniciarPaginaAsync(long loteID, int endpointID, int numeroPagina,
            int? totalPaginas = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task FinalizarPaginaAsync(long paginacionID, string estado, int registrosPagina = 0,
            int? totalPaginas = null, int? totalRegistros = null, int? httpStatusCode = null,
            string? detalleError = null, StagingResult? auditoria = null,
            CancellationToken ct = default) => throw new NotSupportedException();
        public Task ActualizarTokenAsync(int authID, string token, int? segundosExpiracion = null,
            DateTime? fechaExpiracionExacta = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task ActualizarProximaEjecucionAsync(int interfaceID, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task InsertInboundMetricsAsync(LogInboundMetrics metricas, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task InsertOutboundMetricsAsync(LogOutboundMetrics metricas, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task InsertReconciliacionResumenAsync(LogReconciliacionResumen resumen, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task InsertParametrosConsumidosAsync(List<LogParametrosConsumidos> parametros, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task InsertCheckpointAplicadoAsync(LogCheckpointAplicado checkpoint, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task InsertRechazoDetalleAsync(List<LogRechazoDetalle> rechazos, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<int> InsertErrorDiagnosticoAsync(LogErrorDiagnostico error, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task UpdateErrorRutaAtaljoAsync(long errorDiagnosticoID, string? rutaAtajo, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task InsertAuditoriaConfiguracionAsync(string tablaAfectada, string operacionTipo, string registroID,
            string? camposAnterior = null, string? camposNuevo = null, string? motivo = null, CancellationToken ct = default)
            => throw new NotSupportedException();
    }
}

/// <summary>
/// Tests del worker de retenciÃ³n: purga solo integrarh_*.json viejos del directorio,
/// conserva recientes/archivos ajenos, y dias<=0 desactiva la purga.
/// </summary>
public sealed class SalidaJsonCleanupTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"integrarh-cleanup-{Guid.NewGuid():N}");

    private string Touch(string nombre, int edadDias)
    {
        var ruta = Path.Combine(_dir, nombre);
        File.WriteAllText(ruta, "{}");
        File.SetLastWriteTimeUtc(ruta, DateTime.UtcNow.AddDays(-edadDias));
        return ruta;
    }

    [Fact]
    public void PurgarDirectorio_BorraViejos_ConservaRecientesYAjenos()
    {
        Directory.CreateDirectory(_dir);
        var viejo = Touch("integrarh_20260101-000000_1.json", edadDias: 40);
        var reciente = Touch("integrarh_20261010-000000_2.json", edadDias: 5);
        var ajeno = Touch("otroarchivo.csv", edadDias: 90);
        var ajenoNuevo = Touch("manual.json", edadDias: 90);

        var borrados = SalidaJsonCleanupWorker.PurgarDirectorio(
            _dir, dias: 30, DateTimeOffset.Now, NullLogger.Instance);

        Assert.Equal(1, borrados);
        Assert.False(File.Exists(viejo));
        Assert.True(File.Exists(reciente));
        Assert.True(File.Exists(ajeno));
        Assert.True(File.Exists(ajenoNuevo));
    }

    [Fact]
    public void PurgarDirectorio_DiasCero_o_DirectorioInexistente_NoBorraNada()
    {
        Directory.CreateDirectory(_dir);
        var viejo = Touch("integrarh_20260101-000000_1.json", edadDias: 999);

        Assert.Equal(0, SalidaJsonCleanupWorker.PurgarDirectorio(_dir, 0, DateTimeOffset.Now, NullLogger.Instance));
        Assert.True(File.Exists(viejo)); // dias=0 = purga desactivada

        Assert.Equal(0, SalidaJsonCleanupWorker.PurgarDirectorio(
            Path.Combine(_dir, "no-existe"), 30, DateTimeOffset.Now, NullLogger.Instance));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { /* temp */ }
    }
}

/// <summary>
/// GetFileOutputDirsAsync: solo URL_Base file://, distintas, e INCLUEYE endpoints
/// inactivos (el worker de retenciÃ³n debe seguir purgando sus directorios).
/// </summary>
public sealed class FileOutputDirsRepositoryTests
{
    [Fact]
    public async Task GetFileOutputDirs_IncluyeInactivos_ExcluyeHttp()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = new SqliteConnectionStringBuilder
            {
                DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
            }.ToString();

            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                TestDb.Exec(conn,
                    "INSERT INTO Config_Endpoints (SistemaOrigen, NombreEndpoint, URL_Base, RutaEndpoint, EsActivo) " +
                    "VALUES ('S','a','file://C:\\salidas','/x',1);");
                TestDb.Exec(conn,
                    "INSERT INTO Config_Endpoints (SistemaOrigen, NombreEndpoint, URL_Base, RutaEndpoint, EsActivo) " +
                    "VALUES ('S','b','file://C:\\salidas','/y',0);"); // duplicado + inactivo
                TestDb.Exec(conn,
                    "INSERT INTO Config_Endpoints (SistemaOrigen, NombreEndpoint, URL_Base, RutaEndpoint, EsActivo) " +
                    "VALUES ('S','c','file://\\\\servidor\\share','/z',1);");
                TestDb.Exec(conn,
                    "INSERT INTO Config_Endpoints (SistemaOrigen, NombreEndpoint, URL_Base, RutaEndpoint, EsActivo) " +
                    "VALUES ('S','d','https://api.x.com','/w',1);");
            }

            var dirs = await new SqliteRepository(cs).GetFileOutputDirsAsync();

            Assert.Equal(2, dirs.Count); // DISTINCT: el duplicado sale una vez; http excluido
            Assert.Contains("file://C:\\salidas", dirs);
            Assert.Contains(@"file://\\servidor\share", dirs);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }
}
