namespace IntegraRH.Core.Models;

/// <summary>
/// DTO para representar un paso individual de ejecución dentro de un lote.
/// Se usa para mostrar detalles en modal o para debugging.
/// </summary>
public class ExecutionStepDTO
{
    public int StepID { get; set; }
    public int LoteID { get; set; }
    public int PasoNumero { get; set; }
    public string NombrePaso { get; set; } = "";
    public string EstadoPaso { get; set; } = "";
    public int? Duracion_Ms { get; set; }
    public int RegistrosAfectados { get; set; }
    public int? HTTP_StatusCode { get; set; }
    public string? DetalleError { get; set; }

    /// <summary>
    /// Formato legible de la duración en ms o segundos.
    /// Ej: "1250ms", "5s", o "—" si no hay valor.
    /// </summary>
    public string DuracionFormato
    {
        get
        {
            if (!Duracion_Ms.HasValue)
                return "—";

            if (Duracion_Ms.Value >= 1000)
                return $"{Duracion_Ms.Value / 1000:F2}s";

            return $"{Duracion_Ms.Value}ms";
        }
    }

    /// <summary>
    /// Clase CSS de Bootstrap para colorear row según estado del paso.
    /// Ej: "table-success", "table-warning", "table-danger", etc.
    /// </summary>
    public string EstadoClass
    {
        get
        {
            return EstadoPaso switch
            {
                "EXITO" => "table-success",
                "CON_ERRORES" => "table-warning",
                "FALLIDO" => "table-danger",
                "OMITIDO" => "table-secondary",
                "EN_EJECUCION" => "table-info",
                _ => ""
            };
        }
    }

    /// <summary>
    /// Badge CSS para mostrar estado en tabla.
    /// Ej: "badge bg-success", "badge bg-warning", etc.
    /// </summary>
    public string EstadoBadgeClass
    {
        get
        {
            return EstadoPaso switch
            {
                "EXITO" => "badge bg-success",
                "CON_ERRORES" => "badge bg-warning text-dark",
                "FALLIDO" => "badge bg-danger",
                "OMITIDO" => "badge bg-secondary",
                "EN_EJECUCION" => "badge bg-info",
                _ => "badge bg-secondary"
            };
        }
    }

    /// <summary>
    /// Indica si el paso tiene error para mostrar fila adicional con detalle.
    /// </summary>
    public bool TieneError => !string.IsNullOrEmpty(DetalleError);

    /// <summary>
    /// Indica si el paso fue exitoso (sin errores).
    /// </summary>
    public bool FueExitoso => EstadoPaso == "EXITO";
}
