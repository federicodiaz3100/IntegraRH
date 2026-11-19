using Microsoft.Data.Sqlite;
using IntegraRH.Data.Repositories;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Verifica los dos cambios de repositorio del dashboard "separar interfaces de tenants":
///   1) GetTenantHealthPorAuthAsync: salud de tenants agrupada por Auth con el conteo
///      "inactivos en uso" acotado al mismo Auth (misma semántica que la alerta roja).
///   2) GetBatchesAsync(excluirSyncTenants: ...): exclusión condicional de lotes cuyos
///      InterfaceID tienen un paso SYNC_TENANTS, sin alterar el comportamiento por defecto.
/// </summary>
public sealed class TenantHealthTests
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
        string? tenantId = null, int? endpointInbound = null, int? endpointOutbound = null) =>
        TestDb.Exec(conn,
            "INSERT INTO Config_InterfaceSteps " +
            "(InterfaceID, OrdenPaso, TipoPaso, EndpointID_Inbound, EndpointID_Outbound, TenantId) " +
            "VALUES ($i, $o, $tp, $in, $out, $t);",
            ("$i", interfaceID), ("$o", orden), ("$tp", tipoPaso),
            ("$in", (object?)endpointInbound ?? DBNull.Value),
            ("$out", (object?)endpointOutbound ?? DBNull.Value),
            ("$t", (object?)tenantId ?? DBNull.Value));

    private static void InsertBatch(SqliteConnection conn, int? interfaceID, string nombre, string estado) =>
        TestDb.Exec(conn,
            "INSERT INTO Log_ExecutionBatches (InterfaceID, NombreInterface, Estado) " +
            "VALUES ($i, $n, $e);",
            ("$i", (object?)interfaceID ?? DBNull.Value), ("$n", nombre), ("$e", estado));

    // ── GetTenantHealthPorAuthAsync ──────────────────────────────────────────

    [Fact]
    public async Task Health_TodosActivos_Verde()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("Visma_SE", "OAUTH_CLIENT_CRED", (string?)null, true) });
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                TestDb.InsertTenant(conn, 1, "T-1", esActivo: true);
                TestDb.InsertTenant(conn, 1, "T-2", esActivo: true);
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            var result = await repo.GetTenantHealthPorAuthAsync();

            var row = Assert.Single(result);
            Assert.Equal(1, row.AuthID);
            Assert.Equal(2, row.TotalTenants);
            Assert.Equal(2, row.TenantsActivos);
            Assert.Equal(0, row.TenantsInactivos);
            Assert.Equal(0, row.InactivosEnUso);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Health_InactivoSinUso_Amarillo()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("Visma_SE", "OAUTH_CLIENT_CRED", (string?)null, true) });
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                TestDb.InsertTenant(conn, 1, "T-1", esActivo: true);
                TestDb.InsertTenant(conn, 1, "T-2", esActivo: false);   // inactivo pero NO referenciado
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            var result = await repo.GetTenantHealthPorAuthAsync();

            var row = Assert.Single(result);
            Assert.Equal(2, row.TotalTenants);
            Assert.Equal(1, row.TenantsActivos);
            Assert.Equal(1, row.TenantsInactivos);
            Assert.Equal(0, row.InactivosEnUso);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Health_InactivoEnUso_Rojo()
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
                InsertEndpoint(conn, authID: 1, nombre: "ep-visma");        // EndpointID=1
                InsertInterface(conn, "Iface-Activa", esActivo: true);      // InterfaceID=1
                InsertStep(conn, 1, 1, "INBOUND_API", tenantId: "T-100", endpointInbound: 1);
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            var result = await repo.GetTenantHealthPorAuthAsync();

            var row = Assert.Single(result);
            Assert.Equal(1, row.TotalTenants);
            Assert.Equal(0, row.TenantsActivos);
            Assert.Equal(1, row.TenantsInactivos);
            Assert.Equal(1, row.InactivosEnUso);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Health_AuthSinTenants_NoAparece()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, new[]
            {
                ("Visma_SE", "OAUTH_CLIENT_CRED", (string?)null, true),   // AuthID=1 con tenants
                ("Visma_NO", "OAUTH_CLIENT_CRED", (string?)null, true),   // AuthID=2 SIN tenants
            });
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                TestDb.InsertTenant(conn, 1, "T-1", esActivo: true);
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            var result = await repo.GetTenantHealthPorAuthAsync();

            var row = Assert.Single(result);
            Assert.Equal(1, row.AuthID);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Health_MismoTenantCode_BajoDistintosAuth_NoCruza()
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
                // Inactivo en Auth 1; el paso usa un endpoint del Auth 2 -> no cruza para Auth 1.
                TestDb.InsertTenant(conn, authID: 1, tenantCode: "T-DUP", esActivo: false);
                TestDb.InsertTenant(conn, authID: 2, tenantCode: "T-DUP", esActivo: true);
                InsertEndpoint(conn, authID: 2, nombre: "ep-auth2");        // EndpointID=1
                InsertInterface(conn, "Iface-Activa", esActivo: true);      // InterfaceID=1
                InsertStep(conn, 1, 1, "INBOUND_API", tenantId: "T-DUP", endpointInbound: 1);
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            var result = await repo.GetTenantHealthPorAuthAsync();

            var auth1 = Assert.Single(result, r => r.AuthID == 1);
            Assert.Equal(1, auth1.TenantsInactivos);
            Assert.Equal(0, auth1.InactivosEnUso);   // no cruza entre auths
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    // ── GetBatchesAsync (exclusión SYNC_TENANTS) ─────────────────────────────

    [Fact]
    public async Task Batches_ExcluirSync_OcultaLotesDeInterfazSyncTenants()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                InsertInterface(conn, "Iface-Datos", esActivo: true);      // InterfaceID=1
                InsertInterface(conn, "Iface-SyncTenants", esActivo: true);// InterfaceID=2
                InsertStep(conn, 1, 1, "INBOUND_API");
                InsertStep(conn, 2, 1, "SYNC_TENANTS");
                InsertBatch(conn, interfaceID: 1, "Iface-Datos", "COMPLETADO");
                InsertBatch(conn, interfaceID: 2, "Iface-SyncTenants", "COMPLETADO");
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            var result = await repo.GetBatchesAsync(limit: 100, excluirSyncTenants: true);

            var row = Assert.Single(result);
            Assert.Equal(1, row.InterfaceID);
            Assert.Equal("Iface-Datos", row.NombreInterface);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Batches_Default_DevuelveTodosIncluidoSync()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                InsertInterface(conn, "Iface-Datos", esActivo: true);      // InterfaceID=1
                InsertInterface(conn, "Iface-SyncTenants", esActivo: true);// InterfaceID=2
                InsertStep(conn, 1, 1, "INBOUND_API");
                InsertStep(conn, 2, 1, "SYNC_TENANTS");
                InsertBatch(conn, interfaceID: 1, "Iface-Datos", "COMPLETADO");
                InsertBatch(conn, interfaceID: 2, "Iface-SyncTenants", "COMPLETADO");
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            // Default (sin flag) protege Logs.razor / InterfaceDetalle.razor: TODOS los lotes.
            var result = await repo.GetBatchesAsync(limit: 100);

            Assert.Equal(2, result.Count);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Batches_ExcluirSync_LoteConInterfaceIdNull_NoSeExcluye()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                InsertInterface(conn, "Iface-SyncTenants", esActivo: true);// InterfaceID=1
                InsertStep(conn, 1, 1, "SYNC_TENANTS");
                InsertBatch(conn, interfaceID: null, "Lote-Huerfano", "COMPLETADO");
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            var result = await repo.GetBatchesAsync(limit: 100, excluirSyncTenants: true);

            // InterfaceID NULL no pertenece a una interfaz SYNC_TENANTS -> no se excluye.
            var row = Assert.Single(result);
            Assert.Null(row.InterfaceID);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }
}
