using IntegraRH.Core.Enums;

namespace IntegraRH.Core.Models;

/// <summary>
/// Configuración de autenticación para un sistema externo.
/// Mapea la tabla Config_Authentication.
/// </summary>
public class ConfigAuthentication
{
    public int AuthID { get; set; }
    public string SistemaOrigen { get; set; } = string.Empty;
    public string TipoAuthRaw { get; set; } = string.Empty;

    /// <summary>Tipo de auth parseado desde TipoAuthRaw.</summary>
    public TipoAuth TipoAuth => TipoAuthRaw.ToUpperInvariant() switch
    {
        "BASIC"               => TipoAuth.Basic,
        "API_KEY"             => TipoAuth.ApiKey,
        "OAUTH_CLIENT_CRED"   => TipoAuth.OAuthClientCredentials,
        "OAUTH_SAML_BEARER"   => TipoAuth.OAuthSamlBearer,
        "SQL_SERVER"          => TipoAuth.SqlServer,
        _                     => TipoAuth.Basic
    };

    public string? AuthURL { get; set; }
    public string MetodoHTTP { get; set; } = "POST";
    public string? ApiKey { get; set; }
    public string? ApiSecret { get; set; }
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string? CompanyId { get; set; }
    public string? ClientId { get; set; }
    public string? OAuthGrantType { get; set; }
    public string? JSON_Path_Token { get; set; }
    public string? TokenActual { get; set; }
    public DateTime? FechaExpiracionToken { get; set; }
    public bool EsActivo { get; set; } = true;
    public DateTime FechaCreacion { get; set; } = DateTime.UtcNow;
    public DateTime? FechaActualizacion { get; set; }

    /// <summary>
    /// Parámetros extendidos cargados desde Config_AuthParams.
    /// Clave: ParamNombre, Valor: ParamValor.
    /// </summary>
    public Dictionary<string, string> Params { get; set; } = new();

    /// <summary>
    /// Obtiene un parámetro extendido por nombre.
    /// Retorna null si no existe o está vacío.
    /// </summary>
    public string? GetParam(string nombre) =>
        Params.TryGetValue(nombre, out var val) && !string.IsNullOrWhiteSpace(val)
            ? val
            : null;

    /// <summary>
    /// Verifica si el token cacheado sigue vigente con un margen de seguridad.
    /// </summary>
    /// <param name="margenMinutos">Minutos de margen antes del vencimiento (default 5).</param>
    public bool TokenVigente(int margenMinutos = 5) =>
        !string.IsNullOrEmpty(TokenActual) &&
        FechaExpiracionToken.HasValue &&
        FechaExpiracionToken.Value > DateTime.UtcNow.AddMinutes(margenMinutos);
}
