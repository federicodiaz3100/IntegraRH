using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using IntegraRH.Data.Repositories;

namespace IntegraRH.Data.Security;

/// <summary>Connection string ya listo (con <c>Password=</c>) para <c>AddIntegraRHData</c>.</summary>
public sealed record BootstrapResult(string ConnectionString);

/// <summary>
/// Opciones del bootstrap. Si no se setean, el default de secrets es
/// <c>INTEGRARH_SECRETS_FILE</c> o <c>baseDirectory\secrets.enc</c>, y la passphrase del secrets sale
/// de <c>INTEGRARH_SECRETS_PASSPHRASE</c>. Útiles para test (inyectar rutas/passphrase sin env vars).
/// </summary>
public sealed record BootstrapOptions(string? SecretsFilePath = null, string? SecretsPassphrase = null);

/// <summary>
/// Componente central y compartido (§2.3 del diseño): resuelve la passphrase (vía
/// <see cref="IPassphraseStore"/>), ejecuta el ORDEN DE ARRANQUE CANÓNICO (§2.3.1) orquestando el
/// <see cref="DatabaseEncryptionMigrator"/> y el <see cref="SecretsInjector"/> de FEAT-002, verifica
/// el cifrado con los DOS gates (§2.6) y devuelve el connection string ya listo (con <c>Password=</c>)
/// para <c>AddIntegraRHData</c>. Es el único lugar con lógica de arranque de la base cifrada; los tres
/// entrypoints (Engine/Web/autoconfig) lo invocan antes de registrar el repositorio.
///
/// Idempotente: en el segundo arranque (ya existe key.dat y la base ya está cifrada) solo abre,
/// verifica gates y procesa secrets si los hubiera. Nunca loguea passphrase ni secrets.
/// </summary>
public sealed class EncryptedDatabaseBootstrapper
{
    private const int SqliteNotADb = 26;   // SQLITE_NOTADB (base cifrada abierta sin llave)

    private const string SecretsFileEnvVar = "INTEGRARH_SECRETS_FILE";
    private const string SecretsPassphraseEnvVar = "INTEGRARH_SECRETS_PASSPHRASE";
    private const string DefaultSecretsFileName = "secrets.enc";

    private readonly string _dbPath;
    private readonly string _baseDirectory;
    private readonly IPassphraseStore _store;
    private readonly ILogger _logger;
    private readonly BootstrapOptions _options;

    public EncryptedDatabaseBootstrapper(
        string dbPath,
        string baseDirectory,
        IPassphraseStore store,
        ILogger logger,
        BootstrapOptions? options = null)
    {
        _dbPath = dbPath ?? throw new ArgumentNullException(nameof(dbPath));
        _baseDirectory = baseDirectory ?? throw new ArgumentNullException(nameof(baseDirectory));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options ?? new BootstrapOptions();
    }

    /// <summary>
    /// Ejecuta el orden de arranque canónico (§2.3.1) y devuelve el connection string cifrado.
    /// Idempotente. Lanza excepción (fatal) ante estados inválidos o fallos de seguridad.
    /// </summary>
    public BootstrapResult Prepare()
    {
        // En no-Windows no hay DPAPI: el producto se distribuye como Windows Service (§2.3).
        // Resolve de DpapiPassphraseStore requiere Windows; acá damos un mensaje claro antes de usarlo.
        if (!OperatingSystem.IsWindows() && _store is DpapiPassphraseStore)
            throw new PlatformNotSupportedException(
                "El cifrado con DPAPI (DpapiPassphraseStore) solo está soportado en Windows. " +
                "IntegraRH se distribuye como Windows Service.");

        // 1. Inicializar el proveedor SQLCipher (idempotente).
        SqlCipherProvider.Init();

        var migrator = new DatabaseEncryptionMigrator(_logger);

        // 2. ¿Existe key.dat? (único marcador de primer arranque, NIT-6).
        string passphrase;
        if (!_store.KeyFileExists)
            passphrase = HandleFirstBoot(migrator);
        else
            passphrase = HandleNormalBoot(migrator);

        var connectionString = BuildConnectionString(passphrase);

        // 3. Verificar cifrado: dos gates (provider + cifrado efectivo).
        VerifyGates(connectionString);

        // 4. Forzar/verificar WAL.
        EnsureWal(connectionString);

        // 5. Procesar secrets si existen, luego borrar.
        ProcessSecrets(connectionString);

        // 6. Devolver el connection string con Password=.
        return new BootstrapResult(connectionString);
    }

