using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;

namespace IntegraRH.Data.Security;

/// <summary>
/// Lee, descifra e inyecta el archivo de secrets (formato propio <c>IRSEC1</c>, §2.4 del diseño).
///
/// Formato binario del archivo (todo big/little-endian irrelevante: campos de tamaño fijo):
/// <code>
/// Offset  Campo            Bytes
/// 0       Magic "IRSEC1"   6
/// 6       Versión formato  1   (=1)
/// 7       Salt (PBKDF2)    16
/// 23      Nonce (GCM)      12
/// 39      Tag (GCM)        16
/// 55      Ciphertext       resto
/// </code>
/// Cifrado AES-256-GCM; clave derivada de la passphrase del canal separado con PBKDF2-HMAC-SHA256
/// (200.000 iteraciones, 32 bytes). El plaintext es JSON <c>{ version:1, secrets:{ SistemaOrigen:
/// { Columna: valor, ..., params:{ k:v } } } }</c>.
///
/// Inyección: patrón cargar-sobreescribir-guardar sobre el MISMO objeto (nunca reconstruye, nunca
/// toca EsActivo). Idempotente: commit por sistema vía <see cref="IRepository.SaveAuthAsync"/>.
/// </summary>
public sealed class SecretsInjector
{
    // Constantes del formato IRSEC1.
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("IRSEC1");
    private const byte FormatVersion = 1;
    private const int MagicLen = 6;
    private const int VersionLen = 1;
    private const int SaltLen = 16;
    private const int NonceLen = 12;
    private const int TagLen = 16;
    private const int HeaderLen = MagicLen + VersionLen + SaltLen + NonceLen + TagLen; // 55

    // Validación de tamaño del archivo antes de descifrar (NIT-7).
    private const long MinFileSize = HeaderLen;          // 55 bytes: header + 0 de ciphertext
    private const long MaxFileSize = 1 * 1024 * 1024;    // 1 MB

    private const int Pbkdf2Iterations = 200_000;
    private const int KeyLen = 32; // AES-256

    // Columnas de Config_Authentication que una entrada de secrets puede sobreescribir (claves de
    // primer nivel del JSON por sistema). Mapeo nombre-de-clave → setter del objeto cargado.
    private static readonly Dictionary<string, Action<ConfigAuthentication, string>> ColumnSetters =
        new(StringComparer.Ordinal)
        {
            ["Password"]        = (a, v) => a.Password = v,
            ["ApiSecret"]       = (a, v) => a.ApiSecret = v,
            ["ApiKey"]          = (a, v) => a.ApiKey = v,
            ["Username"]        = (a, v) => a.Username = v,
            ["ClientId"]        = (a, v) => a.ClientId = v,
            ["ClientSecret"]    = (a, v) => a.ApiSecret = v, // alias habitual OAuth → ApiSecret
            ["CompanyId"]       = (a, v) => a.CompanyId = v,
            ["OAuthGrantType"]  = (a, v) => a.OAuthGrantType = v,
            ["AuthURL"]         = (a, v) => a.AuthURL = v,
            ["MetodoHTTP"]      = (a, v) => a.MetodoHTTP = v,
            ["JSON_Path_Token"] = (a, v) => a.JSON_Path_Token = v,
        };

    private const string ParamsKey = "params";

    private readonly IRepository _repo;
    private readonly ILogger _logger;

