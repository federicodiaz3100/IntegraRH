using Dapper;
using Microsoft.Data.Sqlite;
using IntegraRH.Data.Repositories;
using IntegraRH.Data.Security;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Verif. 3b del diseño (MED-1 + GATE-1). Aplica el schema canónico
/// <c>schema_sqlite.sql</c> a una base <c>integrarh.db</c> plana temporal y afirma que
/// <see cref="SqliteRepository.EnsureSchemaAsync"/> pasa (count de tablas <c>Config_*</c>
/// == 3) sin caer en el estado "schema no inicializado". Incluye un assert documentado del
/// layout de publish (schema en la RAÍZ de la salida, no bajo <c>Migrations\</c>) que corre
/// cuando la salida publicada está disponible; en el output de test el schema ya llega a la
/// raíz vía <c>TargetPath</c>.
/// </summary>
public sealed class SchemaCanonicalTests : IDisposable
{
    private readonly string _dir;
    private readonly string _dbPath;

    public SchemaCanonicalTests()
    {
        SqlCipherProvider.Init();
        _dir = Path.Combine(Path.GetTempPath(), $"integrarh-schema-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
        _dbPath = Path.Combine(_dir, "integrarh.db");
    }

    /// <summary>
    /// Localiza el schema canónico. En la salida de test, <c>TargetPath</c> lo deposita en la
    /// RAÍZ (junto al assembly) con nombre plano. Como fallback (ejecución fuera de bin) se
    /// usa la fuente del proyecto Data.
    /// </summary>
    private static string ResolveSchemaPath()
    {
        var atRoot = Path.Combine(AppContext.BaseDirectory, "schema_sqlite.sql");
        if (File.Exists(atRoot))
            return atRoot;

        // Fallback a la fuente del proyecto Data (solo si no se corre desde bin).
        var source = Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..",
            "src", "IntegraRH.Data", "Migrations", "schema_sqlite.sql");
        return Path.GetFullPath(source);
    }

    [Fact]
    public void SchemaLandsAtOutputRoot_NotUnderMigrations()
    {
        // GATE-1 (layout): el TargetPath aplana la copia a la raíz y no deja duplicado bajo Migrations\.
        var atRoot = Path.Combine(AppContext.BaseDirectory, "schema_sqlite.sql");
        var underMigrations = Path.Combine(AppContext.BaseDirectory, "Migrations", "schema_sqlite.sql");

        Assert.True(File.Exists(atRoot),
            $"Se esperaba schema_sqlite.sql en la raíz de la salida: {atRoot}");
        Assert.False(File.Exists(underMigrations),
            $"No debería existir una copia bajo Migrations\\: {underMigrations}");
    }

    [Fact]
    public async Task EnsureSchemaAsync_OnCanonicalSchema_CreatesConfigTables()
    {
        // Aplicar el schema canónico a una base plana temporal.
        var connectionString = await AplicarSchemaCanonicoAsync();

        // EnsureSchemaAsync no debe lanzar: las 3 tablas Config_* existen.
        var repo = new SqliteRepository(connectionString);
        await repo.EnsureSchemaAsync();

        // Confirmar explícitamente el count de las tablas canónicas.
        using (var conn = new SqliteConnection(connectionString))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type='table' " +
                "AND name IN ('Config_Authentication','Config_Interfaces','Config_Endpoints');";
            var count = Convert.ToInt32(cmd.ExecuteScalar());
            Assert.Equal(3, count);
        }

