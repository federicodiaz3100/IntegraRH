namespace IntegraRH.Core.Models;

/// <summary>
/// Resuelve el nombre del header HTTP donde viaja el tenant de un paso.
///
/// Orden de resolución:
///   1. <c>Config_InterfaceSteps.TenantHeaderNombre</c> del paso, si no es nulo ni vacío.
///   2. Parámetro <c>TenantHeader</c> de la autenticación (compatibilidad con la configuración
///      histórica). Una autenticación solo aporta el nombre del header; nunca el valor del tenant.
///   3. <see cref="Default"/> ('X-Tenant-Id').
/// </summary>
public static class TenantHeaderResolver
{
    /// <summary>Header por defecto cuando ni el paso ni la autenticación lo indican.</summary>
    public const string Default = "X-Tenant-Id";

    /// <summary>Nombre del parámetro histórico en Config_AuthParams.</summary>
    public const string ParamAuth = "TenantHeader";

    public static string Nombre(string? nombrePaso, ConfigAuthentication? auth)
    {
        if (!string.IsNullOrWhiteSpace(nombrePaso))
            return nombrePaso.Trim();
        return auth?.GetParam(ParamAuth) ?? Default;
    }
}
