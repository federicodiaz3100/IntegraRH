using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using IntegraRH.Core.Interfaces;
using IntegraRH.Data.Repositories;
using IntegraRH.Engine.Auth;
using IntegraRH.Engine.Http;
using IntegraRH.Engine.Orchestration;
using IntegrationContext = IntegraRH.Core.Models.IntegrationContext;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Tests de las guardas que hacen seguro el paralelismo del scheduler (§10.6).
///
/// El loop serial del Engine protegía por accidente dos escrituras compartidas:
/// 1. La cola outbound se drena POR ENDPOINT DESTINO (GetPendingOutboundAsync es un SELECT sin
///    reserva). Dos interfaces con el mismo destino en paralelo leerían las mismas filas y
///    entregarían dos veces el mismo payload.
/// 2. Las auth OAuth renuevan y persisten token en Config_Authentication. Dos corridas que
///    compartan AuthID lanzarían dos logines y se pisarían el token cacheado.
///
/// Acá se prueba que las guardas (mutex por destino y mutex por AuthID) cierran ambos agujeros
/// sin convertir el paralelismo en serial (destinos distintos sí conviven).
/// </summary>
public sealed class GuardasParalelismoTests : IDisposable
{
    private readonly string _dbPath;
    private string Cs =>
        new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString();

    public GuardasParalelismoTests()
    {
        _dbPath = TestDb.NewTempDbPath();
        TestDb.CreatePlain(_dbPath);
    }

    public void Dispose() => TestDb.CleanupDb(_dbPath);

    // ── Helpers ───────────────────────────────────────────────────────────────

    private int InsertEndpoint(string nombre, string urlBase, int? authID = null)
    {
        using var conn = new SqliteConnection(Cs);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            @"INSERT INTO Config_Endpoints
                (SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP)
              VALUES ('SYS', $a, $n, $u, '/ingest', 'POST');
              SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$a", (object?)authID ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$n", nombre);
        cmd.Parameters.AddWithValue("$u", urlBase);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private void InsertPayloads(int destino, int cantidad)
    {
        using var conn = new SqliteConnection(Cs);
        conn.Open();
        for (int i = 1; i <= cantidad; i++)
            TestDb.InsertOutbound(conn, loteID: destino, "PENDIENTE",
                interfaceID: 100 + destino, endpointIDDestino: destino,
                payloadJson: $"{{\"n\":{i}}}");
    }

