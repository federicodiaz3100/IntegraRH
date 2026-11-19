using Microsoft.Data.Sqlite;
using IntegraRH.Data.Repositories;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Verifica GetEndpointIdsSyncTenantsAsync: devuelve los EndpointID usados como inbound
/// (EndpointID_Inbound) por al menos un paso SYNC_TENANTS. La clasificación es derivada del
/// uso (no hay columna de tipo en Config_Endpoints); la regla es inbound-only y deduplica.
/// </summary>
public sealed class EndpointsSyncTenantsTests
{
    private static string PlainConnString(string dbPath) =>
        new SqliteConnectionStringBuilder
        {
            DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString();

    private static void InsertEndpoint(SqliteConnection conn, int authID, string nombre) =>
        TestDb.Exec(conn,
            "INSERT INTO Config_Endpoints (SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint) " +
            "VALUES ($s, $a, $n, 'http://x', '/y');",
            ("$s", "SYS"), ("$a", authID), ("$n", nombre));

    private static void InsertInterface(SqliteConnection conn, string nombre, bool esActivo) =>
        TestDb.Exec(conn,
            "INSERT INTO Config_Interfaces (NombreInterface, EsActivo) VALUES ($n, $e);",
            ("$n", nombre), ("$e", esActivo ? 1 : 0));

    private static void InsertStep(
        SqliteConnection conn, int interfaceID, int orden, string tipoPaso,
        int? endpointInbound = null, int? endpointOutbound = null) =>
        TestDb.Exec(conn,
            "INSERT INTO Config_InterfaceSteps " +
            "(InterfaceID, OrdenPaso, TipoPaso, EndpointID_Inbound, EndpointID_Outbound, TenantId) " +
            "VALUES ($i, $o, $tp, $in, $out, NULL);",
            ("$i", interfaceID), ("$o", orden), ("$tp", tipoPaso),
            ("$in", (object?)endpointInbound ?? DBNull.Value),
            ("$out", (object?)endpointOutbound ?? DBNull.Value));

    [Fact]
    public async Task EndpointInboundDeSyncTenants_EstaEnElSet()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("Visma_SE", "OAUTH_CLIENT_CRED", (string?)null, true) });
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                InsertEndpoint(conn, authID: 1, nombre: "ep-tenants");      // EndpointID=1
                InsertInterface(conn, "Iface-Sync", esActivo: true);        // InterfaceID=1
                InsertStep(conn, interfaceID: 1, orden: 1, tipoPaso: "SYNC_TENANTS", endpointInbound: 1);
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            var result = await repo.GetEndpointIdsSyncTenantsAsync();

            Assert.Contains(1, result);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task EndpointSoloInboundApi_NoEstaEnElSet()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("Visma_SE", "OAUTH_CLIENT_CRED", (string?)null, true) });
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                InsertEndpoint(conn, 1, "ep-datos");                        // EndpointID=1
                InsertInterface(conn, "Iface-Datos", esActivo: true);       // InterfaceID=1
                InsertStep(conn, 1, 1, tipoPaso: "INBOUND_API", endpointInbound: 1);
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            var result = await repo.GetEndpointIdsSyncTenantsAsync();

            Assert.DoesNotContain(1, result);
            Assert.Empty(result);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task SyncTenants_ConInboundNull_NoAporta()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("Visma_SE", "OAUTH_CLIENT_CRED", (string?)null, true) });
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                InsertEndpoint(conn, 1, "ep-tenants");                      // EndpointID=1
                InsertInterface(conn, "Iface-Sync", esActivo: true);        // InterfaceID=1
                InsertStep(conn, 1, 1, tipoPaso: "SYNC_TENANTS", endpointInbound: null);
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            var result = await repo.GetEndpointIdsSyncTenantsAsync();

            Assert.Empty(result);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task DosPasosSyncTenants_MismoEndpoint_Deduplica()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("Visma_SE", "OAUTH_CLIENT_CRED", (string?)null, true) });
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                InsertEndpoint(conn, 1, "ep-tenants");                      // EndpointID=1
                InsertInterface(conn, "Iface-A", esActivo: true);           // InterfaceID=1
                InsertInterface(conn, "Iface-B", esActivo: true);           // InterfaceID=2
                InsertStep(conn, 1, 1, tipoPaso: "SYNC_TENANTS", endpointInbound: 1);
                InsertStep(conn, 2, 1, tipoPaso: "SYNC_TENANTS", endpointInbound: 1);
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            var result = await repo.GetEndpointIdsSyncTenantsAsync();

            Assert.Single(result);
            Assert.Contains(1, result);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task SyncTenants_SoloPorOutbound_NoClasifica()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("Visma_SE", "OAUTH_CLIENT_CRED", (string?)null, true) });
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                InsertEndpoint(conn, 1, "ep-tenants");                      // EndpointID=1
                InsertInterface(conn, "Iface-Sync", esActivo: true);        // InterfaceID=1
                InsertStep(conn, 1, 1, tipoPaso: "SYNC_TENANTS", endpointOutbound: 1);
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            var result = await repo.GetEndpointIdsSyncTenantsAsync();

            Assert.Empty(result);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }
}
