using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using IntegraRH.Data.Repositories;
using IntegraRH.Data.Security;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Tests del SecretsInjector (formato IRSEC1 + inyección por patrón cargar-sobreescribir-guardar).
/// Passphrases fijas, sin DPAPI. Bases planas reales temporales.
/// </summary>
public sealed class SecretsInjectorTests
{
    private const string Passphrase = "secrets-passphrase-de-prueba-123";

    private static string PlainConnString(string dbPath) =>
        new SqliteConnectionStringBuilder
        {
            DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString();

    private static byte[] MakeSecrets(string json, string passphrase) =>
        SecretsInjector.Encrypt(Encoding.UTF8.GetBytes(json), passphrase);

    [Fact]
    public void IRSEC1_RoundTrip_RecuperaPlaintext()
    {
        var plano = """{"version":1,"secrets":{"SYS":{"Password":"p"}}}""";
        var enc = MakeSecrets(plano, Passphrase);

        // El header empieza con "IRSEC1" + versión 1.
        Assert.Equal("IRSEC1", Encoding.ASCII.GetString(enc, 0, 6));
        Assert.Equal(1, enc[6]);

        var dec = SecretsInjector.Decrypt(enc, Passphrase);
        Assert.Equal(plano, Encoding.UTF8.GetString(dec));
    }

    [Fact]
    public void Decrypt_PassphraseIncorrecta_LanzaCryptographicException()
    {
        var enc = MakeSecrets("""{"version":1,"secrets":{}}""", Passphrase);
        // AesGcm lanza AuthenticationTagMismatchException, subclase de CryptographicException.
        Assert.ThrowsAny<CryptographicException>(() => SecretsInjector.Decrypt(enc, "passphrase-equivocada"));
    }

    [Fact]
    public void Decrypt_MagicInvalido_Lanza()
    {
        var bytes = new byte[80];
        RandomNumberGenerator.Fill(bytes);
        Assert.Throws<InvalidOperationException>(() => SecretsInjector.Decrypt(bytes, Passphrase));
    }

    [Fact]
    public async Task Inject_VersionDesconocida_Lanza()
    {
        var dbPath = TestDb.NewTempDbPath();
        var secretsPath = dbPath + ".enc";
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("SYS", "BASIC", (string?)"u", true) });
            await File.WriteAllBytesAsync(secretsPath, MakeSecrets("""{"version":2,"secrets":{}}""", Passphrase));

            var injector = new SecretsInjector(new SqliteRepository(PlainConnString(dbPath)), NullLogger<SecretsInjectorTests>.Instance);
            await Assert.ThrowsAsync<InvalidOperationException>(() => injector.InjectAsync(secretsPath, Passphrase));

