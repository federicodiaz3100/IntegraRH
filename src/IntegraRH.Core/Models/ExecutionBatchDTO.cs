namespace IntegraRH.Core.Models;

/// <summary>
/// DTO para representar un lote de ejecución completado (historial).
/// Incluye información de estadísticas y propiedades computadas para UI.
/// </summary>
public class ExecutionBatchDTO
{
    public int LoteID { get; set; }
    public int InterfaceID { get; set; }
    public string NombreInterface { get; set; } = "";
    public string Estado { get; set; } = "";
    public DateTime FechaInicio { get; set; }
    public DateTime? FechaFin { get; set; }
    public int? Duracion_Ms { get; set; }
    public int TotalRegistrosProcesados { get; set; }
    public int RegistrosNuevos { get; set; }
    public int RegistrosModificados { get; set; }
    public int RegistrosSinCambios { get; set; }

    /// <summary>
    /// Formato legible de la duración en segundos o ms.
    /// Ej: "45s", "1250ms", o "—" si no hay valor.
    /// </summary>
    public string DuracionFormato
    {
        get
        {
            if (!Duracion_Ms.HasValue)
                return "—";

            if (Duracion_Ms.Value >= 1000)
                return $"{Duracion_Ms.Value / 1000}s";

            return $"{Duracion_Ms.Value}ms";
        }
    }

    /// <summary>
    /// Clase CSS de Bootstrap para badge según estado.
    /// Ej: "badge bg-success", "badge bg-warning", etc.
    /// </summary>
    public string EstadoClass
    {
        get
        {
            return Estado switch
            {
                "COMPLETADO" => "badge bg-success",
                "COMPLETADO_CON_ERRORES" => "badge bg-warning",
                "FALLIDO" => "badge bg-danger",
                "EN_EJECUCION" => "badge bg-info",
                _ => "badge bg-secondary"
            };
        }
    }

    /// <summary>
    /// Total de registros que tuvieron algún cambio (nuevos + modificados).
    /// </summary>
    public int RegistrosCambiados => RegistrosNuevos + RegistrosModificados;

    /// <summary>
    /// Porcentaje de registros sin cambios respecto al total.
    /// Útil para identificar ejecuciones que no procesaron nada nuevo.
    /// </summary>
    public decimal PorcentajeSinCambios
    {
        get
        {
            if (TotalRegistrosProcesados == 0)
                return 0;

            return (decimal)RegistrosSinCambios / TotalRegistrosProcesados * 100;
        }
    }
}
