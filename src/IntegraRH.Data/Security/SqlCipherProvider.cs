namespace IntegraRH.Data.Security;

/// <summary>
/// Inicialización explícita del proveedor nativo SQLCipher (bundle_e_sqlcipher).
/// Como se usa <c>Microsoft.Data.Sqlite.Core</c> (sin bundle nativo por defecto), hay
/// que llamar <c>SQLitePCL.Batteries_V2.Init()</c> una vez antes de abrir cualquier
/// conexión; de lo contrario el provider nativo no queda cargado. Idempotente: se puede
/// invocar desde cualquier entrypoint sin preocuparse por el orden de carga de ensamblados.
/// </summary>
public static class SqlCipherProvider
{
    private static readonly object _lock = new();
    private static bool _initialized;

    /// <summary>
    /// Inicializa SQLitePCLRaw con el bundle SQLCipher una única vez.
    /// Thread-safe e idempotente: llamadas posteriores no hacen nada.
    /// </summary>
    public static void Init()
    {
        if (_initialized)
            return;

        lock (_lock)
        {
            if (_initialized)
                return;

            SQLitePCL.Batteries_V2.Init();
            _initialized = true;
        }
    }
}
