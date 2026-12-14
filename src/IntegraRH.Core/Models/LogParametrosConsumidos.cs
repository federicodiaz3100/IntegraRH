namespace IntegraRH.Core.Models;

/// <summary>
/// DTO para Log_ParametrosConsumidos: parámetros dinámicos consumidos en cada lote.
/// Usado para auditoría y trazabilidad de qué parámetros se utilizaron en cada ejecución.
/// </summary>
public class LogParametrosConsumidos
{
    public int ParametroID { get; set; }
    public long LoteID { get; set; }
    
    /// <summary>
    /// Nombre del parámetro. Ej: "X-Tenant-Id", "Page", "PageSize", "Variable_A".
    /// </summary>
    public string NombreParametro { get; set; } = "";
    
    /// <summary>
    /// Valor del parámetro. Puede ser numérico, texto, o JSON complejo.
    /// </summary>
    public string ValorParametro { get; set; } = "";
    
    /// <summary>
    /// Tipo de parámetro. Valores: HEADER, QUERY, BODY, VARIABLE.
    /// - HEADER: parámetro HTTP header (ej: X-Tenant-Id)
    /// - QUERY: parámetro de query string (ej: Page=1)
    /// - BODY: parámetro en body de request
    /// - VARIABLE: variable de consolidación o contexto
    /// </summary>
    public string TipoParametro { get; set; } = "";
    
    /// <summary>
    /// Fecha de registro del parámetro.
    /// </summary>
    public DateTime FechaCreacion { get; set; }
}
