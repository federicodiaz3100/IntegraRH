namespace IntegraRH.Core.Models;

/// <summary>
/// Captura de datos origen (Staging_GenericData) con campos normalizados y faltantes marcados.
/// Usado en Fase 2 del diagnóstico para visualizar JSON de datos del endpoint origen.
/// </summary>
public class SourceDataSnapshot
{
    /// <summary>
    /// ID único en Staging_GenericData.
    /// </summary>
    public int StagingID { get; set; }

    /// <summary>
    /// Legajo/identificador del empleado extraído de los datos origen.
    /// </summary>
    public string? Legajo { get; set; }

    /// <summary>
    /// ID del endpoint del cual provinieron estos datos.
    /// </summary>
    public int EndpointID { get; set; }

    /// <summary>
    /// Nombre amigable del endpoint.
    /// </summary>
    public string? EndpointNombre { get; set; }

    /// <summary>
    /// Diccionario con todos los campos capturados: clave (nombre de campo normalizado) → valor.
    /// Los valores NULL se preservan para visualizar explícitamente qué falta.
    /// </summary>
    public Dictionary<string, string?> Campos { get; set; } = new();

    /// <summary>
    /// Lista de campos faltantes (NULL o vacíos) detectados en Campos.
    /// Usado para highlighting en rojo en la UI.
    /// </summary>
    public List<string> CamposFaltantes { get; set; } = new();

    /// <summary>
    /// Diccionario de mapeos: campo origen → field mapping name (traducción).
    /// Facilita identificar si la traducción existe o falta.
    /// </summary>
    public Dictionary<string, string?> TraduccionesDisponibles { get; set; } = new();

    /// <summary>
    /// Timestamp de cuando se capturaron estos datos en staging.
    /// </summary>
    public DateTime? FechaCaptura { get; set; }

    /// <summary>
    /// Diccionario adicional con contexto (ej: InterfaceID, LoteID, etc.).
    /// </summary>
    public Dictionary<string, string?> Contexto { get; set; } = new();
}
