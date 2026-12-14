namespace IntegraRH.Core.Models;

/// <summary>
/// DTO para Log_OutboundMetrics: métricas agregadas por lote de outbound.
/// Usado para observabilidad de payloads despachados a sistemas destino.
/// </summary>
public class LogOutboundMetrics
{
    public int MetricaID { get; set; }
    public long LoteID { get; set; }
    public string SistemaDestino { get; set; } = "";
    
    /// <summary>
    /// Payloads que aún no se han intentado enviar.
    /// </summary>
    public int PayloadsPendientes { get; set; }
    
    /// <summary>
    /// Payloads que fueron enviados exitosamente.
    /// </summary>
    public int PayloadsEnviados { get; set; }
    
    /// <summary>
    /// Payloads que tuvieron error en el envío.
    /// </summary>
    public int PayloadsError { get; set; }
    
    /// <summary>
    /// Contadores por HTTP status code de respuesta.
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
    /// Tiempo promedio de envío por payload en ms.
    /// </summary>
    public int? TiempoPromedio_Ms { get; set; }
    
    /// <summary>
    /// Fecha de creación del registro.
    /// </summary>
    public DateTime FechaCreacion { get; set; }
    
    // ========================================================================
    // Propiedades Computadas
    // ========================================================================
    
    /// <summary>
    /// Total de payloads procesados (pendientes + enviados + error).
    /// </summary>
    public int TotalPayloads => PayloadsPendientes + PayloadsEnviados + PayloadsError;
    
    /// <summary>
    /// Total de códigos de error (4xx + 5xx).
    /// </summary>
    public int TotalErrores => StatusCode_400 + StatusCode_401 + StatusCode_403 + StatusCode_404 + StatusCode_500 + StatusCode_Otros;
    
    /// <summary>
    /// Porcentaje de payloads enviados exitosamente.
    /// </summary>
    public decimal PorcentajeExito
    {
        get
        {
            if (PayloadsEnviados == 0 && PayloadsError == 0)
                return 0;
            
            int respuestas = PayloadsEnviados + PayloadsError;
            return (decimal)PayloadsEnviados / respuestas * 100;
        }
    }
    
    /// <summary>
    /// Porcentaje de payloads con error.
    /// </summary>
    public decimal PorcentajeError => 100 - PorcentajeExito;
    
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
    /// Clase CSS para indicador de estado de salud.
    /// </summary>
    public string HealthClass
    {
        get
        {
            if (PayloadsPendientes > 0)
                return "badge bg-info";  // En proceso
            
            return PorcentajeError switch
            {
                < 5 => "badge bg-success",
                < 25 => "badge bg-warning",
                _ => "badge bg-danger"
            };
        }
    }
    
    /// <summary>
    /// Resumen legible del estado de payloads.
    /// Ej: "5 enviados, 1 pendiente, 2 errores"
    /// </summary>
    public string ResumenPayloads
    {
        get
        {
            var partes = new List<string>();
            
            if (PayloadsEnviados > 0)
                partes.Add($"{PayloadsEnviados} enviado{(PayloadsEnviados > 1 ? "s" : "")}");
            
            if (PayloadsPendientes > 0)
                partes.Add($"{PayloadsPendientes} pendiente{(PayloadsPendientes > 1 ? "s" : "")}");
            
            if (PayloadsError > 0)
                partes.Add($"{PayloadsError} error{(PayloadsError > 1 ? "es" : "")}");
            
            return partes.Count > 0 ? string.Join(", ", partes) : "Sin payloads";
        }
    }
}