    // ── Rama "NO existe key.dat": primer arranque ────────────────────────────────────────────────
    private string HandleFirstBoot(DatabaseEncryptionMigrator migrator)
    {
        // 2a. Sondear estado de la base para decidir A/B/C/D antes de generar la llave.
        var state = migrator.Probe(_dbPath);
        switch (state)
        {
            case DatabaseState.NoExiste:
                throw Fatal(
                    $"No existe la base en '{_dbPath}'. Generála con el schema canónico antes del primer " +
                    "arranque: sqlite3.exe integrarh.db \".read schema_sqlite.sql\".");

            case DatabaseState.PlanaSinSchema:
                throw Fatal(
                    $"La base en '{_dbPath}' está vacía / sin schema. Ejecutá el schema canónico primero: " +
                    "sqlite3.exe integrarh.db \".read schema_sqlite.sql\".");

            case DatabaseState.Cifrada:
                throw Fatal(
                    $"La base en '{_dbPath}' está cifrada pero sin key.dat válido en esta máquina. " +
                    "Restaurá el key.dat correcto o reprovisioná la instalación.");

            case DatabaseState.PlanaConSchema:
                break; // continuar: 2b + 2c

            default:
                throw Fatal($"Estado de base no manejado: {state}.");
        }

        // 2b. Generar passphrase → DPAPI Protect LocalMachine → key.dat.
        var (passphrase, existed) = _store.Resolve();
        if (existed)
            // No debería ocurrir: KeyFileExists era false. Defensa ante una carrera.
            _logger.LogWarning("El key.dat apareció entre la comprobación y la resolución; se usa el existente.");

        // 2c. Migrar: cifrar la base plana (estado B) con sqlcipher_export. Deja .plain.bak.
        _logger.LogInformation("Migrando la base plana a SQLCipher (primer arranque).");
        migrator.Migrate(_dbPath, passphrase);

        return passphrase;
    }

    // ── Rama "SÍ existe key.dat": arranque normal ────────────────────────────────────────────────
    private string HandleNormalBoot(DatabaseEncryptionMigrator migrator)
    {
        // 2d. Resolver passphrase (DPAPI Unprotect).
        var (passphrase, _) = _store.Resolve();

        // 2e. Abrir con Password=. Si abre OK, seguir. Si falla con err 26, sondear para distinguir
        //     B (plana restaurada) de D (key.dat no corresponde) con mensajes accionables distintos.
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = SqliteOpenMode.ReadWrite,
            Password = passphrase,
            Pooling = false,
        };

