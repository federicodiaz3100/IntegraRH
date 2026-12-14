namespace IntegraRH.Core.Models;

using System.Collections.Generic;
using System.Text.Json.Serialization;

/// <summary>
/// DTO para Log_ErrorDiagnostico: captura integral de un error en el momento que ocurre.
/// Esta es la FUENTE ÚNICA DE VERDAD para diagnósticos en la UI.
/// 
/// Contiene:
/// - Contexto del error (staging data, campos faltantes)
/// - Acción recomendada (texto para el operador)
/// - Atajos navegables (ruta + contexto para resolver el error)
/// - Auditoría de resolución (quién lo resolvió, cuándo, notas)
/// </summary>
public class LogErrorDiagnostico
{
    public int ErrorDiagnosticoID { get; set; }
    public long LoteID { get; set; }
    public int InterfaceID { get; set; }
    public int? EndpointID_Origen { get; set; }
    public string? ClaveNegocio { get; set; }
    
    /// <summary>
    /// Tipo de error. Valores: LEGAJO_INCOMPLETO, DEPENDENCIA_FALLIDA, VALIDACION_FALLIDA,
    /// RECONCILIACION_DEUDA, PARAMETRO_FALTANTE.
    /// </summary>
    public string TipoError { get; set; } = "";
    
    /// <summary>
    /// Estado actual del error. Valores: EN_VIVO, RESUELTO, ESCALADO.
    /// </summary>
    public string EstadoError { get; set; } = "EN_VIVO";
    
    /// <summary>
    /// Snapshot JSON de los valores en staging. Estructura: {"campo1":"valor1", "campo2":"valor2", ...}
    /// </summary>
    [JsonPropertyName("StagingData_JSON")]
    public string? StagingDataJson { get; set; }
    
    /// <summary>
    /// Array JSON de campos faltantes. Estructura: ["campo1", "campo2", ...]
    /// </summary>
    [JsonPropertyName("CamposFaltantes_JSON")]
    public string? CamposFaltantesJson { get; set; }
    
    /// <summary>
    /// Acción recomendada. Texto legible para el operador.
    /// Ej: "Ir a Alta Legajo y llenar campos: nombre, documento"
    /// </summary>
    public string? AccionRecomendada { get; set; }
    
    /// <summary>
    /// Ruta de navegación del atajo. Ej: "/legajo-alta?legajoId=123"
    /// </summary>
    public string? RutaAtajo { get; set; }
    
    /// <summary>
    /// Tipo de atajo. Valores: LEGAJO_INCOMPLETO, DEPENDENCIA, VALIDACION, RECONCILIACION, PARAMETRO.
    /// </summary>
    public string? TipoAtajo { get; set; }
    
    /// <summary>
    /// Contexto del atajo en JSON. Estructura: {"legajoId":123, "camposFaltantes":[...]}
    /// Flexible para soportar cualquier contexto que necesite la página de resolución.
    /// IMPORTANTE: La propiedad se llama exactamente como la columna SQL para evitar
    /// problemas de mapeo con Dapper.
    /// </summary>
    [JsonPropertyName("ContextoAtajo_JSON")]
    public string? ContextoAtajo_JSON { get; set; }
    
    /// <summary>
    /// Estado del atajo. Valores: DISPONIBLE, PENDIENTE_CONF, NO_APLICA.
    /// </summary>
    public string EstadoAtajo { get; set; } = "DISPONIBLE";
    
    /// <summary>
    /// Nombre del paso donde ocurrió el error.
    /// </summary>
    public string NombrePaso { get; set; } = "";
    
    /// <summary>
    /// Orden de ejecución del paso.
    /// </summary>
    public int? Paso_OrdenEjecucion { get; set; }
    
    /// <summary>
    /// HTTP status code (si aplica).
    /// </summary>
    public int? HTTP_StatusCode { get; set; }
    
    /// <summary>
    /// Detalle técnico del error (mensaje de excepción, etc.).
    /// </summary>
    public string? DetalleError { get; set; }
    
    /// <summary>
    /// Stack trace completo (si aplica).
    /// </summary>
    public string? StackTrace { get; set; }
    
    /// <summary>
    /// Fecha/hora en que ocurrió el error.
    /// </summary>
    public DateTime FechaError { get; set; }
    
