using IntegraRH.Core.Enums;

namespace IntegraRH.Core.Models;

/// <summary>
/// Configuración de un API endpoint.
/// Mapea la tabla Config_Endpoints incluyendo headers, params y field mappings.
/// </summary>
public class ConfigEndpoint
{
    public int EndpointID { get; set; }
    public string SistemaOrigen { get; set; } = string.Empty;
    public int? AuthID { get; set; }
    public string NombreEndpoint { get; set; } = string.Empty;
    public string URL_Base { get; set; } = string.Empty;
    public string RutaEndpoint { get; set; } = string.Empty;
    public string MetodoHTTP { get; set; } = "GET";
    public string TablaStagingDestino { get; set; } = "Staging_GenericData";

    /// <summary>
    /// Endpoint virtual/sin API: ancla de schema para dominios de referencia que aún no tienen API.
    /// Con <c>SinApi=true</c> el endpoint queda EXCLUIDO de toda captura (el motor no lo llama); sus
    /// Config_FieldMappings definen las columnas del catálogo (con EsClaveNegocio) y la carga es manual
    /// contra Staging_Catalogo. Flip MANUAL→AUTO sin migración: completar URL_Base/RutaEndpoint/AuthID,
    /// agregar el paso de captura y poner <c>SinApi=false</c> — la ingesta pasa a escribir la misma tabla.
    /// </summary>
    public bool SinApi { get; set; } = false;

    /// <summary>
    /// Guardia M1: si es true, un 404 en la primera página de un GET se toma como lectura fallida
    /// del lote (la reconciliación que lee este endpoint queda no concluyente). Si es false, el 404
    /// se interpreta como colección vacía, como hasta ahora. Default false.
    /// </summary>
    public bool Tratar404ComoFallida { get; set; } = false;

    /// <summary>
    /// Placeholder de URL para endpoints virtuales (<see cref="SinApi"/>). Satisface el NOT NULL de
    /// URL_Base/RutaEndpoint sin apuntar a ningún recurso real; el motor nunca llama a un endpoint SinApi.
    /// </summary>
    public const string ManualPlaceholder = "manual://";

    public string TipoBody { get; set; } = "NONE";
    public string? BodyTemplate { get; set; }
    public string? TenantCode { get; set; }

    // ── Paginación ────────────────────────────────────────────────────────────
    public bool SoportaPaginacion { get; set; } = false;
    public string? TipoPaginacionRaw { get; set; }

    public TipoPaginacion TipoPaginacion => TipoPaginacionRaw?.ToUpperInvariant() switch
    {
        "PAGE_NUMBER" => TipoPaginacion.PageNumber,
        "OFFSET"      => TipoPaginacion.Offset,
        "CURSOR"      => TipoPaginacion.Cursor,
        _             => TipoPaginacion.None
    };

    public string? JSONPath_PaginaActual    { get; set; }
    public string? JSONPath_TotalPaginas    { get; set; }
    public string? JSONPath_TotalRegistros  { get; set; }
    public string? JSONPath_EsUltimaPagina  { get; set; }
    public string? JSONPath_CursorSiguiente { get; set; }
    public string? NombreParamPagina        { get; set; }
    public string? NombreParamTamano        { get; set; }
    public int?    TamanoPagina             { get; set; }
    public string  JSONPath_NodosDatos      { get; set; } = "$.data";
    public int     PaginaInicial            { get; set; } = 1;
    // ─────────────────────────────────────────────────────────────────────────

    // ── Descubrimiento incremental (checkpoint) ──────────────────────────────
    /// <summary>Habilita el watermark incremental para este endpoint.</summary>
    public bool   CheckpointHabilitado { get; set; } = false;
    /// <summary>
    /// Nombre del campo usado como checkpoint. Coincide con el NombreCampoDestino de uno
    /// de los FieldMappings del endpoint (de ahí se resuelve la columna de staging para
    /// medir el MAX observado). Se usa también como propiedad en el $filter generado.
    /// </summary>
    public string? CheckpointCampo     { get; set; }
    /// <summary>datetime | number | text. Determina cómo se formatea/normaliza el watermark.</summary>
    public string? CheckpointTipo      { get; set; }
    /// <summary>ge | gt. Operador del filtro incremental (default ge, inclusivo).</summary>
    public string? CheckpointOperador  { get; set; }
    // ─────────────────────────────────────────────────────────────────────────