        try
        {
            using var conn = new SqliteConnection(csb.ConnectionString);
            conn.Open();
            // Forzar lectura de la página 1 (donde SQLCipher valida la llave).
            conn.ExecuteScalar<long>("SELECT count(*) FROM sqlite_master;");
            return passphrase;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == SqliteNotADb)
        {
            // No asumir "passphrase incorrecta": sondear el estado real sin llave.
            var state = migrator.Probe(_dbPath);
            throw state switch
            {
                DatabaseState.PlanaConSchema => Fatal(
                    $"Se restauró una base en TEXTO PLANO sobre una instalación cifrada en '{_dbPath}'. " +
                    "Restaurá el .db cifrado correcto o reprovisioná la instalación.", ex),
                DatabaseState.Cifrada => Fatal(
                    $"La passphrase de key.dat no abre la base cifrada en '{_dbPath}' " +
                    "(key.dat de otra instalación o corrupto).", ex),
                DatabaseState.NoExiste => Fatal(
                    $"No existe la base en '{_dbPath}'. Generála con el schema canónico: " +
                    "sqlite3.exe integrarh.db \".read schema_sqlite.sql\".", ex),
                DatabaseState.PlanaSinSchema => Fatal(
                    $"La base en '{_dbPath}' está vacía / sin schema. Ejecutá el schema canónico: " +
                    "sqlite3.exe integrarh.db \".read schema_sqlite.sql\".", ex),
                _ => Fatal($"Estado de base no manejado tras err 26: {state}.", ex),
            };
        }
    }

    // ── Gates de verificación (§2.6) ─────────────────────────────────────────────────────────────
    private void VerifyGates(string connectionString)
    {
        // (1) Gate de PROVIDER: cipher_version no vacío (el binario es SQLCipher, no e_sqlite3).
        using (var conn = new SqliteConnection(connectionString))
        {
            conn.Open();
            var cipher = conn.QueryFirstOrDefault<string>("PRAGMA cipher_version;");
            if (string.IsNullOrWhiteSpace(cipher))
                throw Fatal(
                    "El provider activo NO es SQLCipher (cipher_version vacío). " +
                    "Revisá que bundle_e_sqlcipher esté referenciado y Batteries_V2.Init() se haya llamado.");
            _logger.LogInformation("Provider SQLCipher activo (cipher_version={Cipher}).", cipher);
        }

        // (2) Gate de CIFRADO EFECTIVO (prueba negativa): abrir SIN Password= debe fallar con err 26.
        SqliteConnection.ClearAllPools();
        var noKeyCsb = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        };
        try
        {
            using var probe = new SqliteConnection(noKeyCsb.ConnectionString);
            probe.Open();
            probe.ExecuteScalar<long>("SELECT count(*) FROM sqlite_master;"); // fuerza lectura de la página 1
            throw Fatal("La base abrió SIN passphrase: NO quedó cifrada (fallo de seguridad). Abortar.");
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == SqliteNotADb)
        {
            _logger.LogDebug("Cifrado verificado (abrir sin llave da err 26).");
        }
    }

    // ── WAL (§2.2) ───────────────────────────────────────────────────────────────────────────────
    private void EnsureWal(string connectionString)
    {
        using var conn = new SqliteConnection(connectionString);
        conn.Open();
        var mode = conn.QueryFirstOrDefault<string>("PRAGMA journal_mode=WAL;");
        if (!string.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase))
            _logger.LogWarning(
                "journal_mode quedó en '{Mode}' en vez de 'wal'; la concurrencia Engine/Web puede degradarse.", mode);
    }

    // ── Secrets (§2.4) ───────────────────────────────────────────────────────────────────────────
    private void ProcessSecrets(string connectionString)
    {
        var secretsPath = ResolveSecretsPath();
        if (!File.Exists(secretsPath))
        {
            _logger.LogDebug("No hay archivo de secrets ('{Path}'); arranque normal sin inyección.", secretsPath);
            return;
        }

        var passphrase = _options.SecretsPassphrase
            ?? Environment.GetEnvironmentVariable(SecretsPassphraseEnvVar);
        if (string.IsNullOrWhiteSpace(passphrase))
            throw Fatal(
                $"Existe el archivo de secrets '{secretsPath}' pero {SecretsPassphraseEnvVar} está vacía o ausente.");

        _logger.LogInformation("Procesando archivo de secrets de provisión.");

        // El injector usa un SqliteRepository temporal con el MISMO connection string cifrado.
        var repo = new SqliteRepository(connectionString);
        var injector = new SecretsInjector(repo, _logger);

        // El injector valida tamaño/formato, descifra, inyecta (idempotente) y borra en éxito total.
        injector.InjectAsync(secretsPath, passphrase).GetAwaiter().GetResult();
    }

    private string ResolveSecretsPath()
    {
        if (!string.IsNullOrWhiteSpace(_options.SecretsFilePath))
            return _options.SecretsFilePath;

        var env = Environment.GetEnvironmentVariable(SecretsFileEnvVar);
        if (!string.IsNullOrWhiteSpace(env))
            return env;

        return Path.Combine(_baseDirectory, DefaultSecretsFileName);
    }

    private string BuildConnectionString(string passphrase)
    {
        // Cache=Shared se elimina a propósito (§2.2): con SQLCipher está desaconsejado y la
        // coordinación Engine/Web la da WAL, no el shared cache (procesos distintos). Pooling=true
        // reutiliza conexiones ya "keyed" (no re-derivar la llave por KDF en cada CreateConnection).
        return new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Password = passphrase,
            Pooling = true,
        }.ConnectionString;
    }

    private InvalidOperationException Fatal(string message, Exception? inner = null)
    {
        _logger.LogCritical("Bootstrap de base cifrada: {Message}", message);
        return inner is null
            ? new InvalidOperationException(message)
            : new InvalidOperationException(message, inner);
    }
}