    /// <summary>
    /// Fecha/hora de resolución (NULL si aún no resuelto).
    /// </summary>
    public DateTime? FechaResolucion { get; set; }
    
    /// <summary>
    /// Usuario que resolvió el error (si aplica).
    /// </summary>
    public string? ResueltoPor { get; set; }
    
    /// <summary>
    /// Notas de resolución (qué se hizo para resolver, impacto, etc.).
    /// </summary>
    public string? NotasResolucion { get; set; }
    
    /// <summary>
    /// Duración en minutos entre FechaError y FechaResolucion.
    /// Calculado en la BD al guardar la resolución.
    /// </summary>
    public int? DuracionMinutos { get; set; }
    
    // ========================================================================
    // Propiedades Computadas para UI
    // ========================================================================
    
    /// <summary>
    /// Indica si el error está resuelto.
    /// </summary>
    [JsonIgnore]
    public bool EstaResuelto => EstadoError == "RESUELTO";
    
    /// <summary>
    /// Indica si hay un atajo disponible para resolver el error.
    /// </summary>
    [JsonIgnore]
    public bool TieneAtajoDisponible => !string.IsNullOrEmpty(RutaAtajo) && EstadoAtajo == "DISPONIBLE";
    
    /// <summary>
    /// Clase CSS de Bootstrap para badge según tipo de error.
    /// </summary>
    [JsonIgnore]
    public string TipoErrorClass
    {
        get
        {
            return TipoError switch
            {
                "LEGAJO_INCOMPLETO" => "badge bg-warning",
                "DEPENDENCIA_FALLIDA" => "badge bg-danger",
                "VALIDACION_FALLIDA" => "badge bg-info",
                "RECONCILIACION_DEUDA" => "badge bg-secondary",
                "PARAMETRO_FALTANTE" => "badge bg-primary",
                _ => "badge bg-light"
            };
        }
    }
    
    /// <summary>
    /// Clase CSS para indicador de estado del error.
    /// </summary>
    [JsonIgnore]
    public string EstadoErrorClass
    {
        get
        {
            return EstadoError switch
            {
                "EN_VIVO" => "badge bg-danger",
                "RESUELTO" => "badge bg-success",
                "ESCALADO" => "badge bg-warning",
                _ => "badge bg-secondary"
            };
        }
    }
    
    /// <summary>
    /// Parsea CamposFaltantesJson y retorna array de strings.
    /// </summary>
    [JsonIgnore]
    public List<string> CamposFaltantes
    {
        get
        {
            if (string.IsNullOrEmpty(CamposFaltantesJson))
                return new();
            
            try
            {
                return System.Text.Json.JsonSerializer.Deserialize<List<string>>(CamposFaltantesJson) ?? new();
            }
            catch
            {
                return new();
            }
        }
    }
    
    /// <summary>
    /// Parsea StagingDataJson y retorna diccionario de key-value.
    /// </summary>
    [JsonIgnore]
    public Dictionary<string, object?> StagingData
    {
        get
        {
            if (string.IsNullOrEmpty(StagingDataJson))
                return new();
            
            try
            {
                return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, object?>>(StagingDataJson) ?? new();
            }
            catch
            {
                return new();
            }
        }
    }
    
    /// <summary>
    /// Parsea ContextoAtajo_JSON y retorna diccionario de contexto.
    /// </summary>
    [JsonIgnore]
    public Dictionary<string, object?> ContextoAtajo
    {
        get
        {
            if (string.IsNullOrEmpty(ContextoAtajo_JSON))
                return new();
            
            try
            {
                return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, object?>>(ContextoAtajo_JSON) ?? new();
            }
            catch
            {
                return new();
            }
        }
    }
    
    /// <summary>
    /// Formato legible de la duración entre error y resolución.
    /// Ej: "45 minutos", "2 horas", o "—" si aún no resuelto.
    /// </summary>
    [JsonIgnore]
    public string DuracionHastaResolucion
    {
        get
        {
            if (!FechaResolucion.HasValue)
                return "—";
            
            var duracion = FechaResolucion.Value - FechaError;
            
            if (duracion.TotalHours >= 1)
                return $"{(int)duracion.TotalHours} hora(s)";
            
            if (duracion.TotalMinutes >= 1)
                return $"{(int)duracion.TotalMinutes} minuto(s)";
            
            return $"{(int)duracion.TotalSeconds} segundo(s)";
        }
    }
}
