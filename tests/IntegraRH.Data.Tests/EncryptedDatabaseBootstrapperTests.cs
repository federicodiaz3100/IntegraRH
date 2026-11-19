using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using IntegraRH.Data.Repositories;
using IntegraRH.Data.Security;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Test end-to-end del <see cref="EncryptedDatabaseBootstrapper"/> con <see cref="FixedPassphraseStore"/>
/// (sin DPAPI, §8 del diseño). Cada test trabaja sobre un directorio temporal propio con una COPIA de
/// una base plana recién generada; nunca toca la base de prueba original.
/// </summary>
public sealed class EncryptedDatabaseBootstrapperTests
{
    private const string Passphrase = "bootstrapper-test-passphrase-32!!";
    private const string SecretsPassphrase = "secrets-passphrase-de-prueba-123";

    static EncryptedDatabaseBootstrapperTests() => SqlCipherProvider.Init();

    /// <summary>Crea un directorio base temporal aislado y devuelve (baseDir, dbPath, markerPath).</summary>
    private static (string baseDir, string dbPath, string marker) NewBaseDir()
    {
        var baseDir = Path.Combine(Path.GetTempPath(), $"integrarh-boot-{Guid.NewGuid():N}");
        Directory.CreateDirectory(baseDir);
        return (baseDir, Path.Combine(baseDir, "integrarh.db"), Path.Combine(baseDir, "key.dat"));
    }

    private static EncryptedDatabaseBootstrapper NewBootstrapper(
        string baseDir, string dbPath, string marker, BootstrapOptions? options = null) =>
        new(dbPath, baseDir, new FixedPassphraseStore(Passphrase, marker),
            NullLogger<EncryptedDatabaseBootstrapperTests>.Instance, options);

    private static void CleanupBaseDir(string baseDir)
    {
        SqliteConnection.ClearAllPools();
        try { if (Directory.Exists(baseDir)) Directory.Delete(baseDir, recursive: true); }
        catch { /* best-effort */ }
    }

    private static long CountWithKey(string dbPath, string table)
    {
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath, Mode = SqliteOpenMode.ReadOnly, Password = Passphrase, Pooling = false,
        };
        using var conn = new SqliteConnection(csb.ConnectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT count(*) FROM {table};";
        return (long)cmd.ExecuteScalar()!;
    }