    public SecretsInjector(IRepository repo, ILogger logger)
    {
        _repo = repo ?? throw new ArgumentNullException(nameof(repo));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Procesa e inyecta el archivo de secrets. En caso de éxito total borra el archivo
    /// (<c>File.Delete</c> lógico) y limpia los buffers sensibles de memoria. NO borra el archivo si
    /// algo falla (permite reintentar). Lanza <see cref="InvalidOperationException"/> /
    /// <see cref="CryptographicException"/> ante condiciones fatales.
    /// </summary>
    public async Task InjectAsync(string secretsFilePath, string passphrase, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(passphrase))
            throw new InvalidOperationException(
                "Existe el archivo de secrets pero INTEGRARH_SECRETS_PASSPHRASE está vacía o ausente.");
        if (passphrase.Length < 12)
            _logger.LogWarning("La passphrase del secrets tiene menos de 12 caracteres; se recomienda una más larga.");

        // Validar tamaño ANTES de leer (NIT-7). No se borra el archivo ante fallo.
        var info = new FileInfo(secretsFilePath);
        if (info.Length < MinFileSize)
            throw new InvalidOperationException(
                $"El archivo de secrets '{secretsFilePath}' está truncado/corrupto ({info.Length} bytes < {MinFileSize}).");
        if (info.Length > MaxFileSize)
            throw new InvalidOperationException(
                $"El archivo de secrets '{secretsFilePath}' excede el máximo permitido ({info.Length} bytes > {MaxFileSize}).");

        var raw = await File.ReadAllBytesAsync(secretsFilePath, ct);

        byte[]? passphraseBytes = null;
        byte[]? plaintext = null;
        try
        {
            passphraseBytes = Encoding.UTF8.GetBytes(passphrase);
            plaintext = Decrypt(raw, passphrase); // CryptographicException si la passphrase es incorrecta
            var json = Encoding.UTF8.GetString(plaintext);

            await InjectJsonAsync(json, ct);

            // Éxito total → borrado lógico del archivo (§2.4 nota MED-4: no es borrado seguro).
            File.Delete(secretsFilePath);
            _logger.LogInformation("Secrets inyectados y archivo '{Path}' borrado (borrado lógico).", secretsFilePath);
        }
        finally
        {
            if (plaintext is not null) CryptographicOperations.ZeroMemory(plaintext);
            if (passphraseBytes is not null) CryptographicOperations.ZeroMemory(passphraseBytes);
        }
    }

    /// <summary>
    /// Descifra el contenido IRSEC1. Expuesto para test de round-trip. Lanza
    /// <see cref="InvalidOperationException"/> si el header es inválido y
    /// <see cref="CryptographicException"/> si la autenticación GCM falla (passphrase incorrecta /
    /// datos manipulados).
    /// </summary>
    public static byte[] Decrypt(byte[] fileBytes, string passphrase)
    {
        if (fileBytes.Length < HeaderLen)
            throw new InvalidOperationException("Archivo de secrets demasiado chico para contener el header IRSEC1.");

        var span = fileBytes.AsSpan();
        if (!span[..MagicLen].SequenceEqual(Magic))
            throw new InvalidOperationException("Magic inválido: el archivo no tiene formato IRSEC1.");

        var version = span[MagicLen];
        if (version != FormatVersion)
            throw new InvalidOperationException($"Versión de formato IRSEC1 no soportada: {version} (se esperaba {FormatVersion}).");

        var salt = span.Slice(MagicLen + VersionLen, SaltLen).ToArray();
        var nonce = span.Slice(MagicLen + VersionLen + SaltLen, NonceLen).ToArray();
        var tag = span.Slice(MagicLen + VersionLen + SaltLen + NonceLen, TagLen).ToArray();
        var cipher = span[HeaderLen..].ToArray();

        byte[]? key = null;
        try
        {
            key = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(passphrase), salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, KeyLen);

            var plaintext = new byte[cipher.Length];
            using var aes = new AesGcm(key, TagLen);
            aes.Decrypt(nonce, cipher, tag, plaintext); // CryptographicException si el tag no valida
            return plaintext;
        }
        finally
        {
            if (key is not null) CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>
    /// Cifra <paramref name="plaintext"/> en formato IRSEC1 con la passphrase dada. Utilidad usada por
    /// la herramienta make-secrets (FEAT-003) y por los tests de round-trip.
    /// </summary>
    public static byte[] Encrypt(byte[] plaintext, string passphrase)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltLen);
        var nonce = RandomNumberGenerator.GetBytes(NonceLen);
        var tag = new byte[TagLen];
        var cipher = new byte[plaintext.Length];