        // El ensanche automatico de staging (MigrarColumnasStagingAsync via EnsureSchemaAsync)
        // debe dejar la tabla hasta Value001..Value{MaxColumnas}. Se comprueba el borde superior.
        using (var conn = new SqliteConnection(connectionString))
        {
            conn.Open();
            var cols = (await conn.QueryAsync<string>(
                "SELECT name FROM pragma_table_info('Staging_GenericData');")).ToHashSet();
            Assert.Contains(IntegraRH.Core.StagingSchema.Columna(IntegraRH.Core.StagingSchema.MaxColumnas), cols);
        }
    }

    /// <summary>
    /// El schema canónico es el que se copia a la raíz del publish y el que el instructivo del
    /// cliente usa para provisionar la base (<c>sqlite3.exe integrarh.db ".read schema_sqlite.sql"</c>).
    /// Cuenta tablas no alcanza: hay un antecedente de un nombre de columna con un zero-width space
    /// (U+200B) incrustado, que producía una base válida al ojo del test y muerta para las queries
    /// del repositorio. Se exige aquí, sobre la base recién provisionada, que todo nombre de tabla y
    /// de columna sea ASCII y que la ventana horaria exista con el nombre que usan las queries.
    /// </summary>
    [Fact]
    public async Task SchemaCanonico_NombresDeColumna_SoloAsciiYHoraInicioPresente()
    {
        var connectionString = await AplicarSchemaCanonicoAsync();

        using var conn = new SqliteConnection(connectionString);
        conn.Open();

        var nombres = (await conn.QueryAsync<string>(
            @"SELECT m.name || '.' || p.name
                FROM sqlite_master m
                JOIN pragma_table_info(m.name) p
               WHERE m.type = 'table';")).ToList();

        var malos = nombres
            .Where(n => n.Any(c => c > 0x7F))
            .ToList();
        Assert.Empty(malos);

        // La columna de ventana horaria debe llamarse exactamente como la consultan el
        // scheduler y las queries de configuración.
        var deInterfaces = nombres
            .Where(n => n.StartsWith("Config_Interfaces.", StringComparison.Ordinal))
            .Select(n => n.Substring("Config_Interfaces.".Length))
            .ToList();
        Assert.Contains("HoraInicio", deInterfaces);
        Assert.Contains("HoraFinPermitida", deInterfaces);
        // Scratch efímero de parámetros de corrida a demanda ({{param:clave}}).
        Assert.Contains("ParametrosEjecucion", deInterfaces);
    }

    /// <summary>
    /// Una base ya provisionada con el DDL histórico corrupto (columna con U+200B) se repara sola
    /// en el arranque: <see cref="SqliteRepository.EnsureSchemaAsync"/> la renombra a
    /// <c>HoraInicio</c> conservando el dato, en vez de dejar el Engine cayendo en el primer tick.
    /// </summary>
    [Fact]
    public async Task EnsureSchemaAsync_RenombraColumnaConCaracterInvisible()
    {
        var connectionString = CadenaConexion();

        using (var conn = new SqliteConnection(connectionString))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            // Las tablas que EnsureSchemaAsync necesita encontrar (las 3 Config_* canónicas) y
            // sobre las que corre su migración idempotente de columnas.
            cmd.CommandText =
                "CREATE TABLE Config_Authentication (AuthID INTEGER PRIMARY KEY);" +
                "CREATE TABLE Config_Endpoints (EndpointID INTEGER PRIMARY KEY);" +
                "CREATE TABLE Config_InterfaceSteps (StepID INTEGER PRIMARY KEY);" +
                "CREATE TABLE Log_ExecutionBatches (BatchID INTEGER PRIMARY KEY);" +
                "CREATE TABLE Log_ExecutionSteps (StepLogID INTEGER PRIMARY KEY);" +
                "CREATE TABLE Log_PaginacionInbound (PaginaID INTEGER PRIMARY KEY);" +
                "CREATE TABLE Config_Interfaces (InterfaceID INTEGER PRIMARY KEY, " +
                "  NombreInterface TEXT NOT NULL, HoraInicioPerm\u200Bitida TEXT NULL DEFAULT '00:00:00');" +
                "INSERT INTO Config_Interfaces (NombreInterface, HoraInicioPerm\u200Bitida) " +
                "  VALUES ('iface-ventana', '06:00:00');";
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();

        var repo = new SqliteRepository(connectionString);
        await repo.EnsureSchemaAsync();

        using var check = new SqliteConnection(connectionString);
        check.Open();
        var nombres = (await check.QueryAsync<string>(
            "SELECT name FROM pragma_table_info('Config_Interfaces');")).ToList();

        Assert.Contains("HoraInicio", nombres);
        Assert.DoesNotContain("HoraInicioPerm\u200Bitida", nombres);

        // El dato sobrevive al renombrado.
        var valor = await check.ExecuteScalarAsync<string>(
            "SELECT HoraInicio FROM Config_Interfaces WHERE NombreInterface = 'iface-ventana';");
        Assert.Equal("06:00:00", valor);
    }

    /// <summary>Cadena de conexión a la base temporal plana de esta prueba.</summary>
    private string CadenaConexion() => new SqliteConnectionStringBuilder
    {
        DataSource = _dbPath,
        Mode = SqliteOpenMode.ReadWriteCreate,
        Pooling = false,
    }.ToString();

    /// <summary>
    /// Aplica el schema canónico a la base temporal plana y devuelve la cadena de conexión.
    /// </summary>
    private async Task<string> AplicarSchemaCanonicoAsync()
    {
        var schemaSql = await File.ReadAllTextAsync(ResolveSchemaPath());
        var connectionString = CadenaConexion();

        using (var conn = new SqliteConnection(connectionString))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = schemaSql;
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();

        return connectionString;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch { /* best-effort cleanup */ }
    }
}