    [Fact]
    public void PrimerArranque_EstadoB_MigraYPasaGates_DejaBackup()
    {
        var (baseDir, dbPath, marker) = NewBaseDir();
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("SAP_SF_SBX", "BASIC", (string?)"u", true) }, interfaces: 2, endpoints: 3);

            var result = NewBootstrapper(baseDir, dbPath, marker).Prepare();

            // key.dat (marcador) generado.
            Assert.True(File.Exists(marker), "El primer arranque debe generar el key.dat.");
            // backup de la plana conservado.
            Assert.True(File.Exists(dbPath + ".plain.bak"), "Debe dejar el .plain.bak.");

            // El connection string trae Password= y NO Cache=Shared.
            Assert.Contains("Password=", result.ConnectionString);
            Assert.DoesNotContain("Cache=Shared", result.ConnectionString, StringComparison.OrdinalIgnoreCase);

            // La base quedó cifrada: abre con llave, no sin ella.
            Assert.Equal(1L, CountWithKey(dbPath, "Config_Authentication"));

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
        finally { CleanupBaseDir(baseDir); }
    }

    [Fact]
    public void SegundoArranque_ReutilizaKeyDat_SinRegenerar()
    {
        var (baseDir, dbPath, marker) = NewBaseDir();
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("SYS", "BASIC", (string?)null, true) });

            // 1er arranque: migra y genera el key.dat (marcador).
            NewBootstrapper(baseDir, dbPath, marker).Prepare();
            Assert.True(File.Exists(marker), "El primer arranque debe generar el key.dat.");
            Assert.True(File.Exists(dbPath + ".plain.bak"), "El primer arranque deja el backup .plain.bak.");
            // Borrar el backup para probar que el 2do arranque NO vuelve a migrar (no lo regenera).
            File.Delete(dbPath + ".plain.bak");

            SqliteConnection.ClearAllPools();

            // 2do arranque: toma la rama de arranque normal (key.dat existe) y abre la base ya cifrada
            // SIN re-migrar ni regenerar la llave. Que no lance prueba que reutilizó el key.dat (de lo
            // contrario caería en el fatal de estado D "cifrada pero sin key.dat"). No debe recrear el
            // backup .plain.bak (ese solo lo deja la migración del primer arranque).
            var result = NewBootstrapper(baseDir, dbPath, marker).Prepare();

            Assert.False(File.Exists(dbPath + ".plain.bak"), "No debe re-migrar en el 2do arranque.");
            Assert.Equal(1L, CountWithKey(dbPath, "Config_Authentication"));
            Assert.Contains("Password=", result.ConnectionString);
        }
        finally { CleanupBaseDir(baseDir); }
    }

    [Fact]
    public async Task Inyeccion_Secrets_AplicaCredenciales_ConservaCampos_PreservaEsActivo_YBorraArchivo()
    {
        var (baseDir, dbPath, marker) = NewBaseDir();
        var secretsPath = Path.Combine(baseDir, "secrets.enc");
        try
        {
            TestDb.CreatePlain(dbPath, new[]
            {
                ("ACTIVA", "OAUTH_CLIENT_CRED", (string?)"usuario-existente", true),
                ("INACTIVA", "BASIC", (string?)"u2", false),
            });

            var json = """
            {"version":1,"secrets":{
              "ACTIVA":{"Password":"nueva-pass","params":{"RefreshToken":"rt-xyz"}},
              "INACTIVA":{"Password":"p2"}
            }}
            """;
            File.WriteAllBytes(secretsPath, SecretsInjector.Encrypt(Encoding.UTF8.GetBytes(json), SecretsPassphrase));

            var options = new BootstrapOptions(SecretsFilePath: secretsPath, SecretsPassphrase: SecretsPassphrase);
            var result = NewBootstrapper(baseDir, dbPath, marker, options).Prepare();

            // El archivo de secrets se borró tras inyectar.
            Assert.False(File.Exists(secretsPath), "El secrets.enc debe borrarse tras la inyección exitosa.");

            // Verificar la inyección leyendo con el repositorio sobre la base cifrada.
            var repo = new SqliteRepository(result.ConnectionString);
            var activa = await repo.GetAuthBySistemaOrigenAsync("ACTIVA");
            Assert.Equal("nueva-pass", activa!.Password);
            Assert.Equal("usuario-existente", activa.Username);     // campo directo conservado
            Assert.Equal("OAUTH_CLIENT_CRED", activa.TipoAuthRaw);  // conservado
            Assert.True(activa.EsActivo);                           // EsActivo no cambia
            Assert.Equal("rt-xyz", activa.Params["RefreshToken"]);  // param mergeado

            var inactiva = await repo.GetAuthBySistemaOrigenAsync("INACTIVA");
            Assert.Equal("p2", inactiva!.Password);
            Assert.False(inactiva.EsActivo);                        // sigue inactiva
        }
        finally { CleanupBaseDir(baseDir); }
    }

    [Fact]
    public void Inyeccion_SistemaInexistente_WarningSinFallar_YBorraArchivo()
    {
        var (baseDir, dbPath, marker) = NewBaseDir();
        var secretsPath = Path.Combine(baseDir, "secrets.enc");
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("SYS", "BASIC", (string?)"u", true) });
            var json = """{"version":1,"secrets":{"NO_EXISTE":{"Password":"p"}}}""";
            File.WriteAllBytes(secretsPath, SecretsInjector.Encrypt(Encoding.UTF8.GetBytes(json), SecretsPassphrase));

            var options = new BootstrapOptions(SecretsFilePath: secretsPath, SecretsPassphrase: SecretsPassphrase);
            var result = NewBootstrapper(baseDir, dbPath, marker, options).Prepare(); // no lanza

            Assert.False(File.Exists(secretsPath)); // éxito total → se borra
            Assert.Contains("Password=", result.ConnectionString);
        }
        finally { CleanupBaseDir(baseDir); }
    }

    [Fact]
    public void SinSecrets_ArranqueNormal_Idempotente()
    {
        var (baseDir, dbPath, marker) = NewBaseDir();
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("SYS", "BASIC", (string?)"u", true) });

            NewBootstrapper(baseDir, dbPath, marker).Prepare();
            SqliteConnection.ClearAllPools();
            // Segundo arranque sin secrets: no debe fallar ni tocar nada.
            var result = NewBootstrapper(baseDir, dbPath, marker).Prepare();

            Assert.Equal(1L, CountWithKey(dbPath, "Config_Authentication"));
            Assert.Contains("Password=", result.ConnectionString);
        }
        finally { CleanupBaseDir(baseDir); }
    }

    [Fact]
    public void Secrets_PassphraseIncorrecta_Fatal_YArchivoPresente()
    {
        var (baseDir, dbPath, marker) = NewBaseDir();
        var secretsPath = Path.Combine(baseDir, "secrets.enc");
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("SYS", "BASIC", (string?)"u", true) });
            var json = """{"version":1,"secrets":{"SYS":{"Password":"p"}}}""";
            File.WriteAllBytes(secretsPath, SecretsInjector.Encrypt(Encoding.UTF8.GetBytes(json), SecretsPassphrase));

            var options = new BootstrapOptions(SecretsFilePath: secretsPath, SecretsPassphrase: "mala-passphrase");
            Assert.ThrowsAny<Exception>(() => NewBootstrapper(baseDir, dbPath, marker, options).Prepare());

            // El secrets NO se borra ante fallo (permite reintento).
            Assert.True(File.Exists(secretsPath));
        }
        finally { CleanupBaseDir(baseDir); }
    }

    [Fact]
    public void Secrets_SinPassphrase_Fatal_YArchivoPresente()
    {
        var (baseDir, dbPath, marker) = NewBaseDir();
        var secretsPath = Path.Combine(baseDir, "secrets.enc");
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("SYS", "BASIC", (string?)"u", true) });
            var json = """{"version":1,"secrets":{"SYS":{"Password":"p"}}}""";
            File.WriteAllBytes(secretsPath, SecretsInjector.Encrypt(Encoding.UTF8.GetBytes(json), SecretsPassphrase));

            // Sin passphrase de secrets (ni option ni env) → fatal antes de descifrar.
            var options = new BootstrapOptions(SecretsFilePath: secretsPath, SecretsPassphrase: null);
            Assert.Throws<InvalidOperationException>(() => NewBootstrapper(baseDir, dbPath, marker, options).Prepare());
            Assert.True(File.Exists(secretsPath));
        }
        finally { CleanupBaseDir(baseDir); }
    }

    [Fact]
    public void EstadoA_NoExiste_Fatal()
    {
        var (baseDir, dbPath, marker) = NewBaseDir();
        try
        {
            // No se crea la base → estado A.
            var ex = Assert.Throws<InvalidOperationException>(() => NewBootstrapper(baseDir, dbPath, marker).Prepare());
            Assert.Contains("No existe la base", ex.Message);
            Assert.False(File.Exists(marker), "No debe generar key.dat si la base no existe.");
        }
        finally { CleanupBaseDir(baseDir); }
    }

    [Fact]
    public void EstadoC_SinSchema_Fatal()
    {
        var (baseDir, dbPath, marker) = NewBaseDir();
        try
        {
            // Base plana sin las tablas Config_* → estado C.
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

            var ex = Assert.Throws<InvalidOperationException>(() => NewBootstrapper(baseDir, dbPath, marker).Prepare());
            Assert.Contains("sin schema", ex.Message);
            Assert.False(File.Exists(marker));
        }
        finally { CleanupBaseDir(baseDir); }
    }

    [Fact]
    public void EstadoD_CifradaSinKeyDat_Fatal()
    {
        var (baseDir, dbPath, marker) = NewBaseDir();
        try
        {
            // Crear una base plana y cifrarla, luego borrar el key.dat → cifrada sin llave (estado D).
            TestDb.CreatePlain(dbPath, new[] { ("SYS", "BASIC", (string?)null, true) });
            new DatabaseEncryptionMigrator(NullLogger<EncryptedDatabaseBootstrapperTests>.Instance)
                .Migrate(dbPath, Passphrase);
            // No existe marker (nunca se generó): la base está cifrada pero sin key.dat.
            Assert.False(File.Exists(marker));
            SqliteConnection.ClearAllPools();

            var ex = Assert.Throws<InvalidOperationException>(() => NewBootstrapper(baseDir, dbPath, marker).Prepare());
            Assert.Contains("sin key.dat", ex.Message);
        }
        finally { CleanupBaseDir(baseDir); }
    }

    [Fact]
    public void KeyDatExiste_PeroBasePlanaRestaurada_FatalConMensajeAccionable()
    {
        var (baseDir, dbPath, marker) = NewBaseDir();
        try
        {
            // Simular: ya existe key.dat (marker) pero el operador restauró una base en TEXTO PLANO.
            File.WriteAllText(marker, "fixed-test-marker");
            TestDb.CreatePlain(dbPath, new[] { ("SYS", "BASIC", (string?)"u", true) });
            SqliteConnection.ClearAllPools();

            var ex = Assert.Throws<InvalidOperationException>(() => NewBootstrapper(baseDir, dbPath, marker).Prepare());
            Assert.Contains("TEXTO PLANO", ex.Message);
        }
        finally { CleanupBaseDir(baseDir); }
    }

    /// <summary>
    /// Guarda la compatibilidad de <c>tools/make-secrets.ps1</c> con <see cref="SecretsInjector"/>:
    /// reconstruye el formato IRSEC1 con EXACTAMENTE los mismos parámetros que usa el script
    /// (magic "IRSEC1", versión 1, salt 16, nonce 12, tag 16, PBKDF2-HMAC-SHA256 200000, AES-256-GCM,
    /// y el sobre { version:1, secrets:&lt;json-plano&gt; }) y verifica que el injector lo descifra e
    /// inyecta. Si algún parámetro del script derivara del injector, este test lo detecta.
    /// </summary>
    [Fact]
    public async Task MakeSecrets_FormatoIRSEC1_EsCompatibleConInjector()
    {
        // Mismo sobre que arma make-secrets.ps1 a partir del JSON plano {"SYS":{"Password":"..."}}.
        var plainInput = """{"SYS":{"Password":"desde-make-secrets","ApiKey":"ak"}}""";
        var envelope = $$"""{"version":1,"secrets":{{plainInput}}}""";
        var plaintext = Encoding.UTF8.GetBytes(envelope);

        var fileBytes = BuildNfsec1LikeMakeSecrets(plaintext, SecretsPassphrase);

        // (a) Decrypt directo recupera el sobre.
        var dec = SecretsInjector.Decrypt(fileBytes, SecretsPassphrase);
        Assert.Equal(envelope, Encoding.UTF8.GetString(dec));

        // (b) Inyección end-to-end sobre una base plana real.
        var (baseDir, dbPath, marker) = NewBaseDir();
        var secretsPath = Path.Combine(baseDir, "secrets.enc");
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("SYS", "BASIC", (string?)"u", true) });
            File.WriteAllBytes(secretsPath, fileBytes);

            var options = new BootstrapOptions(SecretsFilePath: secretsPath, SecretsPassphrase: SecretsPassphrase);
            var result = NewBootstrapper(baseDir, dbPath, marker, options).Prepare();

            Assert.False(File.Exists(secretsPath));
            var repo = new SqliteRepository(result.ConnectionString);
            var sys = await repo.GetAuthBySistemaOrigenAsync("SYS");
            Assert.Equal("desde-make-secrets", sys!.Password);
            Assert.Equal("ak", sys.ApiKey);
        }
        finally { CleanupBaseDir(baseDir); }
    }

    /// <summary>Réplica en C# del armado IRSEC1 de tools/make-secrets.ps1 (mismos parámetros).</summary>
    private static byte[] BuildNfsec1LikeMakeSecrets(byte[] plaintext, string passphrase)
    {
        var magic = Encoding.ASCII.GetBytes("IRSEC1");
        const byte formatVersion = 1;
        var salt = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
        var nonce = System.Security.Cryptography.RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var cipher = new byte[plaintext.Length];

        var key = System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(passphrase), salt, 200_000,
            System.Security.Cryptography.HashAlgorithmName.SHA256, 32);
        using (var aes = new System.Security.Cryptography.AesGcm(key, 16))
            aes.Encrypt(nonce, plaintext, cipher, tag);

        using var ms = new MemoryStream(55 + cipher.Length);
        ms.Write(magic);
        ms.WriteByte(formatVersion);
        ms.Write(salt);
        ms.Write(nonce);
        ms.Write(tag);
        ms.Write(cipher);
        return ms.ToArray();
    }

    [Fact]
    public void DpapiStore_Construccion_NoGeneraKeyDat()
    {
        var (baseDir, _, marker) = NewBaseDir();
        try
        {
            var store = new DpapiPassphraseStore(baseDir, NullLogger<EncryptedDatabaseBootstrapperTests>.Instance);
            Assert.False(store.KeyFileExists);
            Assert.False(File.Exists(marker));
        }
        finally { CleanupBaseDir(baseDir); }
    }

    [Fact]
    public void Windows_DpapiStore_Resolve_ReutilizaPassphrase()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var (baseDir, _, _) = NewBaseDir();
        try
        {
            var store = new DpapiPassphraseStore(baseDir, NullLogger<EncryptedDatabaseBootstrapperTests>.Instance);
            var primera = store.Resolve();
            var segunda = new DpapiPassphraseStore(baseDir, NullLogger<EncryptedDatabaseBootstrapperTests>.Instance).Resolve();
            Assert.False(primera.Existed);
            Assert.True(segunda.Existed);
            Assert.True(store.KeyFileExists);
            Assert.Equal(32, Convert.FromBase64String(primera.Passphrase).Length);
            Assert.Equal(primera.Passphrase, segunda.Passphrase);
        }
        finally { CleanupBaseDir(baseDir); }
    }

    [Fact]
    public void NoWindows_DpapiStore_LanzaPlatformNotSupported()
    {
        if (OperatingSystem.IsWindows())
            return; // en Windows no aplica; el test cubre el guard en no-Windows.

        var (baseDir, dbPath, _) = NewBaseDir();
        try
        {
            var bootstrapper = new EncryptedDatabaseBootstrapper(
                dbPath, baseDir,
                new DpapiPassphraseStore(baseDir, NullLogger<EncryptedDatabaseBootstrapperTests>.Instance),
                NullLogger<EncryptedDatabaseBootstrapperTests>.Instance);
            Assert.Throws<PlatformNotSupportedException>(() => bootstrapper.Prepare());
        }
        finally { CleanupBaseDir(baseDir); }
    }
}
