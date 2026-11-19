using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;

namespace IntegraRH.Data.Security;

/// <summary>
/// Implementación real de <see cref="IPassphraseStore"/> para Windows (§2.3 del diseño).
///
/// Genera una passphrase aleatoria de 32 bytes (<c>RandomNumberGenerator.GetBytes(32)</c>) codificada
/// en Base64, la protege con DPAPI en scope <see cref="DataProtectionScope.LocalMachine"/> y guarda
/// el blob crudo (sin encoding adicional) en <c>key.dat</c> dentro de <c>baseDirectory</c>. En
/// arranques posteriores lee el blob y lo desprotege (Unprotect).
///
/// Modelo de amenaza (del doc funcional): DPAPI LocalMachine ata el <c>key.dat</c> a ESTA máquina —
/// copiarlo a otra máquina hace que el Unprotect falle (portabilidad bloqueada)—, pero NO protege
/// contra el administrador de la propia máquina. La passphrase NUNCA se loguea ni se vuelca a
/// excepciones.
/// </summary>
public sealed class DpapiPassphraseStore : IPassphraseStore
{
    private const string KeyFileName = "key.dat";

    // La passphrase son 32 bytes aleatorios en Base64 → 44 chars (incluye padding '='). Se valida que
    // el Unprotect produzca una cadena decodificable a exactamente 32 bytes; un tamaño anómalo es fatal.
    private const int PassphraseRawBytes = 32;

    private readonly string _keyFilePath;
    private readonly ILogger _logger;

    public DpapiPassphraseStore(string baseDirectory, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory))
            throw new ArgumentException("baseDirectory no puede estar vacío.", nameof(baseDirectory));
        _keyFilePath = Path.Combine(baseDirectory, KeyFileName);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public bool KeyFileExists => File.Exists(_keyFilePath);

    [SupportedOSPlatform("windows")]
    public (string Passphrase, bool Existed) Resolve()
    {
        if (File.Exists(_keyFilePath))
            return (ReadExisting(), true);

        return (GenerateAndPersist(), false);
    }

    /// <summary>Lee y desprotege el blob DPAPI de <c>key.dat</c>. Fatal si no descifra en esta máquina.</summary>
    [SupportedOSPlatform("windows")]
    private string ReadExisting()
    {
        byte[] blob;
        try
        {
            blob = File.ReadAllBytes(_keyFilePath);
        }
        catch (Exception ex)
        {
            throw new CryptographicException(
                $"No se pudo leer '{_keyFilePath}'. El archivo key.dat es ilegible o está corrupto.", ex);
        }

        byte[]? passphraseBytes = null;
        try
        {
            passphraseBytes = ProtectedData.Unprotect(blob, optionalEntropy: null, DataProtectionScope.LocalMachine);
            ValidatePassphraseSize(passphraseBytes);
            return Encoding.UTF8.GetString(passphraseBytes);
        }
        catch (CryptographicException ex)
        {
            // No se vuelcan bytes ni la passphrase en el mensaje.
            throw new CryptographicException(
                "El key.dat existe pero no se pudo desproteger con DPAPI en esta máquina " +
                "(key.dat de otra instalación/máquina, scope distinto o corrupto). " +
                "Restaurá el key.dat correcto o reprovisioná la instalación.", ex);
        }
        finally
        {
            if (passphraseBytes is not null) CryptographicOperations.ZeroMemory(passphraseBytes);
            CryptographicOperations.ZeroMemory(blob);
        }
    }

    /// <summary>Genera 32 bytes aleatorios → Base64 → protege con DPAPI LocalMachine → escribe key.dat.</summary>
    [SupportedOSPlatform("windows")]
    private string GenerateAndPersist()
    {
        _logger.LogInformation("Primer arranque (sin key.dat): generando passphrase SQLCipher y protegiéndola con DPAPI.");

        byte[]? raw = null;
        byte[]? passphraseBytes = null;
        try
        {
            raw = RandomNumberGenerator.GetBytes(PassphraseRawBytes);
            var passphrase = Convert.ToBase64String(raw);
            passphraseBytes = Encoding.UTF8.GetBytes(passphrase);

            var blob = ProtectedData.Protect(passphraseBytes, optionalEntropy: null, DataProtectionScope.LocalMachine);
            try
            {
                File.WriteAllBytes(_keyFilePath, blob);
            }
            catch (Exception ex)
            {
                throw new IOException(
                    $"No se pudo escribir '{_keyFilePath}'. Verificá permisos de escritura del directorio de instalación.", ex);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(blob);
            }

            return passphrase;
        }
        finally
        {
            if (raw is not null) CryptographicOperations.ZeroMemory(raw);
            if (passphraseBytes is not null) CryptographicOperations.ZeroMemory(passphraseBytes);
        }
    }

    private static void ValidatePassphraseSize(byte[] passphraseBytes)
    {
        // La passphrase es Base64 de 32 bytes → 44 chars UTF-8. Un tamaño muy distinto indica un
        // key.dat corrupto o producido por otra lógica: fatal.
        var expectedLen = Convert.ToBase64String(new byte[PassphraseRawBytes]).Length; // 44
        if (passphraseBytes.Length != expectedLen)
            throw new CryptographicException(
                $"El key.dat desprotegió una passphrase de tamaño anómalo ({passphraseBytes.Length} bytes, " +
                $"se esperaban {expectedLen}); se considera corrupto.");
    }
}
