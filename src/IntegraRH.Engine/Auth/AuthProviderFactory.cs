using IntegraRH.Core.Enums;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;

namespace IntegraRH.Engine.Auth;

/// <summary>
/// Factory que resuelve el IAuthProvider correcto según el TipoAuth
/// de la configuración de autenticación.
/// Registrado como Singleton en DI; HttpClient se inyecta desde IHttpClientFactory.
/// </summary>
public class AuthProviderFactory
{
    private readonly IHttpClientFactory _httpFactory;
    private readonly IExecutionLogger   _logger;
    private readonly IRepository        _repo;
    private readonly AuthLocks          _locks;

    public AuthProviderFactory(
        IHttpClientFactory httpFactory,
        IExecutionLogger logger,
        IRepository repo,
        AuthLocks locks)
    {
        _httpFactory = httpFactory;
        _logger      = logger;
        _repo        = repo;
        _locks       = locks;
    }

    /// <summary>
    /// Retorna el proveedor de auth adecuado para el tipo indicado.
    /// </summary>
    public IAuthProvider GetProvider(TipoAuth tipoAuth)
    {
        var http = _httpFactory.CreateClient("IntegraRH.Auth");

        return tipoAuth switch
        {
            TipoAuth.Basic                  => new BasicAuthProvider(),
            TipoAuth.ApiKey                 => new ApiKeyAuthProvider(),
            TipoAuth.OAuthClientCredentials => new OAuthClientCredProvider(http, _logger),
            TipoAuth.OAuthSamlBearer        => new SamlBearerAuthProvider(http, _logger),
            _ => throw new NotSupportedException(
                $"TipoAuth '{tipoAuth}' no tiene proveedor registrado.")
        };
    }

    /// <summary>
    /// Construye los headers de autenticación directamente desde la config,
    /// resolviendo el proveedor internamente.
    ///
    /// Las auth OAuth (client credentials y SAML bearer) renuevan y persisten token en
    /// Config_Authentication, así que se resuelven bajo mutex por AuthID con doble chequeo:
    /// dos interfaces en paralelo que compartan credencial no lanzan dos logines ni se pisan
    /// el token cacheado (§10.6). Basic y ApiKey no escriben nada, van sin lock.
    /// </summary>
    public async Task<Dictionary<string, string>> GetHeadersAsync(
        ConfigAuthentication config,
        CancellationToken ct = default)
    {
        var esRenovable = config.TipoAuth is TipoAuth.OAuthClientCredentials
                                              or TipoAuth.OAuthSamlBearer;

        if (!esRenovable || config.TokenVigente())
            return await GetProvider(config.TipoAuth).GetHeadersAsync(config, ct);

        var slot = _locks.De(config.AuthID);
        await slot.WaitAsync(ct);
        try
        {
            // Otro pudo haber renovado mientras esperábamos el turno: se relee de la base y se
            // aplica a la config en memoria para que el proveedor reutilice el token vigente.
            var actual = await _repo.GetAuthAsync(config.AuthID, ct);
            if (actual is not null && actual.TokenVigente())
            {
                config.TokenActual          = actual.TokenActual;
                config.FechaExpiracionToken = actual.FechaExpiracionToken;
            }

            // La renovación (login + persistencia) ocurre adentro del lock: si se hiciera después
            // de liberarlo, dos esperantes volverían a leer el token viejo y renovarían dos veces.
            return await GetProvider(config.TipoAuth).GetHeadersAsync(config, ct);
        }
        finally
        {
            slot.Release();
        }
    }
}
