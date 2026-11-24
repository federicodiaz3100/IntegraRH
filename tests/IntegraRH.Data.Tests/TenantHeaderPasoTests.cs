using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging.Abstractions;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;
using IntegraRH.Data.Repositories;
using IntegraRH.Data.Security;
using IntegraRH.Engine.Auth;
using IntegraRH.Engine.Http;
using IntegraRH.Engine.Orchestration;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Header del tenant por paso (Config_InterfaceSteps.TenantHeaderNombre).
///
/// Las pruebas usan IHttpEngine falso que solo registra headers. No hay red ni entrega a
/// destinos. Los payloads son datos ficticios (no legajos), así que no se ejecuta ninguna
/// interfaz real.
/// </summary>
public sealed class TenantHeaderPasoTests : IDisposable
{
    private const int InterfaceID = 1;
    private const long LoteID = 100;
    private const int EpOrigen = 10;
    private const int EpDestino = 20;
    private const string TenantPrueba = "3710";

    private readonly string _dbPath = TestDb.NewTempDbPath();
    private readonly string _cs;
    private readonly SqliteRepository _repo;

    public TenantHeaderPasoTests()
    {
        SqlCipherProvider.Init();
        _cs = new SqliteConnectionStringBuilder { DataSource = _dbPath, Pooling = false }.ToString();
        _repo = new SqliteRepository(_cs);
        using var c = new SqliteConnection(_cs);
        c.Open();
        c.Execute(File.ReadAllText(SchemaPath()));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        TestDb.CleanupDb(_dbPath);
    }

    // ── Resolución (helper compartido) ────────────────────────────────────────

