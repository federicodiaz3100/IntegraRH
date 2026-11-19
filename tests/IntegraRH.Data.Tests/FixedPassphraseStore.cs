using IntegraRH.Data.Security;

namespace IntegraRH.Data.Tests;

/// <summary>
/// <see cref="IPassphraseStore"/> de test con passphrase FIJA y sin DPAPI (§8 del diseño). Permite
/// correr el <see cref="EncryptedDatabaseBootstrapper"/>, la migración y la inyección en cualquier
/// entorno (incluido CI no-Windows) sin depender de DPAPI, que está atada a máquina/cuenta.
///
/// Simula el ciclo real de <c>key.dat</c> sobre un archivo marcador: <see cref="KeyFileExists"/>
/// refleja si el marcador existe; <see cref="Resolve"/> lo crea en el primer uso (devolviendo
/// <c>Existed=false</c>) y en los siguientes devuelve <c>Existed=true</c>. Así el test reproduce el
/// orden canónico (primer arranque vs arranque normal) sin tocar DPAPI.
/// </summary>
internal sealed class FixedPassphraseStore : IPassphraseStore
{
    private readonly string _passphrase;
    private readonly string _markerPath;

    public FixedPassphraseStore(string passphrase, string markerPath)
    {
        _passphrase = passphrase;
        _markerPath = markerPath;
    }

    public bool KeyFileExists => File.Exists(_markerPath);

    public (string Passphrase, bool Existed) Resolve()
    {
        var existed = File.Exists(_markerPath);
        if (!existed)
            File.WriteAllText(_markerPath, "fixed-test-marker");
        return (_passphrase, existed);
    }
}