    private List<string> ReadEstados(int destino)
    {
        using var conn = new SqliteConnection(Cs);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Estado FROM Outbound_PayloadQueue WHERE EndpointID_Destino=$d;";
        cmd.Parameters.AddWithValue("$d", destino);
        var estados = new List<string>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) estados.Add(r.GetString(0));
        return estados;
    }

    private OutboundDispatcher NewDispatcher(SqliteRepository repo, IHttpEngine http) =>
        new(repo, http,
            new AuthProviderFactory(new PassHttpFactory(), new ExecutionLogger(repo), repo, new AuthLocks()),
            NullLogger<OutboundDispatcher>.Instance);

    // ── Guarda 1: drenado serializada por destino ─────────────────────────────

    [Fact]
    public async Task DosCorridasConcurrentes_MismoDestino_NoDuplicanEntregas()
    {
        var destino = InsertEndpoint("dest-shared", "http://api.local");
        InsertPayloads(destino, cantidad: 4);
        SqliteConnection.ClearAllPools();

        var repo = new SqliteRepository(Cs);
        var http = new ConteoHttp(delayMs: 30);
        var dispatcher = NewDispatcher(repo, http);

        // Dos interfaces distintas, mismo endpoint destino, drenando a la vez.
        var uno = dispatcher.DispatchAsync(new IntegrationContext(), destino);
        var dos = dispatcher.DispatchAsync(new IntegrationContext(), destino);
        var resultados = await Task.WhenAll(uno, dos);

        // El número que importa: 4 entregas, no 8.
        Assert.Equal(4, http.TotalEnvios);
        Assert.Equal(1, http.MaxEnVuelo);                       // nunca dos entregas al mismo destino a la vez
        Assert.Equal(4, resultados.Sum(r => r.Enviados));
        Assert.Equal(4, resultados.Sum(r => r.EnCola));         // una vio la cola, la segunda la encontró vacía
        Assert.All(ReadEstados(destino), e => Assert.Equal("ENVIADO", e));
    }

    [Fact]
    public async Task DestinosDistintos_ConCurrentes_SeAtiendenEnParalelo()
    {
        var destinoA = InsertEndpoint("dest-a", "http://a.local");
        var destinoB = InsertEndpoint("dest-b", "http://b.local");
        InsertPayloads(destinoA, cantidad: 4);
        InsertPayloads(destinoB, cantidad: 4);
        SqliteConnection.ClearAllPools();

        var repo = new SqliteRepository(Cs);
        var http = new ConteoHttp(delayMs: 40);
        var dispatcher = NewDispatcher(repo, http);

        var a = dispatcher.DispatchAsync(new IntegrationContext(), destinoA);
        var b = dispatcher.DispatchAsync(new IntegrationContext(), destinoB);
        var resultados = await Task.WhenAll(a, b);

        Assert.Equal(4, resultados[0].Enviados);
        Assert.Equal(4, resultados[1].Enviados);
        Assert.Equal(8, http.TotalEnvios);
        // El mutex es por destino, no global: dos destinos distintos sí se solapan en el tiempo.
        Assert.True(http.MaxEnVuelo >= 2,
            $"los destinos no debieron serializarse (MaxEnVuelo={http.MaxEnVuelo})");
    }

    // ── Guarda 2: renovación de token bajo mutex por AuthID ───────────────────

    private int InsertAuth(string sistema, string token, string expiraSql, string clientId = "cid")
    {
        using var conn = new SqliteConnection(Cs);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            @"INSERT INTO Config_Authentication
                (SistemaOrigen, TipoAuth, AuthURL, MetodoHTTP, ClientId, ApiSecret,
                 JSON_Path_Token, TokenActual, FechaExpiracionToken, EsActivo)
              VALUES ($s, 'OAUTH_CLIENT_CRED', 'http://login.local/token', 'POST', $c, 'secret',
                      '$.access_token', $t, " + expiraSql + @", 1);
              SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$s", sistema);
        cmd.Parameters.AddWithValue("$c", clientId);
        cmd.Parameters.AddWithValue("$t", (object?)token ?? DBNull.Value);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    [Fact]
    public async Task DosInterfacesMismaCredencialVencida_HacenUnSoloLogin()
    {
        var authID = InsertAuth("SYS-DUP", token: "token-viejo",
            expiraSql: "datetime('now','-1 hour')");
        SqliteConnection.ClearAllPools();

        var repo = new SqliteRepository(Cs);
        var handler = new LoginHandler(delayMs: 200);
        var factory = new AuthProviderFactory(
            new HandlerHttpFactory(handler), new ExecutionLogger(repo), repo, new AuthLocks());

        // Dos copias de la misma credencial, como las dos interfaces que las leyeron cada una.
        var configA = await repo.GetAuthAsync(authID);
        var configB = await repo.GetAuthAsync(authID);
        Assert.NotNull(configA);
        Assert.NotNull(configB);

        var tareas = Task.WhenAll(factory.GetHeadersAsync(configA!), factory.GetHeadersAsync(configB!));
        var headers = await tareas;

        // Un solo login: la segunda espera el lock, relee y ve el token ya vigente.
        Assert.Equal(1, handler.Logins);
        // Y ambas quedan con el MISMO token (no un login que pisa al otro).
        Assert.Equal(headers[0]["Authorization"], headers[1]["Authorization"]);
        Assert.StartsWith("Bearer tok-", headers[0]["Authorization"]);

        // Persistido con expiración futura, para que la próxima corrida no renueve.
        using var conn = new SqliteConnection(Cs);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            @"SELECT TokenActual, FechaExpiracionToken > datetime('now','+5 minutes')
              FROM Config_Authentication WHERE AuthID = $id;";
        cmd.Parameters.AddWithValue("$id", authID);
        using var r = cmd.ExecuteReader();
        r.Read();
        Assert.Equal($"Bearer {r.GetString(0)}", headers[0]["Authorization"]);
        Assert.Equal(1L, Convert.ToInt64(r.GetValue(1)));  // expiración futura: la próxima no renueva
    }

    [Fact]
    public async Task TokenVigente_NoDisparaNingunLogin()
    {
        var authID = InsertAuth("SYS-OK", token: "token-bueno",
            expiraSql: "datetime('now','+2 hours')");
        SqliteConnection.ClearAllPools();

        var repo = new SqliteRepository(Cs);
        var handler = new LoginHandler(delayMs: 10);
        var factory = new AuthProviderFactory(
            new HandlerHttpFactory(handler), new ExecutionLogger(repo), repo, new AuthLocks());

        var config = await repo.GetAuthAsync(authID);
        var headers = await factory.GetHeadersAsync(config!);

        Assert.Equal(0, handler.Logins);
        Assert.Equal("Bearer token-bueno", headers["Authorization"]);
    }

    [Fact]
    public async Task CredencialesDistintas_SeRenuevanSinBloquearseEntreSi()
    {
        var authA = InsertAuth("SYS-A", token: "viejo-a", expiraSql: "datetime('now','-1 hour')");
        var authB = InsertAuth("SYS-B", token: "viejo-b", expiraSql: "datetime('now','-1 hour')");
        SqliteConnection.ClearAllPools();

        var repo = new SqliteRepository(Cs);
        var handler = new LoginHandler(delayMs: 150);
        var factory = new AuthProviderFactory(
            new HandlerHttpFactory(handler), new ExecutionLogger(repo), repo, new AuthLocks());

        var cfgA = await repo.GetAuthAsync(authA);
        var cfgB = await repo.GetAuthAsync(authB);

        await Task.WhenAll(factory.GetHeadersAsync(cfgA!), factory.GetHeadersAsync(cfgB!));

        // El lock es por AuthID: dos credenciales distintas renuevan a la vez (2 logines).
        Assert.Equal(2, handler.Logins);
        Assert.True(handler.MaxSimultaneos >= 2,
            $"credenciales distintas no debieron serializarse (MaxSimultaneos={handler.MaxSimultaneos})");
    }

    // ── Fakes ─────────────────────────────────────────────────────────────────

    /// <summary>IHttpEngine que cuenta entregas y cuántas hay en vuelo simultáneamente.</summary>
    private sealed class ConteoHttp : IHttpEngine
    {
        private readonly int _delayMs;
        private int _enVuelo;
        private int _total;

        public ConteoHttp(int delayMs) => _delayMs = delayMs;

        public int TotalEnvios => _total;
        public int MaxEnVuelo { get; private set; }

        public async Task<Core.Models.HttpResponse> SendAsync(
            string url, string method, Dictionary<string, string> headers,
            string? body = null, CancellationToken cancellationToken = default)
        {
            var activa = Interlocked.Increment(ref _enVuelo);
            Interlocked.Increment(ref _total);
            if (activa > MaxEnVuelo) MaxEnVuelo = activa;
            try
            {
                await Task.Delay(_delayMs, cancellationToken);
                return new Core.Models.HttpResponse { StatusCode = 200, Body = "{\"ok\":true}" };
            }
            finally
            {
                Interlocked.Decrement(ref _enVuelo);
            }
        }
    }

    /// <summary>Handler que simula el endpoint de login OAuth: demora y devuelve un token nuevo.</summary>
    private sealed class LoginHandler : System.Net.Http.HttpMessageHandler
    {
        private readonly int _delayMs;
        private int _enVuelo;
        private int _logins;
        private int _secuencia;

        public LoginHandler(int delayMs) => _delayMs = delayMs;

        public int Logins => _logins;
        public int MaxSimultaneos { get; private set; }

        protected override async Task<System.Net.Http.HttpResponseMessage> SendAsync(
            System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var activa = Interlocked.Increment(ref _enVuelo);
            Interlocked.Increment(ref _logins);
            if (activa > MaxSimultaneos) MaxSimultaneos = activa;
            try
            {
                await Task.Delay(_delayMs, cancellationToken);
                // Cada login devuelve un token distinto: si alguien renueva dos veces, los headers
                // de las dos corridas ya no coinciden y el test lo ve.
                var token = $"tok-{Interlocked.Increment(ref _secuencia)}";
                return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new System.Net.Http.StringContent(
                        $"{{\"access_token\":\"{token}\",\"expires_in\":3600}}",
                        System.Text.Encoding.UTF8, "application/json")
                };
            }
            finally
            {
                Interlocked.Decrement(ref _enVuelo);
            }
        }
    }

    private sealed class HandlerHttpFactory : System.Net.Http.IHttpClientFactory
    {
        private readonly System.Net.Http.HttpMessageHandler _handler;
        public HandlerHttpFactory(System.Net.Http.HttpMessageHandler handler) => _handler = handler;
        public System.Net.Http.HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }

    /// <summary>Fábrica sin handler especial: no se usa cuando el destino no tiene AuthID.</summary>
    private sealed class PassHttpFactory : System.Net.Http.IHttpClientFactory
    {
        public System.Net.Http.HttpClient CreateClient(string name) => new();
    }
}
