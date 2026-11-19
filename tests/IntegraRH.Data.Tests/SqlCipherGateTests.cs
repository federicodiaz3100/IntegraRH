using Microsoft.Data.Sqlite;
using IntegraRH.Data.Security;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// GATE del Bloque 1 (verif. 5 y 6 del diseño, corrección HIGH-1).
/// Materializa como test ejecutable el supuesto más crítico del diseño: que
/// <c>Password=</c> es reconocido por el provider SQLCipher y re-aplica la llave en
/// conexiones reusadas del pool (<c>Pooling=true</c>), que una reapertura sin llave
/// falla con err 26, que <c>PRAGMA cipher_version</c> no está vacío (gate de provider)
/// y que <c>journal_mode</c> queda en <c>wal</c>. Opera siempre sobre una base temporal.
/// </summary>
public sealed class SqlCipherGateTests : IDisposable
{
    private const string Passphrase = "test-passphrase-sqlcipher-gate";
    private readonly string _dbPath;

    public SqlCipherGateTests()
    {
        // Inicialización explícita del provider nativo SQLCipher (idempotente).
        SqlCipherProvider.Init();
        _dbPath = Path.Combine(Path.GetTempPath(), $"integrarh-gate-{Guid.NewGuid():N}.db");
    }

    [Fact]
    public void PasswordPooling_CipherEffective_WalActive()
    {
        var keyedCsb = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Password = Passphrase,
            Pooling = true,
        };
        var keyedConnectionString = keyedCsb.ToString();

        // (a) Crear la base cifrada con Password= y escribir una fila.
        using (var conn = new SqliteConnection(keyedConnectionString))
        {
            conn.Open();

            // Gate de PROVIDER: cipher_version no vacío (distingue SQLCipher de e_sqlite3).
            var cipherVersion = ExecuteScalarString(conn, "PRAGMA cipher_version;");
            Assert.False(string.IsNullOrWhiteSpace(cipherVersion),
                "PRAGMA cipher_version vacío: el provider activo no es SQLCipher.");

            // WAL sobre base cifrada (verif. 6).
            var journalMode = ExecuteScalarString(conn, "PRAGMA journal_mode=WAL;");
            Assert.Equal("wal", journalMode, ignoreCase: true);

            Execute(conn, "CREATE TABLE t (id INTEGER PRIMARY KEY, valor TEXT NOT NULL);");
            Execute(conn, "INSERT INTO t (id, valor) VALUES (1, 'cifrado-ok');");
        }

        // (b) Segunda conexión del MISMO pool: debe leer la fila (la llave se re-aplica
        //     en conexiones reusadas del pool).
        using (var conn = new SqliteConnection(keyedConnectionString))
        {
            conn.Open();
            var valor = ExecuteScalarString(conn, "SELECT valor FROM t WHERE id = 1;");
            Assert.Equal("cifrado-ok", valor);
        }

        // Vaciar el pool para forzar que la reapertura sin Password= toque realmente el
        // archivo (no una conexión keyed reusada).
        SqliteConnection.ClearAllPools();

        // (c) Reabrir SIN Password= (Pooling=false): la base está cifrada, debe fallar
        //     con SqliteErrorCode == 26 (gate de cifrado efectivo, prueba negativa).
        var plainCsb = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
        };

        var ex = Assert.Throws<SqliteException>(() =>
        {
            using var conn = new SqliteConnection(plainCsb.ToString());
            conn.Open();
            // Forzar lectura de la página 1 (header) para que SQLCipher valide la llave.
            Execute(conn, "SELECT count(*) FROM sqlite_master;");
        });
        Assert.Equal(26, ex.SqliteErrorCode);
    }

    private static void Execute(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static string? ExecuteScalarString(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar() as string;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        TryDelete(_dbPath);
        TryDelete(_dbPath + "-wal");
        TryDelete(_dbPath + "-shm");
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { /* best-effort cleanup de archivos temporales */ }
    }
}
