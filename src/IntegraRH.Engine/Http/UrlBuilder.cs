using IntegraRH.Core.Enums;
using IntegraRH.Core.Models;

namespace IntegraRH.Engine.Http;

/// <summary>
/// Construye la URL completa de un request incluyendo:
///   - Parámetros estáticos de Config_EndpointParams
///   - Parámetros dinámicos de paginación (page, pageSize, $skip, $top, cursor)
/// </summary>
public static class UrlBuilder
{
    /// <summary>
    /// Construye la URL final para la página indicada.
    /// </summary>
    /// <param name="endpoint">Configuración del endpoint (con Params cargados).</param>
    /// <param name="numeroPagina">Número de página actual (según PaginaInicial del endpoint).</param>
    /// <param name="cursorSiguiente">Cursor de la respuesta anterior (solo para TipoPaginacion.Cursor).</param>
    public static string Build(
        ConfigEndpoint endpoint,
        int numeroPagina = 1,
        string? cursorSiguiente = null)
    {
        var baseUrl    = endpoint.GetUrlCompleta();
        var queryParams = new Dictionary<string, string>();

        // ── Parámetros estáticos configurados en Config_EndpointParams ────────
        foreach (var p in endpoint.Params.Where(p => p.EsActivo && !p.EsDinamico))
            queryParams[p.NombreParametro] = p.ValorParametro;

        // ── Parámetros dinámicos de paginación ────────────────────────────────
        if (endpoint.SoportaPaginacion)
        {
            switch (endpoint.TipoPaginacion)
            {
                case TipoPaginacion.PageNumber:
                    // GeoVictoria: ?page=1&pageSize=100
                    if (!string.IsNullOrEmpty(endpoint.NombreParamPagina))
                        queryParams[endpoint.NombreParamPagina] = numeroPagina.ToString();

                    if (!string.IsNullOrEmpty(endpoint.NombreParamTamano) &&
                        endpoint.TamanoPagina.HasValue)
                        queryParams[endpoint.NombreParamTamano] =
                            endpoint.TamanoPagina.Value.ToString();
                    break;

                case TipoPaginacion.Offset:
                    // SAP SF OData: ?$skip=0&$top=100
                    var pageSize = endpoint.TamanoPagina ?? 100;
                    var offset   = (numeroPagina - endpoint.PaginaInicial) * pageSize;

                    if (!string.IsNullOrEmpty(endpoint.NombreParamPagina))
                        queryParams[endpoint.NombreParamPagina] = offset.ToString();

                    if (!string.IsNullOrEmpty(endpoint.NombreParamTamano))
                        queryParams[endpoint.NombreParamTamano] = pageSize.ToString();
                    break;

                case TipoPaginacion.Cursor:
                    // El cursor viene de la respuesta anterior
                    if (!string.IsNullOrEmpty(cursorSiguiente) &&
                        !string.IsNullOrEmpty(endpoint.NombreParamPagina))
                        queryParams[endpoint.NombreParamPagina] = cursorSiguiente;

                    if (!string.IsNullOrEmpty(endpoint.NombreParamTamano) &&
                        endpoint.TamanoPagina.HasValue)
                        queryParams[endpoint.NombreParamTamano] =
                            endpoint.TamanoPagina.Value.ToString();
                    break;
            }
        }

        if (queryParams.Count == 0)
            return baseUrl;

        var qs        = string.Join("&", queryParams.Select(kv =>
            $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));
        var separator = baseUrl.Contains('?') ? "&" : "?";

        return $"{baseUrl}{separator}{qs}";
    }
}
