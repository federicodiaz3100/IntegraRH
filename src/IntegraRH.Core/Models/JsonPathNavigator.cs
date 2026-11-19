using System.Text.Json;
using System.Text.RegularExpressions;

namespace IntegraRH.Core.Models;

/// <summary>
/// Navegador de JSON paths compartido entre IntegraRH.Data y IntegraRH.Engine.
/// Vive en Core para evitar referencias circulares entre proyectos.
///
/// Formatos de path soportados:
///   $.campo                                         → propiedad simple
///   $.nivel1.nivel2.campo                           → navegación anidada
///   $.personNav.personalInfoNav.results[0].firstName → array con índice numérico
///   $.results[*].campo                              → wildcard → usa primer elemento
///   $.d.__count                                     → nombres con guión bajo / punto
/// </summary>
public static class JsonPathNavigator
{
    private static readonly Regex ArraySegmentRegex =
        new Regex(@"^(.+)\[(\d+|\*)\]$", RegexOptions.Compiled);

    /// <summary>
    /// Extrae el valor string de un JsonElement navegando el path dado.
    /// Retorna null si el path no existe o el valor es null/undefined.
    /// </summary>
    public static string? GetValue(JsonElement root, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        var element = Navigate(root, path);
        if (element is null) return null;

        return element.Value.ValueKind switch
        {
            JsonValueKind.Null      => null,
            JsonValueKind.Undefined => null,
            _                       => element.Value.ToString()
        };
    }

    /// <summary>
    /// Navega el path y retorna el JsonElement destino, o null si no existe.
    /// </summary>
    public static JsonElement? Navigate(JsonElement root, string path)
    {
        var clean = path.TrimStart('$').TrimStart('.');
        if (string.IsNullOrEmpty(clean)) return root;

        var segments = SplitPath(clean);
        var current  = root;

        foreach (var seg in segments)
        {
            var match = ArraySegmentRegex.Match(seg);

            if (match.Success)
            {
                // Segmento con índice: "results[0]" o "results[*]"
                var propName   = match.Groups[1].Value;
                var indexToken = match.Groups[2].Value;

                // Navegar a la propiedad array
                if (current.ValueKind == JsonValueKind.Object)
                {
                    if (!current.TryGetProperty(propName, out current))
                        return null;
                }

                if (current.ValueKind != JsonValueKind.Array)
                    return null;

                if (indexToken == "*")
                {
                    if (current.GetArrayLength() == 0) return null;
                    current = current[0];
                }
                else
                {
                    var idx = int.Parse(indexToken);
                    if (idx >= current.GetArrayLength()) return null;
                    current = current[idx];
                }
            }
            else
            {
                // Propiedad simple de objeto
                if (current.ValueKind != JsonValueKind.Object) return null;
                if (!current.TryGetProperty(seg, out current)) return null;
            }
        }

        return current;
    }

    /// <summary>
    /// Divide un path por '.' sin romper segmentos con corchetes.
    /// "personNav.results[0].firstName" → ["personNav", "results[0]", "firstName"]
    /// </summary>
    private static string[] SplitPath(string path)
    {
        var parts   = new List<string>();
        var current = new System.Text.StringBuilder();

        foreach (char c in path)
        {
            if (c == '.')
            {
                if (current.Length > 0)
                {
                    parts.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0)
            parts.Add(current.ToString());

        return parts.ToArray();
    }
}
