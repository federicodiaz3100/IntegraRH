using System.Collections.Concurrent;

namespace IntegraRH.Engine.Auth;

/// <summary>
/// Mutex por <c>AuthID</c> para la renovación de tokens OAuth (§10.6 del documento técnico).
///
/// El loop del Engine era serial, y eso protegía por accidente la escritura de
/// <c>Config_Authentication.TokenActual</c>. Con interfaces en paralelo, dos corridas que
/// compartan credencial pueden lanzar dos logines simultáneos y pisarse el token persistido
/// (con proveedores que rotan el refresh token, el segundo login invalida al primero).
///
/// Singleton inyectado: el diccionario vive mientras vive el proceso. Una entrada por AuthID
/// usado, sin desecho — la cantidad de credenciales configuradas es acotada.
/// </summary>
public sealed class AuthLocks
{
    private readonly ConcurrentDictionary<int, SemaphoreSlim> _porAuth = new();

    /// <summary>Semáforo de exclusión mutua para la credencial indicada.</summary>
    public SemaphoreSlim De(int authID) =>
        _porAuth.GetOrAdd(authID, _ => new SemaphoreSlim(1, 1));
}