    public bool EsActivo { get; set; } = true;
    public DateTime FechaCreacion { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Headers HTTP configurados para este endpoint.
    /// Cargados desde Config_EndpointHeaders.
    /// </summary>
    public List<ConfigEndpointHeader> Headers { get; set; } = new();

    /// <summary>
    /// Parámetros query/body configurados para este endpoint.
    /// Cargados desde Config_EndpointParams.
    /// </summary>
    public List<ConfigEndpointParam> Params { get; set; } = new();

    /// <summary>
    /// Mapeos JSON → columna staging.
    /// Cargados desde Config_FieldMappings.
    /// </summary>
    public List<ConfigFieldMapping> FieldMappings { get; set; } = new();

    /// <summary>
    /// Mapeos payload → columna de destino, para endpoints sqlserver://.
    /// Cargados desde Config_EndpointColumnMappings.
    /// </summary>
    public List<ConfigEndpointColumnMapping> ColumnMappings { get; set; } = new();

    /// <summary>
    /// Construye la URL completa concatenando URL_Base y RutaEndpoint,
    /// normalizando los slashes para evitar dobles '//' o '//' faltantes.
    /// </summary>
    public string GetUrlCompleta()
    {
        var base_ = URL_Base.TrimEnd('/');
        var ruta  = RutaEndpoint.TrimStart('/');
        return $"{base_}/{ruta}";
    }
}

/// <summary>Header HTTP configurado para un endpoint.</summary>
public class ConfigEndpointHeader
{
    public int    HeaderID     { get; set; }
    public int    EndpointID   { get; set; }
    public string HeaderNombre { get; set; } = string.Empty;
    public string HeaderValor  { get; set; } = string.Empty;
    public bool   EsDinamico   { get; set; } = false;
    public bool   EsActivo     { get; set; } = true;
}

/// <summary>Parámetro query/body configurado para un endpoint.</summary>
public class ConfigEndpointParam
{
    public int    ParamID          { get; set; }
    public int    EndpointID       { get; set; }
    public string NombreParametro  { get; set; } = string.Empty;
    public string ValorParametro   { get; set; } = string.Empty;
    public bool   EsDinamico       { get; set; } = false;
    public bool   EsActivo         { get; set; } = true;
}

/// <summary>
/// Mapeo entre un JSON path de la respuesta API y una columna de la tabla staging.
/// </summary>
public class ConfigFieldMapping
{
    public int    MappingID          { get; set; }
    public int    EndpointID         { get; set; }
    public string JSON_Path          { get; set; } = string.Empty;
    public string ColumnaStaging     { get; set; } = string.Empty;
    public string TipoDato           { get; set; } = "NVARCHAR(MAX)";
    public string NombreCampoDestino { get; set; } = string.Empty;
    /// <summary>Si es true, este campo forma parte de la clave de negocio para la detección incremental.</summary>
    public bool   EsClaveNegocio     { get; set; } = false;
    public bool   EsActivo           { get; set; } = true;
}

/// <summary>
/// Mapeo de un valor del payload JSON de salida hacia una columna de la tabla
/// destino de un endpoint sqlserver://. Es el análogo de salida de ConfigFieldMapping
/// (que mapea API → staging): aquí el origen es el documento consolidado del
/// transform y el destino una columna real de base de datos.
/// Tabla destino: Config_EndpointColumnMappings.
/// </summary>
public class ConfigEndpointColumnMapping
{
    public int    MappingID       { get; set; }
    public int    EndpointID      { get; set; }
    /// <summary>
    /// Ruta del valor dentro del payload (notación de puntos, compatible con
    /// JsonPathNavigator): 'employeeId' o 'person.name'. '$.' es opcional.
    /// </summary>
    public string RutaJSON        { get; set; } = string.Empty;
    /// <summary>Nombre de la columna destino (se valida como identificador).</summary>
    public string NombreColumna   { get; set; } = string.Empty;
    /// <summary>TEXT | INT | DECIMAL | DATETIME | BIT — cómo se convierte el valor string del payload.</summary>
    public string TipoDato        { get; set; } = "TEXT";
    /// <summary>Si es true, la columna participa del ON del MERGE (clave de upsert).</summary>
    public bool   EsClave         { get; set; } = false;
    public int    Orden           { get; set; } = 0;
    public bool   EsActivo        { get; set; } = true;
}
