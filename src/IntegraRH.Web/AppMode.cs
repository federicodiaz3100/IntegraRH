namespace IntegraRH.Web;

/// <summary>
/// Modo de operación de la UI, leído de configuración (IntegraRH:Modo).
/// - Desarrollo: acceso FULL (CRUD de config + todas las vistas, incluido staging).
/// - Cliente: solo monitoreo (dashboard, estadísticas, lotes a nivel de auditoría),
///   sin páginas de configuración ni datos de staging.
///
/// El modo se controla por el appsettings que acompaña al ejecutable. El mismo
/// binario sirve para ambos escenarios; es el deployment quien fija el modo.
/// IMPORTANTE: este modo controla la UI, NO la protección de datos en reposo
/// (eso lo resuelve el cifrado de la base, pendiente aparte).
/// </summary>
public class AppMode
{
    public enum Modo { Desarrollo, Cliente }

    public Modo Actual { get; }

    public AppMode(IConfiguration config)
    {
        var raw = config["IntegraRH:Modo"];
        Actual = string.Equals(raw, "Cliente", StringComparison.OrdinalIgnoreCase)
            ? Modo.Cliente
            : Modo.Desarrollo; // default seguro: si no está configurado, asume Desarrollo
    }

    public bool EsCliente    => Actual == Modo.Cliente;
    public bool EsDesarrollo => Actual == Modo.Desarrollo;

    /// <summary>Etiqueta legible para mostrar en la UI.</summary>
    public string Etiqueta => EsCliente ? "Cliente" : "Desarrollo";
}