            Assert.True(File.Exists(secretsPath), "No se borra el archivo si la inyección falla.");
        }
        finally { TestDb.CleanupDb(dbPath); TryDelete(secretsPath); }
    }

    [Fact]
    public async Task Inject_PassphraseIncorrecta_NoBorraArchivo()
    {
        var dbPath = TestDb.NewTempDbPath();
        var secretsPath = dbPath + ".enc";
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("SYS", "BASIC", (string?)"u", true) });
            await File.WriteAllBytesAsync(secretsPath, MakeSecrets("""{"version":1,"secrets":{}}""", Passphrase));

            var injector = new SecretsInjector(new SqliteRepository(PlainConnString(dbPath)), NullLogger<SecretsInjectorTests>.Instance);
            await Assert.ThrowsAnyAsync<CryptographicException>(() => injector.InjectAsync(secretsPath, "mala"));
            Assert.True(File.Exists(secretsPath));
        }
        finally { TestDb.CleanupDb(dbPath); TryDelete(secretsPath); }
    }

    [Fact]
    public async Task Inject_CampoNoString_SeOmite_PeroInyectaElResto()
    {
        var dbPath = TestDb.NewTempDbPath();
        var secretsPath = dbPath + ".enc";
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("SYS", "BASIC", (string?)"u", true) });
            var json = """{"version":1,"secrets":{"SYS":{"Password":123,"ApiKey":"ak-ok"}}}""";
            await File.WriteAllBytesAsync(secretsPath, MakeSecrets(json, Passphrase));

            var repo = new SqliteRepository(PlainConnString(dbPath));
            var injector = new SecretsInjector(repo, NullLogger<SecretsInjectorTests>.Instance);
            await injector.InjectAsync(secretsPath, Passphrase);

            var auth = await repo.GetAuthBySistemaOrigenAsync("SYS");
            Assert.Null(auth!.Password);        // valor no-string omitido
            Assert.Equal("ak-ok", auth.ApiKey); // el resto sí se aplica
            Assert.False(File.Exists(secretsPath));
        }
        finally { TestDb.CleanupDb(dbPath); TryDelete(secretsPath); }
    }

    [Fact]
    public async Task Inject_Merge_ConservaCamposYPreservaEsActivo()
    {
        var dbPath = TestDb.NewTempDbPath();
        var secretsPath = dbPath + ".enc";
        try
        {
            TestDb.CreatePlain(dbPath, new[]
            {
                ("ACTIVA", "OAUTH_CLIENT_CRED", (string?)"usuario-existente", true),
                ("INACTIVA", "BASIC", (string?)"u2", false),
            });

            // Solo trae Password + un param; NO toca Username/TipoAuth/EsActivo.
            var json = """
            {"version":1,"secrets":{
              "ACTIVA":{"Password":"nueva-pass","params":{"RefreshToken":"rt-xyz"}},
              "INACTIVA":{"Password":"p2"}
            }}
            """;
            await File.WriteAllBytesAsync(secretsPath, MakeSecrets(json, Passphrase));

            var repo = new SqliteRepository(PlainConnString(dbPath));
            var injector = new SecretsInjector(repo, NullLogger<SecretsInjectorTests>.Instance);
            await injector.InjectAsync(secretsPath, Passphrase);

            var activa = await repo.GetAuthBySistemaOrigenAsync("ACTIVA");
            Assert.Equal("nueva-pass", activa!.Password);
            Assert.Equal("usuario-existente", activa.Username);       // conservado
            Assert.Equal("OAUTH_CLIENT_CRED", activa.TipoAuthRaw);    // conservado
            Assert.True(activa.EsActivo);                             // 1 -> 1
            Assert.Equal("rt-xyz", activa.Params["RefreshToken"]);    // param mergeado

            var inactiva = await repo.GetAuthBySistemaOrigenAsync("INACTIVA");
            Assert.Equal("p2", inactiva!.Password);
            Assert.False(inactiva.EsActivo);                          // 0 -> 0 preservado
        }
        finally { TestDb.CleanupDb(dbPath); TryDelete(secretsPath); }
    }

    [Fact]
    public async Task Inject_SistemaInexistente_SeOmiteConWarning()
    {
        var dbPath = TestDb.NewTempDbPath();
        var secretsPath = dbPath + ".enc";
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("SYS", "BASIC", (string?)"u", true) });
            var json = """{"version":1,"secrets":{"NO_EXISTE":{"Password":"p"}}}""";
            await File.WriteAllBytesAsync(secretsPath, MakeSecrets(json, Passphrase));

            var injector = new SecretsInjector(new SqliteRepository(PlainConnString(dbPath)), NullLogger<SecretsInjectorTests>.Instance);
            await injector.InjectAsync(secretsPath, Passphrase); // no lanza
            Assert.False(File.Exists(secretsPath));              // éxito total → se borra
        }
        finally { TestDb.CleanupDb(dbPath); TryDelete(secretsPath); }
    }

    [Fact]
    public async Task Inject_PassphraseVacia_Lanza_SinBorrar()
    {
        var dbPath = TestDb.NewTempDbPath();
        var secretsPath = dbPath + ".enc";
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("SYS", "BASIC", (string?)"u", true) });
            await File.WriteAllBytesAsync(secretsPath, MakeSecrets("""{"version":1,"secrets":{}}""", Passphrase));

            var injector = new SecretsInjector(new SqliteRepository(PlainConnString(dbPath)), NullLogger<SecretsInjectorTests>.Instance);
            await Assert.ThrowsAsync<InvalidOperationException>(() => injector.InjectAsync(secretsPath, "   "));
            Assert.True(File.Exists(secretsPath));
        }
        finally { TestDb.CleanupDb(dbPath); TryDelete(secretsPath); }
    }

    [Fact]
    public async Task Inject_ArchivoTruncado_Lanza_SinBorrar()
    {
        var dbPath = TestDb.NewTempDbPath();
        var secretsPath = dbPath + ".enc";
        try
        {
            TestDb.CreatePlain(dbPath, new[] { ("SYS", "BASIC", (string?)"u", true) });
            await File.WriteAllBytesAsync(secretsPath, new byte[10]); // < 55 bytes

            var injector = new SecretsInjector(new SqliteRepository(PlainConnString(dbPath)), NullLogger<SecretsInjectorTests>.Instance);
            await Assert.ThrowsAsync<InvalidOperationException>(() => injector.InjectAsync(secretsPath, Passphrase));
            Assert.True(File.Exists(secretsPath));
        }
        finally { TestDb.CleanupDb(dbPath); TryDelete(secretsPath); }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best-effort */ }
    }
}
