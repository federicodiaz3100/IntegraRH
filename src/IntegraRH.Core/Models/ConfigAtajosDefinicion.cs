namespace IntegraRH.Core.Models;

using System.Collections.Generic;
using System.Text.Json.Serialization;

/// <summary>
/// DTO para Config_AtajosDefinicion: mapeo de tipos de error → atajos disponibles.
/// 
/// Define la plantilla de navegación y contexto para cada tipo de error.
/// El motor consulta esta tabla para determinar RutaAtajo, TipoAtajo y ContextoAtajo_JSON
/// al capturar un error en Log_ErrorDiagnostico.
/// 
/// Ejemplo:
/// TipoError = "LEGAJO_INCOMPLETO"
/// RutaPlantilla = "/legajo-alta?legajoId={{legajoId}}&campos={{campos}}"
/// ContextoMapping = {"legajoId":"ClaveNegocio", "campos":"CamposFaltantes_JSON"}
/// → Motor extrae ClaveNegocio y CamposFaltantes_JSON de ErrorDiagnostico,
///   sustituye {{legajoId}} y {{campos}}, y llena RutaAtajo + ContextoAtajo_JSON.
/// </summary>
public class ConfigAtajosDefinicion
{
    public int AtaljoID { get; set; }
    
    /// <summary>
    /// Tipo de error que detona este atajo.
    /// Valores: LEGAJO_INCOMPLETO, DEPENDENCIA_FALLIDA, VALIDACION_FALLIDA,
    ///         RECONCILIACION_DEUDA, PARAMETRO_FALTANTE.
    /// </summary>
    public string TipoError { get; set; } = "";
    
    /// <summary>
    /// Identificador único del atajo dentro del tipo de error.
    /// Permite múltiples atajos para el mismo tipo. Ej: "atajo_principal", "atajo_alterno".
    /// </summary>
    public string NombreAtajo { get; set; } = "";
    
    /// <summary>
    /// Plantilla de ruta navegable con placeholders {{...}}.
    /// Ej: "/legajo-alta?legajoId={{legajoId}}&campos={{campos}}"
    /// El motor sustituye los placeholders con valores del ContextoMapping.
    /// </summary>
    public string RutaPlantilla { get; set; } = "";
    
    /// <summary>
    /// Clasificación del atajo (puede diferir del TipoError para agrupar visualmente).
    /// Ej: TipoError="VALIDACION_FALLIDA" → TipoAtajo="VALIDACION"
    /// </summary>
    public string TipoAtajo { get; set; } = "";
    
    /// <summary>
    /// JSON que mapea placeholders de RutaPlantilla a campos de ErrorDiagnostico.
    /// Estructura: {"placeholder1":"campoErrorDiagnostico1", "placeholder2":"campoErrorDiagnostico2", ...}
    /// 
    /// Campos disponibles de ErrorDiagnostico:
    /// - "ClaveNegocio"
    /// - "StagingDataJson"
    /// - "CamposFaltantesJson"
    /// - "NombrePaso"
    /// - "HTTP_StatusCode"
    /// - etc.
    /// 
    /// Ej: {"legajoId":"ClaveNegocio", "campos":"CamposFaltantesJson", "datos":"StagingDataJson"}
    /// </summary>
    [JsonPropertyName("ContextoMapping")]
    public string ContextoMappingJson { get; set; } = "";
    
    /// <summary>
    /// Descripción legible del atajo para el operador.
    /// Ej: "Ir a Alta Legajo y llenar los campos faltantes"
    /// </summary>
    public string? Descripcion { get; set; }
    
    /// <summary>
    /// Indica si el atajo está activo.
    /// </summary>
    public bool EsActivo { get; set; } = true;
    
    /// <summary>
    /// Fecha de creación del atajo.
    /// </summary>
    public DateTime FechaCreacion { get; set; }
    
    // ========================================================================
    // Propiedades Computadas
    // ========================================================================
    
    /// <summary>
    /// Parsea ContextoMappingJson y retorna diccionario de mapeo.
    /// </summary>
    [JsonIgnore]
    public Dictionary<string, string> ContextoMapping
    {
        get
        {
            if (string.IsNullOrEmpty(ContextoMappingJson))
                return new();
            
            try
            {
                return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(ContextoMappingJson) ?? new();
            }
            catch
            {
                return new();
            }
        }
    }
    
    /// <summary>
    /// Extrae los placeholders de RutaPlantilla (ej: {{legajoId}}, {{campos}}).
    /// Retorna lista de nombres sin las llaves. Ej: ["legajoId", "campos"].
    /// </summary>
    [JsonIgnore]
    public List<string> PlaceholdersRequeridos
    {
        get
        {
            var placeholders = new List<string>();
            var regex = new System.Text.RegularExpressions.Regex(@"\{\{(\w+)\}\}");
            var matches = regex.Matches(RutaPlantilla);
            
            foreach (System.Text.RegularExpressions.Match match in matches)
            {
                if (match.Groups.Count > 1)
                    placeholders.Add(match.Groups[1].Value);
            }
            
            return placeholders;
        }
    }
    
    /// <summary>
    /// Valida que el atajo esté bien configurado (todos los placeholders tienen mapeo).
    /// </summary>
    [JsonIgnore]
    public bool EstaCompleto
    {
        get
        {
            var placeholders = PlaceholdersRequeridos;
            var mapping = ContextoMapping;
            
            return placeholders.All(p => mapping.ContainsKey(p));
        }
    }
    
    /// <summary>
    /// Retorna lista de placeholders que faltan mapeo (si aplica).
    /// </summary>
    [JsonIgnore]
    public List<string> PlaceholdersSinMapeo
    {
        get
        {
            var placeholders = PlaceholdersRequeridos;
            var mapping = ContextoMapping;
            
            return placeholders.Where(p => !mapping.ContainsKey(p)).ToList();
        }
    }
    
    /// <summary>
    /// Genera una ruta sustituyendo placeholders con valores de un diccionario.
    /// Usado por el motor para armar RutaAtajo en ErrorDiagnostico.
    /// </summary>
    public string GenerarRuta(Dictionary<string, string?> valores)
    {
        var ruta = RutaPlantilla;
        var mapping = ContextoMapping;
        
        foreach (var (placeholder, campoOriginal) in mapping)
        {
            if (valores.TryGetValue(campoOriginal, out var valor) && !string.IsNullOrEmpty(valor))
            {
                ruta = ruta.Replace($"{{{{{placeholder}}}}}", Uri.EscapeDataString(valor));
            }
        }
        
        return ruta;
    }
}
