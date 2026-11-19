namespace IntegraRH.Data.Security;

/// <summary>
/// Resolución de la passphrase de SQLCipher (§2.3 del diseño). Abstraída tras una interfaz para que
/// el <see cref="EncryptedDatabaseBootstrapper"/>, la migración y la inyección sean testeables sin
/// DPAPI: en test se usa un store con passphrase fija (<c>FixedPassphraseStore</c>); en producción
/// la implementación real es <see cref="DpapiPassphraseStore"/> (DPAPI LocalMachine + key.dat).
/// </summary>
public interface IPassphraseStore
{
    /// <summary>
    /// Devuelve la passphrase: si ya existe <c>key.dat</c> la lee (Unprotect); si no, la genera,
    /// la persiste (Protect) y la devuelve.
    /// </summary>
    /// <returns>
    /// Tupla <c>(Passphrase, Existed)</c> donde <c>Existed</c> indica si <c>key.dat</c> existía
    /// ANTES de esta llamada (es decir, <c>false</c> == primer arranque).
    /// </returns>
    (string Passphrase, bool Existed) Resolve();

    /// <summary>
    /// <c>File.Exists(key.dat)</c>, consultable ANTES de <see cref="Resolve"/>. Es el único marcador
    /// de "primer arranque" (§2.3.1 NIT-6): no hay otro flag persistido.
    /// </summary>
    bool KeyFileExists { get; }
}