    [Fact]
    public void Resolver_PasoConNombre_GanaSobreLaAutenticacion()
    {
        var auth = AuthCon(("TenantHeader", "X-Tenant-Id"));
        Assert.Equal("X-RAET-Tenant-Id", TenantHeaderResolver.Nombre("X-RAET-Tenant-Id", auth));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Resolver_PasoVacio_CaeEnParametroDeAutenticacion(string? nombrePaso)
    {
        var auth = AuthCon(("TenantHeader", "X-Legado"));
        Assert.Equal("X-Legado", TenantHeaderResolver.Nombre(nombrePaso, auth));
    }

    [Fact]
    public void Resolver_SinPasoNiParametro_UsaXTenantId()
    {
        Assert.Equal("X-Tenant-Id", TenantHeaderResolver.Nombre(null, AuthCon()));
        Assert.Equal("X-Tenant-Id", TenantHeaderResolver.Nombre(null, null));
    }

    // ── Inbound (PaginationEngine) ────────────────────────────────────────────

    [Fact]
    public async Task Inbound_PasoConHeaderPropio_EnviaTenantDelPasoEnEseHeader()
    {
        SembrarInbound(authTenantHeader: null);
        var http = new HttpCaptura();

        await IngerirAsync(http, pasoHeader: "X-RAET-Tenant-Id", tenant: TenantPrueba);

        var headers = Assert.Single(http.Headers);
        Assert.Equal(TenantPrueba, headers["X-RAET-Tenant-Id"]);
        Assert.False(headers.ContainsKey("X-Tenant-Id"));
    }

    [Fact]
    public async Task Inbound_PasoSinHeader_AutenticacionConXTenantId_EnviaXTenantId()
    {
        // Regresión: comportamiento histórico con Config_AuthParams.TenantHeader.
        SembrarInbound(authTenantHeader: "X-Tenant-Id");
        var http = new HttpCaptura();

        await IngerirAsync(http, pasoHeader: null, tenant: TenantPrueba);

        Assert.Equal(TenantPrueba, Assert.Single(http.Headers)["X-Tenant-Id"]);
    }

    [Fact]
    public async Task Inbound_PasoSinHeader_AutenticacionSinParametro_EnviaXTenantId()
    {
        SembrarInbound(authTenantHeader: null);
        var http = new HttpCaptura();

        await IngerirAsync(http, pasoHeader: null, tenant: TenantPrueba);

        Assert.Equal(TenantPrueba, Assert.Single(http.Headers)["X-Tenant-Id"]);
    }

    [Fact]
    public async Task Inbound_TenantNoSeTomaDeAutenticacionNiDeEndpoint()
    {
        // La autenticación y el endpoint tienen valores distintos guardados; el tenant enviado
        // debe ser solo el del paso.
        SembrarInbound(authTenantHeader: "X-Tenant-Id", authExtra: ("Tenant", "9999"),
            endpointHeader: ("X-Empresa", "9999"));
        var http = new HttpCaptura();

        await IngerirAsync(http, pasoHeader: "X-RAET-Tenant-Id", tenant: TenantPrueba);

        var headers = Assert.Single(http.Headers);
        Assert.Equal(TenantPrueba, headers["X-RAET-Tenant-Id"]);
        Assert.False(headers.ContainsKey("X-Tenant-Id"));
        // El 9999 sale solo por el header estático del endpoint (X-Empresa), nunca como tenant.
        Assert.Equal(new[] { "X-Empresa" },
            headers.Where(h => h.Value == "9999").Select(h => h.Key).ToArray());
    }

    // ── Outbound (OutboundDispatcher) ─────────────────────────────────────────

    [Fact]
    public async Task Outbound_PasoConHeaderPropio_EnviaTenantDelPasoEnEseHeader()
    {
        SembrarOutbound(authTenantHeader: null);
        var http = new HttpCaptura();

        var enviados = await DespacharAsync(http, pasoHeader: "X-RAET-Tenant-Id", tenant: TenantPrueba);

        Assert.Equal(1, enviados);
        var headers = Assert.Single(http.Headers);
        Assert.Equal(TenantPrueba, headers["X-RAET-Tenant-Id"]);
        Assert.False(headers.ContainsKey("X-Tenant-Id"));
    }

    [Fact]
    public async Task Outbound_PasoSinHeader_AutenticacionSinParametro_EnviaXTenantId()
    {
        SembrarOutbound(authTenantHeader: null);
        var http = new HttpCaptura();

        var enviados = await DespacharAsync(http, pasoHeader: null, tenant: TenantPrueba);

        Assert.Equal(1, enviados);
        Assert.Equal(TenantPrueba, Assert.Single(http.Headers)["X-Tenant-Id"]);
    }

    // ── Esquema y persistencia del paso ───────────────────────────────────────

    [Fact]
    public void Schema_CanonicoTieneColumnaTenantHeaderNombreEnPasos()
    {
        using var c = new SqliteConnection(_cs);
        c.Open();
        var cuenta = c.ExecuteScalar<int>(
            @"SELECT COUNT(*) FROM pragma_table_info('Config_InterfaceSteps')
               WHERE name = 'TenantHeaderNombre' AND type = 'TEXT' AND ""notnull"" = 0;");
        Assert.Equal(1, cuenta);
    }

    [Fact]
    public async Task Pasos_GuardarYLeer_PreservaHeaderYNormalizaVacioANull()
    {
        using (var c = new SqliteConnection(_cs))
        {
            c.Open();
            c.Execute("INSERT INTO Config_Interfaces (InterfaceID, NombreInterface) VALUES (@id, 'iface-pasos');",
                new { id = InterfaceID });
            c.Execute(@"INSERT INTO Config_Endpoints (EndpointID, SistemaOrigen, NombreEndpoint, URL_Base, RutaEndpoint)
                        VALUES (@ep, 'SYS-PRUEBA', 'ep-pasos', 'http://api.local', '/datos');",
                new { ep = EpOrigen });
        }

        await _repo.SaveInterfaceStepsAsync(InterfaceID, new List<ConfigInterfaceStep>
        {
            new() { OrdenPaso = 1, TipoPasoRaw = "INBOUND_API", EndpointID_Inbound = EpOrigen,
                    TenantId = TenantPrueba, TenantHeaderNombre = " X-RAET-Tenant-Id " },
            new() { OrdenPaso = 2, TipoPasoRaw = "INBOUND_API", EndpointID_Inbound = EpOrigen,
                    TenantId = TenantPrueba, TenantHeaderNombre = "   " },
        });

        var pasos = (await _repo.GetInterfaceAsync(InterfaceID))!.Steps.OrderBy(s => s.OrdenPaso).ToList();
        Assert.Equal("X-RAET-Tenant-Id", pasos[0].TenantHeaderNombre);
        Assert.Null(pasos[1].TenantHeaderNombre);
    }

    // ── Datos de prueba ───────────────────────────────────────────────────────

    private static ConfigAuthentication AuthCon(params (string Nombre, string Valor)[] parametros)
    {
        var auth = new ConfigAuthentication { AuthID = 1, SistemaOrigen = "SYS", TipoAuthRaw = "API_KEY" };
        foreach (var (nombre, valor) in parametros) auth.Params[nombre] = valor;
        return auth;
    }

    private void SembrarInbound(string? authTenantHeader,
        (string Nombre, string Valor)? authExtra = null, (string Nombre, string Valor)? endpointHeader = null)
        => Sembrar(EpOrigen, authTenantHeader, authExtra, endpointHeader);

    private void SembrarOutbound(string? authTenantHeader)
        => Sembrar(EpDestino, authTenantHeader, null, null);

    /// <summary>
    /// Crea auth (API_KEY ficticia), parámetros opcionales y un endpoint con esa auth.
    /// </summary>
    private void Sembrar(int endpointID, string? authTenantHeader,
        (string Nombre, string Valor)? authExtra, (string Nombre, string Valor)? endpointHeader)
    {
        using var c = new SqliteConnection(_cs);
        c.Open();
        c.Execute(@"INSERT OR IGNORE INTO Config_Interfaces (InterfaceID, NombreInterface) VALUES (@id, 'iface-prueba');
                    INSERT OR IGNORE INTO Log_ExecutionBatches (LoteID, InterfaceID, SistemaOrigen, NombreInterface)
                        VALUES (@lote, @id, 'TEST', 'iface-prueba');
                    INSERT INTO Config_Authentication (AuthID, SistemaOrigen, TipoAuth, ApiKey)
                        VALUES (1, 'SYS-PRUEBA', 'API_KEY', 'clave-ficticia');",
            new { id = InterfaceID, lote = LoteID });

        if (authTenantHeader is not null)
            c.Execute("INSERT INTO Config_AuthParams (AuthID, ParamNombre, ParamValor) VALUES (1, 'TenantHeader', @v);",
                new { v = authTenantHeader });
        if (authExtra is { } extra)
            c.Execute("INSERT INTO Config_AuthParams (AuthID, ParamNombre, ParamValor) VALUES (1, @n, @v);",
                new { n = extra.Nombre, v = extra.Valor });

        c.Execute(@"INSERT INTO Config_Endpoints
                        (EndpointID, SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP)
                    VALUES (@ep, 'SYS-PRUEBA', 1, @nombre, 'http://api.local', '/datos', @metodo);",
            new { ep = endpointID, nombre = $"ep-{endpointID}",
                  metodo = endpointID == EpOrigen ? "GET" : "POST" });

        if (endpointHeader is { } eh)
            c.Execute(@"INSERT INTO Config_EndpointHeaders (EndpointID, HeaderNombre, HeaderValor, EsDinamico, EsActivo)
                        VALUES (@ep, @n, @v, 0, 1);",
                new { ep = endpointID, n = eh.Nombre, v = eh.Valor });
    }

    private async Task IngerirAsync(HttpCaptura http, string? pasoHeader, string tenant)
    {
        var logger = new ExecutionLogger(_repo);
        var motor = new PaginationEngine(_repo, logger, http,
            new AuthProviderFactory(new SinRed(), logger, _repo, new AuthLocks()),
            NullLogger<PaginationEngine>.Instance);
        await motor.IngestAsync(new IntegrationContext { LoteID = LoteID, InterfaceID = InterfaceID },
            EpOrigen, tenant, false, tenantHeaderNombre: pasoHeader);
    }

    private async Task<int> DespacharAsync(HttpCaptura http, string? pasoHeader, string tenant)
    {
        await _repo.EnqueueOutboundAsync(LoteID, InterfaceID, EpDestino, "{\"n\":1}");
        var auth = new AuthProviderFactory(new SinRed(), new ExecutionLogger(_repo), _repo, new AuthLocks());
        var dispatcher = new OutboundDispatcher(_repo, http, auth, NullLogger<OutboundDispatcher>.Instance);
        var (_, enviados, _) = await dispatcher.DispatchAsync(
            new IntegrationContext { LoteID = LoteID, InterfaceID = InterfaceID },
            EpDestino, tenant, tenantHeaderNombre: pasoHeader);
        return enviados;
    }

    private static string SchemaPath()
    {
        var atRoot = Path.Combine(AppContext.BaseDirectory, "schema_sqlite.sql");
        return File.Exists(atRoot) ? atRoot
            : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "..", "..", "..", "..", "..", "src", "IntegraRH.Data", "Migrations", "schema_sqlite.sql"));
    }

    /// <summary>IHttpEngine que guarda los headers de cada llamada y responde 200 vacío.</summary>
    private sealed class HttpCaptura : IHttpEngine
    {
        public List<Dictionary<string, string>> Headers { get; } = new();

        public Task<HttpResponse> SendAsync(string url, string method, Dictionary<string, string> headers,
            string? body = null, CancellationToken cancellationToken = default)
        {
            Headers.Add(new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase));
            return Task.FromResult(new HttpResponse { StatusCode = 200, Body = "{\"data\":[]}" });
        }
    }

    /// <summary>
    /// IHttpClientFactory cuyo cliente bloquea cualquier envío: ninguna prueba de este archivo
    /// debe abrir red. (El AuthProviderFactory crea el cliente aunque la auth no lo use.)
    /// </summary>
    private sealed class SinRed : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new BloqueoRed());

        private sealed class BloqueoRed : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
                throw new InvalidOperationException("No se permite red real en estas pruebas.");
        }
    }
}
