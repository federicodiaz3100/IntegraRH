namespace IntegraRH.Core.Models;

/// <summary>
/// DTO para Log_ReconciliacionResumen: resumen agregado de códigos de reconciliación (C1-C7).
/// Usado para observabilidad de reconciliaciones y análisis de desviaciones.
/// 
/// Códigos de reconciliación (CII Teoría de Reconciliación):
/// - C1_Duplicado: Registros duplicados (múltiples ocurrencias en destino)
/// - C2_Missing: Falta en destino (en origen pero no en destino)
/// - C3_Reconciliado: Reconciliado correctamente
/// - C4_Deuda: En destino pero sin asignar en origen (deuda pendiente)
/// - C5_Desacuerdo: Montos o datos que no coinciden
/// - C6_Excepto_A: Excepción de lado A (origen)
/// - C7_Excepto_B: Excepción de lado B (destino)
/// </summary>
public class LogReconciliacionResumen
{
    public int ResumenID { get; set; }
    public long LoteID { get; set; }
    public int InterfaceID { get; set; }
    public int ReconciliacionID { get; set; }
    
    /// <summary>
    /// C1: Registros duplicados en destino.
    /// </summary>
    public int C1_Duplicado { get; set; }
    
    /// <summary>
    /// C2: Registros faltantes en destino (en origen pero no en destino).
    /// </summary>
    public int C2_Missing { get; set; }
    
    /// <summary>
    /// C3: Registros reconciliados correctamente.
    /// </summary>
    public int C3_Reconciliado { get; set; }
    
    /// <summary>
    /// C4: Registros en destino que no están asignados en origen (deuda).
    /// </summary>
    public int C4_Deuda { get; set; }
    
    /// <summary>
    /// C5: Registros con desacuerdo (montos, fechas, datos que no coinciden).
    /// </summary>
    public int C5_Desacuerdo { get; set; }
    
    /// <summary>
    /// C6: Excepciones del lado A (origen).
    /// </summary>
    public int C6_Excepto_A { get; set; }
    
    /// <summary>
    /// C7: Excepciones del lado B (destino).
    /// </summary>
    public int C7_Excepto_B { get; set; }
    
    /// <summary>
    /// Fecha de creación del registro.
    /// </summary>
    public DateTime FechaCreacion { get; set; }
    
    // ========================================================================
    // Propiedades Computadas
    // ========================================================================
    
    /// <summary>
    /// Total de registros procesados en la reconciliación.
    /// </summary>
    public int TotalRegistros => C1_Duplicado + C2_Missing + C3_Reconciliado + C4_Deuda + C5_Desacuerdo + C6_Excepto_A + C7_Excepto_B;
    
    /// <summary>
    /// Total de registros con problemas (todo excepto C3).
    /// </summary>
    public int TotalProblemas => C1_Duplicado + C2_Missing + C4_Deuda + C5_Desacuerdo + C6_Excepto_A + C7_Excepto_B;
    
    /// <summary>
    /// Porcentaje reconciliado (C3 / total).
    /// </summary>
    public decimal PorcentajeReconciliado
    {
        get
        {
            if (TotalRegistros == 0)
                return 0;
            
            return (decimal)C3_Reconciliado / TotalRegistros * 100;
        }
    }
    
    /// <summary>
    /// Porcentaje con problemas.
    /// </summary>
    public decimal PorcentajeProblemas => 100 - PorcentajeReconciliado;
    
    /// <summary>
    /// Clase CSS de Bootstrap para badge según tasa de reconciliación.
    /// </summary>
    public string HealthClass
    {
        get
        {
            return PorcentajeReconciliado switch
            {
                >= 95 => "badge bg-success",
                >= 80 => "badge bg-warning",
                _ => "badge bg-danger"
            };
        }
    }
    
    /// <summary>
    /// Resumen de problemas más críticos (top 3).
    /// </summary>
    public string ResumenProblemas
    {
        get
        {
            var problemas = new List<(string nombre, int count)>();
            
            if (C2_Missing > 0) problemas.Add(("Missing", C2_Missing));
            if (C4_Deuda > 0) problemas.Add(("Deuda", C4_Deuda));
            if (C5_Desacuerdo > 0) problemas.Add(("Desacuerdo", C5_Desacuerdo));
            if (C1_Duplicado > 0) problemas.Add(("Duplicado", C1_Duplicado));
            if (C6_Excepto_A > 0) problemas.Add(("Excepto_A", C6_Excepto_A));
            if (C7_Excepto_B > 0) problemas.Add(("Excepto_B", C7_Excepto_B));
            
            if (problemas.Count == 0)
                return "Sin problemas";
            
            var top3 = problemas.OrderByDescending(x => x.count).Take(3);
            return string.Join(", ", top3.Select(x => $"{x.nombre}: {x.count}"));
        }
    }
    
    /// <summary>
    /// Descripciones de cada código de reconciliación.
    /// </summary>
    public static Dictionary<string, string> DescripcionesCodigos = new()
    {
        { "C1", "Duplicados: registros que aparecen múltiples veces en destino" },
        { "C2", "Missing: registros que están en origen pero no en destino" },
        { "C3", "Reconciliados: registros que coinciden perfectamente" },
        { "C4", "Deuda: registros en destino sin asignar en origen" },
        { "C5", "Desacuerdo: montos o datos que no coinciden" },
        { "C6", "Excepto_A: excepciones registradas del lado origen" },
        { "C7", "Excepto_B: excepciones registradas del lado destino" }
    };
}
