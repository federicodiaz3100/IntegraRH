using Microsoft.Data.Sqlite;
using IntegraRH.Data.Repositories;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Verifica GetTenantsAsync: lista tenants (activos e inactivos) uniendo con el Auth para
/// traer SistemaOrigen, con filtro opcional por AuthID y orden SistemaOrigen -> TenantCode.
/// </summary>
public sealed class GetTenantsTests
{
    private static string PlainConnString(string dbPath) =>
        new SqliteConnectionStringBuilder
        {
            DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString();

    [Fact]
    public async Task SinFiltro_DevuelveTodosOrdenadosPorSistemaLuegoCodigo()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            // Dos sistemas; "Alfa" ordena antes que "Visma". Insertamos desordenado a propósito.
            TestDb.CreatePlain(dbPath, new[]
            {
                ("Visma", "OAUTH_CLIENT_CRED", (string?)null, true), // AuthID=1
                ("Alfa",  "OAUTH_CLIENT_CRED", (string?)null, true), // AuthID=2
            });
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                TestDb.InsertTenant(conn, 1, "300");
                TestDb.InsertTenant(conn, 1, "100");
                TestDb.InsertTenant(conn, 2, "200");
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);

            var rows = await repo.GetTenantsAsync();

            Assert.Equal(3, rows.Count);
            // Orden esperado: Alfa/200, luego Visma/100, Visma/300.
            Assert.Equal(("Alfa", "200"), (rows[0].SistemaOrigen, rows[0].TenantCode));
            Assert.Equal(("Visma", "100"), (rows[1].SistemaOrigen, rows[1].TenantCode));
            Assert.Equal(("Visma", "300"), (rows[2].SistemaOrigen, rows[2].TenantCode));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task ConFiltroAuthID_RestringeLasFilas()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, new[]
            {
                ("Visma", "OAUTH_CLIENT_CRED", (string?)null, true), // AuthID=1
                ("Alfa",  "OAUTH_CLIENT_CRED", (string?)null, true), // AuthID=2
            });
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                TestDb.InsertTenant(conn, 1, "100");
                TestDb.InsertTenant(conn, 1, "200");
                TestDb.InsertTenant(conn, 2, "900");
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);

            var rows = await repo.GetTenantsAsync(authID: 1);

            Assert.Equal(2, rows.Count);
            Assert.All(rows, r => Assert.Equal(1, r.AuthID));
            Assert.All(rows, r => Assert.Equal("Visma", r.SistemaOrigen));
            Assert.Equal(new[] { "100", "200" }, rows.Select(r => r.TenantCode).ToArray());
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task IncluyeTenantsInactivos()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("Visma", "OAUTH_CLIENT_CRED", (string?)null, true) });
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                TestDb.InsertTenant(conn, 1, "100", esActivo: true);
                TestDb.InsertTenant(conn, 1, "200", esActivo: false);
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);

            var rows = await repo.GetTenantsAsync();

            Assert.Equal(2, rows.Count);
            Assert.Contains(rows, r => r.TenantCode == "200" && !r.EsActivo);
            Assert.Contains(rows, r => r.TenantCode == "100" && r.EsActivo);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task MapeaEsActivoYFechaSincronizacion()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("Visma", "OAUTH_CLIENT_CRED", (string?)null, true) });
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                TestDb.InsertTenant(conn, 1, "100", nombreTenant: "Cliente A", esActivo: true);
                TestDb.InsertTenant(conn, 1, "200", esActivo: false);
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);

            var rows = await repo.GetTenantsAsync();

            var activo = Assert.Single(rows, r => r.TenantCode == "100");
            Assert.True(activo.EsActivo);               // INTEGER 1 -> true
            Assert.Equal("Cliente A", activo.NombreTenant);
            Assert.NotNull(activo.FechaSincronizacion); // TEXT ISO8601 -> DateTime?
            Assert.IsType<DateTime>(activo.FechaSincronizacion!.Value);

            var inactivo = Assert.Single(rows, r => r.TenantCode == "200");
            Assert.False(inactivo.EsActivo);            // INTEGER 0 -> false
        }
        finally { TestDb.CleanupDb(dbPath); }
    }
}
