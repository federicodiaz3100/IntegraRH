using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using IntegraRH.Data.Security;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Tests de la primitiva de migración (§2.5 del diseño). Opera siempre sobre bases temporales.
/// </summary>
public sealed class DatabaseEncryptionMigratorTests
{
    private const string Passphrase = "test-migrator-passphrase-32chars!!";

    private static DatabaseEncryptionMigrator NewMigrator() =>
        new(NullLogger<DatabaseEncryptionMigratorTests>.Instance);

    [Fact]
    public void Probe_RutaInexistente_DevuelveNoExiste_YNoCreaArchivo()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            var state = NewMigrator().Probe(dbPath);
            Assert.Equal(DatabaseState.NoExiste, state);
            Assert.False(File.Exists(dbPath), "La sonda ReadOnly NO debe crear un archivo fantasma.");
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public void Probe_PlanaConSchema_DevuelveB()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("SAP_SF_SBX", "BASIC", (string?)"u", true) });
            Assert.Equal(DatabaseState.PlanaConSchema, NewMigrator().Probe(dbPath));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public void Probe_PlanaSinSchema_DevuelveC()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            // Base plana vacía sin las tablas Config_*.
            var csb = new SqliteConnectionStringBuilder
            {
                DataSource = dbPath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false,
            };
            using (var conn = new SqliteConnection(csb.ConnectionString))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "CREATE TABLE Otra (id INTEGER);";
                cmd.ExecuteNonQuery();
            }
            SqliteConnection.ClearAllPools();
            Assert.Equal(DatabaseState.PlanaSinSchema, NewMigrator().Probe(dbPath));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public void Probe_Cifrada_DevuelveD()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("SYS", "BASIC", (string?)null, true) });
            NewMigrator().Migrate(dbPath, Passphrase);
            SqliteConnection.ClearAllPools();
            Assert.Equal(DatabaseState.Cifrada, NewMigrator().Probe(dbPath));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public void Migrate_ConteosPorTablaSePreservan_YDejaBackup()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(
                dbPath,
                new[]
                {
                    ("SAP_SF_SBX", "BASIC", (string?)"sap-user", true),
                    ("GeoVictoria_CL", "OAUTH_CLIENT_CRED", (string?)null, false),
                },
                interfaces: 3,
                endpoints: 5);

            var migrator = NewMigrator();
            var before = migrator.CountRowsPlain(dbPath);

            migrator.Migrate(dbPath, Passphrase);

            Assert.True(File.Exists(dbPath + ".plain.bak"), "Debe conservar el backup .plain.bak.");
            Assert.False(File.Exists(dbPath + ".enc.tmp"), "El .enc.tmp temporal debe desaparecer tras el swap.");

            // Conteos por tabla en la base ya cifrada.
            var keyed = new SqliteConnectionStringBuilder
            {
                DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite, Password = Passphrase, Pooling = false,
            };
            using var conn = new SqliteConnection(keyed.ConnectionString);
            conn.Open();
            Assert.Equal(2L, Count(conn, "Config_Authentication"));
            Assert.Equal(3L, Count(conn, "Config_Interfaces"));
            Assert.Equal(5L, Count(conn, "Config_Endpoints"));
            Assert.Equal(before["Config_Authentication"], Count(conn, "Config_Authentication"));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public void Migrate_RutaConComillaSimple_FuncionaPorParametro()
    {
        // Directorio con comilla simple (o'brien): valida el ATTACH por parámetro (HIGH-2).
        var testRoot = Path.Combine(Path.GetTempPath(), $"integrarh-{Guid.NewGuid():N}");
        var baseDir = Path.Combine(testRoot, "o'brien");
        Directory.CreateDirectory(baseDir);
        var dbPath = Path.Combine(baseDir, "integrarh.db");
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("SAP_SF_SBX", "BASIC", (string?)"u", true) });
            NewMigrator().Migrate(dbPath, Passphrase);

            var keyed = new SqliteConnectionStringBuilder
            {
                DataSource = dbPath, Mode = SqliteOpenMode.ReadOnly, Password = Passphrase, Pooling = false,
            };
            using var conn = new SqliteConnection(keyed.ConnectionString);
            conn.Open();
            Assert.Equal(1L, Count(conn, "Config_Authentication"));
        }
        finally
        {
            TestDb.CleanupDb(dbPath);
            try { Directory.Delete(testRoot, recursive: true); }
            catch { /* best-effort */ }
        }
    }

    [Fact]
    public void Migrate_EndToEnd_ValorDeTextoExacto_Y_Err26SinLlave()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("SAP_SF_SBX", "BASIC", (string?)"sap-user", true) });
            NewMigrator().Migrate(dbPath, Passphrase);

            // (a) Con llave: el valor de texto exacto cruzó el export.
            var keyed = new SqliteConnectionStringBuilder
            {
                DataSource = dbPath, Mode = SqliteOpenMode.ReadOnly, Password = Passphrase, Pooling = false,
            };
            using (var conn = new SqliteConnection(keyed.ConnectionString))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT SistemaOrigen FROM Config_Authentication LIMIT 1;";
                Assert.Equal("SAP_SF_SBX", (string?)cmd.ExecuteScalar());
            }

            // (b) Sin llave: la base cifrada no abre → err 26.
            SqliteConnection.ClearAllPools();
            var noKey = new SqliteConnectionStringBuilder
            {
                DataSource = dbPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false,
            };
            var ex = Assert.Throws<SqliteException>(() =>
            {
                using var conn = new SqliteConnection(noKey.ConnectionString);
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT count(*) FROM sqlite_master;";
                cmd.ExecuteScalar();
            });
            Assert.Equal(26, ex.SqliteErrorCode);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public void Migrate_EstadoNoB_Lanza()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            // No existe archivo → estado A → Migrate debe lanzar.
            Assert.Throws<InvalidOperationException>(() => NewMigrator().Migrate(dbPath, Passphrase));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    private static long Count(SqliteConnection conn, string tabla)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT count(*) FROM {tabla};";
        return (long)cmd.ExecuteScalar()!;
    }
}
