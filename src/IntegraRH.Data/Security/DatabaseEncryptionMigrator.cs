using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace IntegraRH.Data.Security;

/// <summary>
/// Estado detectado de un archivo de base de datos candidato a migrar (§2.5 del diseño).
/// </summary>
public enum DatabaseState
{
    /// <summary>A: no existe el archivo (la sonda ReadOnly daría err 14 SQLITE_CANTOPEN).</summary>
    NoExiste,

    /// <summary>B: existe, abre sin llave y tiene las 3 tablas Config_* → plana con datos, se migra.</summary>
    PlanaConSchema,

    /// <summary>C: existe, abre sin llave pero &lt;3 tablas Config_* → vacía/sin schema.</summary>
    PlanaSinSchema,

    /// <summary>D: existe pero no abre sin llave (err 26 SQLITE_NOTADB) → ya cifrada.</summary>
    Cifrada,
}

/// <summary>
/// Primitiva de migración texto-plano → cifrada (§2.5 del diseño técnico v3.2). Independiente del
/// bootstrapper (que la orquesta). Trabaja siempre sobre el <c>dbPath</c> que recibe; el llamador
/// es responsable de pasar una COPIA cuando no quiera tocar la base original.
///
/// Secuencia de <see cref="Migrate"/> (estado B): checkpoint WAL de la plana → backup .plain.bak →
/// sqlcipher_export sobre un .enc.tmp cifrado (ATTACH por parámetro, KEY '') → verificación por
/// conteos por tabla + gate negativo (err 26 sin Password=) → swap atómico. Conserva el .plain.bak.
/// </summary>
public sealed class DatabaseEncryptionMigrator
{
    // Códigos de error nativos de SQLite relevantes para la sonda.
    private const int SqliteCantOpen = 14; // SQLITE_CANTOPEN (archivo inexistente en ReadOnly)
    private const int SqliteNotADb = 26;   // SQLITE_NOTADB (base cifrada abierta sin llave)

    // Las 3 tablas de configuración que distinguen una base con schema (estado B) de una vacía (C).
    private static readonly string[] ConfigTables =
    {
        "Config_Authentication", "Config_Interfaces", "Config_Endpoints",
    };

    private readonly ILogger _logger;

    public DatabaseEncryptionMigrator(ILogger logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        SqlCipherProvider.Init();
    }

    /// <summary>
    /// Clasifica el estado del archivo <paramref name="dbPath"/> con una sonda ReadOnly (NO crea
    /// archivo si no existe). No lanza por los estados esperados; sí propaga errores inesperados.
    /// </summary>
    public DatabaseState Probe(string dbPath)
    {
        if (!File.Exists(dbPath))
            return DatabaseState.NoExiste;

        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        };

