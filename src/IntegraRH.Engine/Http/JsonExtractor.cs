using System.Text.Json;
using IntegraRH.Core.Models;

namespace IntegraRH.Engine.Http;

/// <summary>
/// Utilidades para extraer valores de respuestas JSON de APIs.
/// Delega la navegación de paths a JsonPathNavigator (IntegraRH.Core)
/// para compartir la lógica con IntegraRH.Data sin referencias circulares.
///
/// Soporta los siguientes formatos de path:
///   $.campo                                          → propiedad simple
///   $.nivel1.nivel2.campo                            → navegación anidada
///   $.personNav.personalInfoNav.results[0].firstName → array con índice numérico
///   $.personNav.nationalIdNav.results[*].nationalId  → wildcard → primer elemento
///   $.d.results, $.d.__count                         → paths OData v2
/// </summary>
public static class JsonExtractor
{
    /// <summary>
    /// Extrae el valor string de un JsonElement navegando el path dado.
    /// Retorna null si el path no existe o el valor es null/undefined.
    /// </summary>
    public static string? GetValue(JsonElement root, string? path) =>
        JsonPathNavigator.GetValue(root, path);

    /// <summary>
    /// Navega el path y retorna el JsonElement destino, o null si no existe.
    /// </summary>
    public static JsonElement? NavigatePath(JsonElement root, string path) =>
        JsonPathNavigator.Navigate(root, path);

    /// <summary>
    /// Extrae el array de datos desde la respuesta usando JSONPath_NodosDatos.
    /// Si el path apunta a un array, lo retorna serializado.
    /// Si apunta a un objeto único, lo envuelve en array.
    /// </summary>
    /// <returns>JSON string del array, listo para pasar a InsertStagingAsync.</returns>
    public static string ExtractDataArray(JsonElement root, string nodosDatosPath)
    {
        var node = NavigatePath(root, nodosDatosPath);

        if (node is null)
            throw new InvalidOperationException(
                $"JSONPath '{nodosDatosPath}' no encontrado en la respuesta. " +
                $"Verificar JSONPath_NodosDatos en Config_Endpoints.");

        return node.Value.ValueKind switch
        {
            JsonValueKind.Array  => node.Value.GetRawText(),
            JsonValueKind.Object => $"[{node.Value.GetRawText()}]",
            JsonValueKind.Null   => "[]",
            _                    => throw new InvalidOperationException(
                $"El nodo en '{nodosDatosPath}' no es un array ni un objeto JSON. " +
                $"ValueKind: {node.Value.ValueKind}")
        };
    }

    /// <summary>
    /// Evalúa si el flag booleano de última página es verdadero.
    /// Acepta: true (bool JSON), "true" (string), 1 (int).
    /// </summary>
    public static bool IsLastPage(JsonElement root, string? isLastPagePath)
    {
        if (string.IsNullOrWhiteSpace(isLastPagePath)) return false;
        var val = GetValue(root, isLastPagePath);
        if (val is null) return false;
        return val.Equals("true", StringComparison.OrdinalIgnoreCase) || val == "1";
    }

    /// <summary>
    /// Cuenta los elementos del array de datos en la respuesta.
    /// </summary>
    public static int CountDataItems(JsonElement root, string nodosDatosPath)
    {
        try
        {
            var json = ExtractDataArray(root, nodosDatosPath);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement.GetArrayLength()
                : 0;
        }
        catch { return 0; }
    }
}
