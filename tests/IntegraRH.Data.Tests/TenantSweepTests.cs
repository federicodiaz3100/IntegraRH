using Microsoft.Data.Sqlite;
using IntegraRH.Data.Repositories;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Verifica el reverse-sweep de SYNC_TENANTS: DesactivarTenantsAusentesAsync marca
/// EsActivo=0 los tenants de un Auth que no llegaron en la última corrida.
/// </summary>
public sealed class TenantSweepTests
{
    private static string PlainConnString(string dbPath) =>
        new SqliteConnectionStringBuilder
        {
            DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString();

    /// <summary>Devuelve EsActivo (true/false) de un tenant por (AuthID, TenantCode).</summary>
    private static bool EsActivo(string cs, int authID, string tenantCode)
    {
        using var conn = new SqliteConnection(cs);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "SELECT EsActivo FROM Config_Tenants WHERE AuthID = $a AND TenantCode = $c;";
        cmd.Parameters.AddWithValue("$a", authID);
        cmd.Parameters.AddWithValue("$c", tenantCode);
        return Convert.ToInt64(cmd.ExecuteScalar()) == 1;
    }

    [Fact]
    public async Task SubconjuntoPresente_DesactivaComplemento_YCuentaCoincide()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("Visma", "OAUTH_CLIENT_CRED", (string?)null, true) });
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                TestDb.InsertTenant(conn, 1, "100");
                TestDb.InsertTenant(conn, 1, "200");
                TestDb.InsertTenant(conn, 1, "300");
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);

            // Solo 100 y 200 siguen presentes -> 300 debe quedar inactivo.
            var desactivados = await repo.DesactivarTenantsAusentesAsync(1, new[] { "100", "200" });

            Assert.Equal(1, desactivados);
            Assert.True(EsActivo(cs, 1, "100"));
            Assert.True(EsActivo(cs, 1, "200"));
            Assert.False(EsActivo(cs, 1, "300"));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task ListaVacia_DesactivaTodosLosActivosDelAuth()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("Visma", "OAUTH_CLIENT_CRED", (string?)null, true) });
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                TestDb.InsertTenant(conn, 1, "100");
                TestDb.InsertTenant(conn, 1, "200");
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);

            var desactivados = await repo.DesactivarTenantsAusentesAsync(1, Array.Empty<string>());

            Assert.Equal(2, desactivados);
            Assert.False(EsActivo(cs, 1, "100"));
            Assert.False(EsActivo(cs, 1, "200"));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Idempotente_SegundaCorridaDevuelveCero()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("Visma", "OAUTH_CLIENT_CRED", (string?)null, true) });
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                TestDb.InsertTenant(conn, 1, "100");
                TestDb.InsertTenant(conn, 1, "200");
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);

            var primera = await repo.DesactivarTenantsAusentesAsync(1, new[] { "100" });
            var segunda = await repo.DesactivarTenantsAusentesAsync(1, new[] { "100" });

            Assert.Equal(1, primera);
            Assert.Equal(0, segunda);
            Assert.True(EsActivo(cs, 1, "100"));
            Assert.False(EsActivo(cs, 1, "200"));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task TenantsDeOtroAuth_NoSeTocan()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, new[]
            {
                ("Visma", "OAUTH_CLIENT_CRED", (string?)null, true),
                ("Otro",  "OAUTH_CLIENT_CRED", (string?)null, true),
            });
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                TestDb.InsertTenant(conn, 1, "100");
                TestDb.InsertTenant(conn, 2, "100"); // mismo código, otro Auth
                TestDb.InsertTenant(conn, 2, "200");
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);

            // Barrido con lista vacía sobre AuthID=1: solo afecta al Auth 1.
            var desactivados = await repo.DesactivarTenantsAusentesAsync(1, Array.Empty<string>());

            Assert.Equal(1, desactivados);
            Assert.False(EsActivo(cs, 1, "100"));
            Assert.True(EsActivo(cs, 2, "100"));
            Assert.True(EsActivo(cs, 2, "200"));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task FilasYaInactivas_NoSeReCuentan()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("Visma", "OAUTH_CLIENT_CRED", (string?)null, true) });
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                TestDb.InsertTenant(conn, 1, "100");                      // activo
                TestDb.InsertTenant(conn, 1, "200", esActivo: false);     // ya inactivo
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);

            // Nadie presente: solo el activo (100) se desactiva; el ya inactivo (200) no se cuenta.
            var desactivados = await repo.DesactivarTenantsAusentesAsync(1, Array.Empty<string>());

            Assert.Equal(1, desactivados);
            Assert.False(EsActivo(cs, 1, "100"));
            Assert.False(EsActivo(cs, 1, "200"));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }
}
