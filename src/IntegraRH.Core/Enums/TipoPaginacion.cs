namespace IntegraRH.Core.Enums;

/// <summary>
/// Estrategia de paginación que usa un endpoint.
/// </summary>
public enum TipoPaginacion
{
    /// <summary>
    /// Sin paginación: una sola llamada devuelve todos los registros.
    /// </summary>
    None,

    /// <summary>
    /// Número de página incremental (1, 2, 3...).
    /// Ejemplo: GeoVictoria → ?page=1&amp;pageSize=100
    /// La condición de parada es IsLastPage=true o página >= TotalOfPages.
    /// </summary>
    PageNumber,

    /// <summary>
    /// Offset/skip incremental.
    /// Ejemplo: SAP SuccessFactors OData → ?$skip=0&amp;$top=100
    /// La condición de parada es cuando la respuesta devuelve menos registros
    /// que el tamaño de página configurado.
    /// </summary>
    Offset,

    /// <summary>
    /// Token de cursor devuelto en la respuesta para solicitar la siguiente página.
    /// La condición de parada es cuando el cursor siguiente es null o vacío.
    /// </summary>
    Cursor
}
