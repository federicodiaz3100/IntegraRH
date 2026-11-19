using Microsoft.Data.Sqlite;
using IntegraRH.Data.Repositories;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Verifica GetTenantsInaccesiblesEnUsoAsync: lista los tenants inactivos (EsActivo=0) que
/// todavía están referenciados por un paso de una interfaz ACTIVA, cruzando por código y
/// acotando al mismo Auth vía el endpoint del paso (Config_Endpoints.AuthID).
/// </summary>
public sealed class TenantsEnRiesgoTests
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
        SqliteConnection conn, int interfaceID, int orden, string tenantId,
        int? endpointInbound = null, int? endpointOutbound = null) =>
        TestDb.Exec(conn,
            "INSERT INTO Config_InterfaceSteps " +
            "(InterfaceID, OrdenPaso, TipoPaso, EndpointID_Inbound, EndpointID_Outbound, TenantId) " +
            "VALUES ($i, $o, 'INBOUND_API', $in, $out, $t);",
            ("$i", interfaceID), ("$o", orden),
            ("$in", (object?)endpointInbound ?? DBNull.Value),
            ("$out", (object?)endpointOutbound ?? DBNull.Value),
            ("$t", tenantId));

    [Fact]
    public async Task TenantInactivo_ConInterfaceActiva_Aparece()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("Visma_SE", "OAUTH_CLIENT_CRED", (string?)null, true) });
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                TestDb.InsertTenant(conn, authID: 1, tenantCode: "T-100", nombreTenant: "Tenant 100", esActivo: false);
                InsertEndpoint(conn, authID: 1, nombre: "ep-visma");       // EndpointID=1
                InsertInterface(conn, "Iface-Activa", esActivo: true);     // InterfaceID=1
                InsertStep(conn, interfaceID: 1, orden: 1, tenantId: "T-100", endpointInbound: 1);
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            var result = await repo.GetTenantsInaccesiblesEnUsoAsync();

            var row = Assert.Single(result);
            Assert.Equal("Visma_SE", row.SistemaOrigen);
            Assert.Equal("T-100", row.TenantCode);
            Assert.Equal("Tenant 100", row.NombreTenant);
            Assert.Equal("Iface-Activa", row.NombreInterface);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task TenantInactivo_ConInterfaceInactiva_NoAparece()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("Visma_SE", "OAUTH_CLIENT_CRED", (string?)null, true) });
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                TestDb.InsertTenant(conn, 1, "T-100", esActivo: false);
                InsertEndpoint(conn, 1, "ep-visma");                       // EndpointID=1
                InsertInterface(conn, "Iface-Inactiva", esActivo: false);  // InterfaceID=1
                InsertStep(conn, 1, 1, "T-100", endpointInbound: 1);
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            var result = await repo.GetTenantsInaccesiblesEnUsoAsync();

            Assert.Empty(result);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task TenantActivo_NoAparece()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("Visma_SE", "OAUTH_CLIENT_CRED", (string?)null, true) });
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                TestDb.InsertTenant(conn, 1, "T-100", esActivo: true);     // activo -> excluido
                InsertEndpoint(conn, 1, "ep-visma");                       // EndpointID=1
                InsertInterface(conn, "Iface-Activa", esActivo: true);     // InterfaceID=1
                InsertStep(conn, 1, 1, "T-100", endpointInbound: 1);
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            var result = await repo.GetTenantsInaccesiblesEnUsoAsync();

            Assert.Empty(result);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task MismoTenantCode_BajoDistintosAuth_NoCruza()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, new[]
            {
                ("Visma_SE", "OAUTH_CLIENT_CRED", (string?)null, true),   // AuthID=1
                ("Visma_NO", "OAUTH_CLIENT_CRED", (string?)null, true),   // AuthID=2
            });
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                // Mismo código bajo dos auths: inactivo en Auth 1, activo en Auth 2.
                TestDb.InsertTenant(conn, authID: 1, tenantCode: "T-DUP", esActivo: false);
                TestDb.InsertTenant(conn, authID: 2, tenantCode: "T-DUP", esActivo: true);
                // El endpoint usado por el paso pertenece al Auth 2 (donde el tenant está activo).
                InsertEndpoint(conn, authID: 2, nombre: "ep-auth2");       // EndpointID=1
                InsertInterface(conn, "Iface-Activa", esActivo: true);     // InterfaceID=1
                InsertStep(conn, 1, 1, "T-DUP", endpointInbound: 1);
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            var result = await repo.GetTenantsInaccesiblesEnUsoAsync();

            // El tenant inactivo (Auth 1) no cruza porque el endpoint del paso es del Auth 2.
            Assert.Empty(result);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task StepPorEndpointOutbound_Matchea()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("Visma_SE", "OAUTH_CLIENT_CRED", (string?)null, true) });
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                TestDb.InsertTenant(conn, 1, "T-100", esActivo: false);
                InsertEndpoint(conn, 1, "ep-visma");                       // EndpointID=1
                InsertInterface(conn, "Iface-Activa", esActivo: true);     // InterfaceID=1
                InsertStep(conn, 1, 1, "T-100", endpointOutbound: 1);      // referencia por OUTBOUND
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            var result = await repo.GetTenantsInaccesiblesEnUsoAsync();

            var row = Assert.Single(result);
            Assert.Equal("T-100", row.TenantCode);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Distinct_DeduplicaCombinaciones()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("Visma_SE", "OAUTH_CLIENT_CRED", (string?)null, true) });
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                TestDb.InsertTenant(conn, 1, "T-100", nombreTenant: "Tenant 100", esActivo: false);
                // Dos endpoints distintos del mismo Auth que apuntan al mismo tenant/interfaz
                // producirían filas repetidas sin DISTINCT.
                InsertEndpoint(conn, 1, "ep-a");                           // EndpointID=1
                InsertEndpoint(conn, 1, "ep-b");                           // EndpointID=2
                InsertInterface(conn, "Iface-Activa", esActivo: true);     // InterfaceID=1
                InsertStep(conn, 1, 1, "T-100", endpointInbound: 1);
                InsertStep(conn, 1, 2, "T-100", endpointInbound: 2);
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            var result = await repo.GetTenantsInaccesiblesEnUsoAsync();

            // Misma combinación (Sistema, Tenant, Interfaz) -> una sola fila gracias a DISTINCT.
            var row = Assert.Single(result);
            Assert.Equal("T-100", row.TenantCode);
            Assert.Equal("Iface-Activa", row.NombreInterface);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }
}