        byte[]? key = null;
        try
        {
            key = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(passphrase), salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, KeyLen);
            using var aes = new AesGcm(key, TagLen);
            aes.Encrypt(nonce, plaintext, cipher, tag);
        }
        finally
        {
            if (key is not null) CryptographicOperations.ZeroMemory(key);
        }

        using var ms = new MemoryStream(HeaderLen + cipher.Length);
        ms.Write(Magic);
        ms.WriteByte(FormatVersion);
        ms.Write(salt);
        ms.Write(nonce);
        ms.Write(tag);
        ms.Write(cipher);
        return ms.ToArray();
    }

    private async Task InjectJsonAsync(string json, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("El plaintext de secrets no es un objeto JSON.");

        if (!root.TryGetProperty("version", out var versionEl) ||
            versionEl.ValueKind != JsonValueKind.Number || versionEl.GetInt32() != 1)
            throw new InvalidOperationException("El JSON de secrets no tiene 'version' == 1.");

        if (!root.TryGetProperty("secrets", out var secretsEl) || secretsEl.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("El JSON de secrets no tiene un objeto 'secrets'.");

        foreach (var sistemaProp in secretsEl.EnumerateObject())
        {
            ct.ThrowIfCancellationRequested();
            var sistema = sistemaProp.Name;

            if (sistemaProp.Value.ValueKind != JsonValueKind.Object)
            {
                _logger.LogWarning("Entrada de secrets '{Sistema}' no es un objeto; omitida.", sistema);
                continue;
            }

            var auth = await _repo.GetAuthBySistemaOrigenAsync(sistema, ct);
            if (auth is null)
            {
                _logger.LogWarning(
                    "El sistema '{Sistema}' del secrets no existe en Config_Authentication; omitido.", sistema);
                continue;
            }

            ApplyOverrides(auth, sistemaProp.Value, sistema);

            // AuthID != 0 → rama UPDATE de SaveAuthAsync (nunca INSERT, nunca choca con el UNIQUE).
            // EsActivo y los campos directos conservan su valor porque se re-escriben tal cual.
            await _repo.SaveAuthAsync(auth, ct);
            _logger.LogInformation("Secrets inyectados en el sistema '{Sistema}'.", sistema);
        }
    }

    /// <summary>
    /// Sobreescribe SOLO las claves presentes del JSON sobre el objeto <paramref name="auth"/> ya
    /// cargado. Nunca reconstruye el objeto ni toca EsActivo. Para 'params', hace merge sobre
    /// auth.Params.
    /// </summary>
    private void ApplyOverrides(ConfigAuthentication auth, JsonElement entry, string sistema)
    {
        foreach (var prop in entry.EnumerateObject())
        {
            if (string.Equals(prop.Name, ParamsKey, StringComparison.Ordinal))
            {
                MergeParams(auth, prop.Value, sistema);
                continue;
            }

            if (!ColumnSetters.TryGetValue(prop.Name, out var setter))
            {
                _logger.LogWarning(
                    "Clave '{Clave}' desconocida en secrets del sistema '{Sistema}'; ignorada.", prop.Name, sistema);
                continue;
            }

            if (prop.Value.ValueKind != JsonValueKind.String)
            {
                _logger.LogWarning(
                    "Valor de '{Clave}' en el sistema '{Sistema}' no es string; omitido.", prop.Name, sistema);
                continue;
            }

            setter(auth, prop.Value.GetString()!);
        }
    }

    private void MergeParams(ConfigAuthentication auth, JsonElement paramsEl, string sistema)
    {
        if (paramsEl.ValueKind != JsonValueKind.Object)
        {
            _logger.LogWarning("'params' del sistema '{Sistema}' no es un objeto; omitido.", sistema);
            return;
        }

        foreach (var p in paramsEl.EnumerateObject())
        {
            if (p.Value.ValueKind != JsonValueKind.String)
            {
                _logger.LogWarning(
                    "Param '{Param}' del sistema '{Sistema}' no es string; omitido.", p.Name, sistema);
                continue;
            }
            auth.Params[p.Name] = p.Value.GetString()!;
        }
    }
}
