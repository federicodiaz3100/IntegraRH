namespace IntegraRH.Core.Models;

/// <summary>
/// DTO para Log_CheckpointAplicado: valores de checkpoints (watermarks) aplicados en cada ejecución.
/// Usado para auditoría y detección de brechas en procesamiento incremental.
/// 
/// Un checkpoint es un marcador de posición que indica hasta dónde se procesó en la última ejecución.
/// Ej: "LastRunDate", "LastModifiedTimestamp", "LastPageNumber", etc.
/// </summary>
public class LogCheckpointAplicado
{
    public int CheckpointID { get; set; }
    public long LoteID { get; set; }
    public int InterfaceID { get; set; }
    
    /// <summary>
    /// Nombre del checkpoint. Ej: "LastRunDate", "LastModifiedTimestamp", "LastPageProcessed".
    /// </summary>
    public string NombreCheckpoint { get; set; } = "";
    
    /// <summary>
    /// Valor anterior del checkpoint (antes de esta ejecución).
    /// NULL si es la primera ejecución (sin histórico previo).
    /// </summary>
    public string? ValorAnterior { get; set; }
    
    /// <summary>
    /// Valor nuevo del checkpoint (establecido en esta ejecución).
    /// </summary>
    public string ValorNuevo { get; set; } = "";
    
    /// <summary>
    /// Fecha de aplicación del checkpoint.
    /// </summary>
    public DateTime FechaAplicacion { get; set; }
    
    // ========================================================================
    // Propiedades Computadas
    // ========================================================================
    
    /// <summary>
    /// Indica si es el primer checkpoint (sin valor anterior).
    /// </summary>
    public bool EsPrimeraEjecucion => string.IsNullOrEmpty(ValorAnterior);
    
    /// <summary>
    /// Formato legible del cambio del checkpoint.
    /// Ej: "2024-01-15 → 2024-01-20" o "No ejecutado antes → 2024-01-20".
    /// </summary>
    public string CambioFormato
    {
        get
        {
            if (EsPrimeraEjecucion)
                return $"(inicial) → {ValorNuevo}";
            
            return $"{ValorAnterior} → {ValorNuevo}";
        }
    }
}