        try
        {
            using var conn = new SqliteConnection(csb.ConnectionString);
            conn.Open();

            // Fuerza lectura de la página 1 (donde SQLCipher valida la llave): sin llave, una base
            // cifrada falla aquí con err 26.
            var configCount = conn.ExecuteScalar<long>(
                "SELECT count(*) FROM sqlite_master WHERE type='table' AND name IN " +
                "('Config_Authentication','Config_Interfaces','Config_Endpoints');");

            return configCount == ConfigTables.Length
                ? DatabaseState.PlanaConSchema
                : DatabaseState.PlanaSinSchema;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == SqliteNotADb)
        {
            return DatabaseState.Cifrada;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == SqliteCantOpen)
        {
            // Carrera: el archivo desapareció entre File.Exists y Open, o no se puede abrir.
            return DatabaseState.NoExiste;
        }
    }

    /// <summary>
    /// Cuenta las filas de cada tabla de usuario de una base PLANA abierta sin llave. Usado para
    /// comparar conteos antes/después de la migración. Clave = nombre de tabla.
    /// </summary>
    public IReadOnlyDictionary<string, long> CountRowsPlain(string dbPath)
    {
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        };
        using var conn = new SqliteConnection(csb.ConnectionString);
        conn.Open();
        return CountRows(conn);
    }

    /// <summary>
    /// Migra la base PLANA en <paramref name="dbPath"/> a cifrada con <paramref name="passphrase"/>.
    /// Precondición: el estado debe ser B (plana con schema). El llamador debe haber sondeado antes.
    /// Deja un backup en <c>dbPath + ".plain.bak"</c> (post-checkpoint) que NO se borra.
    /// </summary>
    /// <exception cref="InvalidOperationException">Si el estado no es B o alguna etapa falla.</exception>
    public void Migrate(string dbPath, string passphrase)
    {
        var state = Probe(dbPath);
        if (state != DatabaseState.PlanaConSchema)
            throw new InvalidOperationException(
                $"No se puede migrar: la base en '{dbPath}' está en estado {state}, se esperaba PlanaConSchema (B).");

        var backupPath = dbPath + ".plain.bak";
        var tmpPath = dbPath + ".enc.tmp";

        // Limpieza de un .enc.tmp residual de un intento previo fallido.
        TryDelete(tmpPath);

        // 1. Checkpoint WAL de la plana (ejecutable, ANTES del backup). Consolida los -wal/-shm en el
        //    .db para que el export no copie menos filas de las que ya están confirmadas.
        CheckpointPlana(dbPath);

        // 2. Backup del .db ya consolidado. Fatal si no se puede copiar (no se migra sin backup).
        try
        {
            File.Copy(dbPath, backupPath, overwrite: true);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"No se pudo crear el backup '{backupPath}' de la base plana; se aborta la migración.", ex);
        }

        var expectedCounts = CountRowsPlain(backupPath);

        // 3-4. Abrir el destino cifrado y exportar la plana adjunta vía sqlcipher_export.
        Export(dbPath, tmpPath, passphrase);

        // 5. Verificar el .enc.tmp antes de reemplazar la original.
        VerifyEncrypted(tmpPath, passphrase, expectedCounts);

        // 6. Swap atómico: borrar la plana original, renombrar el .enc.tmp. Conservar el backup.
        SqliteConnection.ClearAllPools();
        File.Delete(dbPath);
        File.Move(tmpPath, dbPath);

        // Sidecars de la plana original ya no aplican (la nueva base genera los suyos cifrados).
        TryDelete(dbPath + "-wal");
        TryDelete(dbPath + "-shm");

        _logger.LogInformation(
            "Migración a SQLCipher completada: base cifrada en '{DbPath}', backup plano en '{Backup}'.",
            dbPath, backupPath);
    }

    /// <summary>
    /// Paso 1 del diseño: conexión dedicada ReadWrite sin Password=, Pooling=false,
    /// <c>PRAGMA wal_checkpoint(TRUNCATE)</c>; fatal si quedó busy; cerrar.
    /// </summary>
    private void CheckpointPlana(string dbPath)
    {
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
        };

        try
        {
            using var conn = new SqliteConnection(csb.ConnectionString);
            conn.Open();
            // wal_checkpoint devuelve una fila (busy, log, checkpointed).
            var row = conn.QueryFirst<(long busy, long log, long checkpointed)>(
                "PRAGMA wal_checkpoint(TRUNCATE);");
            if (row.busy != 0)
                throw new InvalidOperationException(
                    "El checkpoint WAL de la base plana quedó 'busy' (otra conexión tiene lock); " +
                    "no se migra con frames WAL sin consolidar.");
            _logger.LogDebug(
                "Checkpoint WAL de la plana OK (busy={Busy}, log={Log}, checkpointed={Chk}).",
                row.busy, row.log, row.checkpointed);
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"Falló el checkpoint WAL de la base plana '{dbPath}'; se aborta la migración.", ex);
        }
    }

    /// <summary>
    /// Pasos 3-4: abre el destino cifrado (<paramref name="tmpPath"/>) con Password=, adjunta la
    /// plana por PARÁMETRO con <c>KEY ''</c> y vuelca <c>sqlcipher_export('main','plaintext')</c>
    /// (destino cifrada ⇐ origen plana).
    /// </summary>
    private void Export(string plainPath, string tmpPath, string passphrase)
    {
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = tmpPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Password = passphrase,
            Pooling = false,
        };

        using var conn = new SqliteConnection(csb.ConnectionString);
        conn.Open();

        // ATTACH por PARÁMETRO (HIGH-2): la ruta de la plana NO se interpola en el SQL. KEY '' indica
        // que la base adjuntada es texto plano. Contingencia documentada: si algún provider rechazara
        // el parámetro en ATTACH, caer a escapar manualmente duplicando comillas simples
        // (plainPath.Replace("'", "''")) e interpolar el literal escapado. Microsoft.Data.Sqlite +
        // e_sqlcipher aceptan el parámetro, cubierto por el test de ruta con comilla (o'brien).
        conn.Execute("ATTACH DATABASE @plainPath AS plaintext KEY '';", new { plainPath });
        try
        {
            // Dirección fija (v2-MED-3): sqlcipher_export(target='main' cifrada, source='plaintext' plana).
            conn.Execute("SELECT sqlcipher_export('main', 'plaintext');");
        }
        finally
        {
            conn.Execute("DETACH DATABASE plaintext;");
        }
    }

    /// <summary>
    /// Paso 5: verifica el .enc.tmp — abre con Password=, exige 3 tablas Config_*, conteos por tabla
    /// iguales a los esperados (de la plana post-checkpoint) y gate negativo (err 26 sin Password=).
    /// </summary>
    private void VerifyEncrypted(string tmpPath, string passphrase, IReadOnlyDictionary<string, long> expectedCounts)
    {
        var keyedCsb = new SqliteConnectionStringBuilder
        {
            DataSource = tmpPath,
            Mode = SqliteOpenMode.ReadWrite,
            Password = passphrase,
            Pooling = false,
        };

        IReadOnlyDictionary<string, long> actualCounts;
        using (var conn = new SqliteConnection(keyedCsb.ConnectionString))
        {
            conn.Open();

            var configCount = conn.ExecuteScalar<long>(
                "SELECT count(*) FROM sqlite_master WHERE type='table' AND name IN " +
                "('Config_Authentication','Config_Interfaces','Config_Endpoints');");
            if (configCount != ConfigTables.Length)
                throw new InvalidOperationException(
                    $"La base cifrada no contiene las 3 tablas Config_* (count={configCount}); migración inválida.");

            actualCounts = CountRows(conn);
        }

        // Conteos por tabla idénticos a la plana → detecta un export invertido o parcial.
        foreach (var (tabla, esperado) in expectedCounts)
        {
            if (!actualCounts.TryGetValue(tabla, out var real) || real != esperado)
                throw new InvalidOperationException(
                    $"Conteo de filas no coincide tras migrar en '{tabla}': plana={esperado}, " +
                    $"cifrada={(actualCounts.TryGetValue(tabla, out var r) ? r : -1)}.");
        }

        // Gate de cifrado efectivo (§2.6-2): sin Password= la base cifrada NO debe abrir (err 26).
        SqliteConnection.ClearAllPools();
        var noKeyCsb = new SqliteConnectionStringBuilder
        {
            DataSource = tmpPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        };
        try
        {
            using var probe = new SqliteConnection(noKeyCsb.ConnectionString);
            probe.Open();
            probe.ExecuteScalar<long>("SELECT count(*) FROM sqlite_master;");
            throw new InvalidOperationException(
                "La base migrada abrió SIN passphrase: NO quedó cifrada (fallo de seguridad).");
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == SqliteNotADb)
        {
            // Esperado: la base está efectivamente cifrada.
        }
    }

    /// <summary>Conteo de filas de todas las tablas de usuario de la conexión dada.</summary>
    private static IReadOnlyDictionary<string, long> CountRows(SqliteConnection conn)
    {
        var tablas = conn.Query<string>(
            "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name;")
            .ToList();

        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var tabla in tablas)
        {
            // El nombre de tabla viene de sqlite_master (no de entrada externa); se cita con comillas
            // dobles para soportar nombres con caracteres especiales.
            var escaped = tabla.Replace("\"", "\"\"");
            counts[tabla] = conn.ExecuteScalar<long>($"SELECT count(*) FROM \"{escaped}\";");
        }
        return counts;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { /* best-effort */ }
    }
}
