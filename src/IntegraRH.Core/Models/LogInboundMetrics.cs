namespace IntegraRH.Core.Models;

/// <summary>
/// DTO para Log_InboundMetrics: métricas agregadas por lote de inbound (HTTP calls).
/// Usado para observabilidad y KPIs de llamadas a APIs externas.
/// </summary>
public class LogInboundMetrics
{
    public int MetricaID { get; set; }
    public long LoteID { get; set; }
    public string SistemaOrigen { get; set; } = "";
    
    /// <summary>
    /// Total de llamadas HTTP realizadas.
    /// </summary>
    public int TotalLlamadas { get; set; }
    
    /// <summary>
    /// Tiempo total de todas las llamadas en ms.
    /// </summary>
    public int? TiempoTotal_Ms { get; set; }
    
    /// <summary>
    /// Tiempo promedio por llamada en ms.
    /// </summary>
    public int? TiempoPromedio_Ms { get; set; }
    
    /// <summary>
    /// Contadores por HTTP status code.
    /// </summary>
    public int StatusCode_200 { get; set; }
    public int StatusCode_201 { get; set; }
    public int StatusCode_400 { get; set; }
    public int StatusCode_401 { get; set; }
    public int StatusCode_403 { get; set; }
    public int StatusCode_404 { get; set; }
    public int StatusCode_500 { get; set; }
    public int StatusCode_Otros { get; set; }
    
    /// <summary>
    /// Estado del lote (COMPLETADO, COMPLETADO_CON_ERRORES, FALLIDO, etc.).
    /// </summary>
    public string EstadoLote { get; set; } = "";
    
    /// <summary>
    /// Fecha de creación del registro.
    /// </summary>
    public DateTime FechaCreacion { get; set; }
    
    // ========================================================================
    // Propiedades Computadas
    // ========================================================================
    
    /// <summary>
    /// Total de códigos de error (4xx + 5xx).
    /// </summary>
    public int TotalErrores => StatusCode_400 + StatusCode_401 + StatusCode_403 + StatusCode_404 + StatusCode_500 + StatusCode_Otros;
    
    /// <summary>
    /// Porcentaje de llamadas exitosas (2xx).
    /// </summary>
    public decimal PorcentajeExito
    {
        get
        {
            if (TotalLlamadas == 0)
                return 0;
            
            int exitosas = StatusCode_200 + StatusCode_201;
            return (decimal)exitosas / TotalLlamadas * 100;
        }
    }
    
    /// <summary>
    /// Porcentaje de errores (4xx + 5xx).
    /// </summary>
    public decimal PorcentajeErrores => 100 - PorcentajeExito;
    
    /// <summary>
    /// Formato legible del tiempo promedio.
    /// Ej: "1250ms", "1.5s", o "—" si no hay valor.
    /// </summary>
    public string TiempoPromedioFormato
    {
        get
        {
            if (!TiempoPromedio_Ms.HasValue)
                return "—";
            
            if (TiempoPromedio_Ms.Value >= 1000)
                return $"{TiempoPromedio_Ms.Value / 1000.0:F1}s";
            
            return $"{TiempoPromedio_Ms.Value}ms";
        }
    }
    
    /// <summary>
    /// Clase CSS de Bootstrap para badge según tasa de error.
    /// </summary>
    public string HealthClass
    {
        get
        {
            return PorcentajeErrores switch
            {
                < 5 => "badge bg-success",
                < 25 => "badge bg-warning",
                _ => "badge bg-danger"
            };
        }
    }
}
