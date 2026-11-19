namespace IntegraRH.Core.Enums;

/// <summary>
/// Tipo de autenticación soportado por el framework.
/// Determina qué flujo y qué parámetros usa el AuthProvider.
/// </summary>
public enum TipoAuth
{
    /// <summary>
    /// HTTP Basic: Username:Password codificado en Base64.
    /// Usado por SAP SuccessFactors Sandbox y APIs simples.
    /// </summary>
    Basic,

    /// <summary>
    /// API Key en header HTTP.
    /// El nombre del header y el prefijo se configuran en Config_AuthParams:
    ///   KeyHeaderName → nombre del header (ej: 'Authorization', 'X-Api-Key')
    ///   KeyPrefix     → prefijo antes del valor (ej: 'Bearer ', 'Token ', '')
    /// </summary>
    ApiKey,

    /// <summary>
    /// OAuth 2.0 Client Credentials: ClientId + ApiSecret → POST AuthURL → token.
    /// Token se cachea en Config_Authentication hasta su expiración.
    /// </summary>
    OAuthClientCredentials,

    /// <summary>
    /// OAuth 2.0 SAML 2.0 Bearer Assertion.
    /// Usado por SAP SuccessFactors Producción.
    /// Requiere certificado X.509 (.p12) configurado en Config_AuthParams.
    /// Flujo: cargar cert → construir SAML assertion → firmar → POST → token.
    /// </summary>
    OAuthSamlBearer,

    /// <summary>
    /// Credenciales de conexión a SQL Server (destino outbound sqlserver://).
    /// No es un mecanismo HTTP: Username/Password de Config_Authentication se usan
    /// para armar la cadena de conexión (autenticación SQL). AuthID nulo = autenticación
    /// integrada de Windows. Lo provee SqlServerDestination, no un IAuthProvider.
    /// </summary>
    SqlServer
}
