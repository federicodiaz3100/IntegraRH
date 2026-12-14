namespace IntegraRH.Core.Models;

/// <summary>
/// DTO para Log_RechazoDetalle: desglose granular de rechazos de validación.
/// A diferencia de un simple contador, incluye detalle por entidad: qué falló, por qué, y qué se esperaba.
/// Permite root cause analysis inmediato sin necesidad de acceder a logs externos.
/// </summary>
public class LogRechazoDetalle
{
    public int RechazoID { get; set; }
    public long LoteID { get; set; }
    public int InterfaceID { get; set; }
    
    /// <summary>
    /// Clave de negocio del registro rechazado. Ej: legajoId, employeeId, etc.
    /// NULL si no aplica (error a nivel de lote o interfaz).
    /// </summary>
    public string? ClaveNegocio { get; set; }
    
    /// <summary>
    /// Campo específico del registro que fue rechazado.
    /// Ej: "nombre", "documento", "fecha_nacimiento".
    /// </summary>
    public string CampoRechazado { get; set; } = "";
    
    /// <summary>
    /// Regla de validación que fue violada.
    /// Ej: "REQUERIDO", "FORMATO_EMAIL", "RANGO_FECHA", "LONGITUD_MAX_50".
    /// </summary>
    public string ReglaValidacion { get; set; } = "";
    
    /// <summary>
    /// Valor que se recibió en el campo.
    /// NULL si el campo no fue proporcionado (rechazo por REQUERIDO).
    /// </summary>
    public string? ValorRecibido { get; set; }
    
    /// <summary>
    /// Valor que se esperaba o formato esperado.
    /// Ej: "debe ser email válido", "debe estar en rango 2000-2030", "máximo 50 caracteres".
    /// </summary>
    public string? ValorEsperado { get; set; }
    
    /// <summary>
    /// Motivo legible del rechazo (traducción de la regla).
    /// Ej: "El campo es requerido", "El formato debe ser email válido".
    /// </summary>
    public string? Motivo { get; set; }
    
    /// <summary>
    /// Fecha de creación del registro.
    /// </summary>
    public DateTime FechaCreacion { get; set; }
    
    // ========================================================================
    // Propiedades Computadas para UI
    // ========================================================================
    
    /// <summary>
    /// Indica si el rechazo fue por campo faltante (NULL).
    /// </summary>
    public bool EsCampoFaltante => string.IsNullOrEmpty(ValorRecibido) && ReglaValidacion == "REQUERIDO";
    
    /// <summary>
    /// Clase CSS para badge de severidad según tipo de rechazo.
    /// </summary>
    public string SeveridadClass
    {
        get
        {
            return ReglaValidacion switch
            {
                "REQUERIDO" => "badge bg-danger",           // Alto: campo faltante
                "DUPLICADO" => "badge bg-warning",          // Medio: posible duplicado
                "REFERENCIA_INVALIDA" => "badge bg-danger", // Alto: FK quebrado
                "FORMATO_INVALIDO" => "badge bg-info",      // Bajo: formato
                _ => "badge bg-secondary"
            };
        }
    }
    
    /// <summary>
    /// Resumen legible del rechazo para mostrar en UI.
    /// Ej: "Campo 'nombre' rechazado: valor faltante (esperado: requerido)"
    /// </summary>
    public string ResumenRechazo
    {
        get
        {
            var base_msg = $"Campo '{CampoRechazado}' rechazado";
            
            if (!string.IsNullOrEmpty(ClaveNegocio))
                base_msg = $"{base_msg} [Registro {ClaveNegocio}]";
            
            if (!string.IsNullOrEmpty(Motivo))
                base_msg = $"{base_msg}: {Motivo}";
            else if (!string.IsNullOrEmpty(ReglaValidacion))
                base_msg = $"{base_msg}: {ReglaValidacion}";
            
            return base_msg;
        }
    }
}
