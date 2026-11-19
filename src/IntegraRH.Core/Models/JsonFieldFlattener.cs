using System.Text.Json;

namespace IntegraRH.Core.Models;

/// <summary>
/// Un campo escalar descubierto al aplanar un objeto JSON de muestra.
/// Usado por el auto-configurador de FieldMappings.
/// </summary>
public class FlattenedField
{
    /// <summary>Path JSON navegable, ej: "$.personNav.personalInfoNav.results[0].firstName".</summary>
    public string JsonPath { get; set; } = string.Empty;

    /// <summary>Nombre sugerido para NombreCampoDestino (último segmento, desambiguado si colisiona).</summary>
    public string NombreCampo { get; set; } = string.Empty;

    /// <summary>Tipo inferido del valor: TEXT, INTEGER, DECIMAL, BOOLEAN.</summary>
    public string TipoDato { get; set; } = "TEXT";
}

/// <summary>
/// Aplana recursivamente un objeto JSON de muestra en una lista de campos escalares,
/// generando un JSON path navegable (compatible con JsonPathNavigator) por cada hoja.
///
/// Reglas (acordadas para el auto-configurador):
///   - Objeto anidado → desciende: $.a.b
///   - Array no vacío  → toma el primer elemento [0] y desciende: $.a[0].b
///   - Array vacío / null / undefined → se omite (no se puede inferir estructura)
///   - Propiedades que empiezan con "__" (metadata OData: __metadata, __deferred) → se excluyen
///   - Tope de profundidad configurable (default 6) para evitar estructuras enormes
///   - NombreCampo = último segmento; si colisiona, se prefija con el segmento padre
/// </summary>
public static class JsonFieldFlattener
{
    public static List<FlattenedField> Flatten(JsonElement sample, int maxDepth = 6)
    {
        var fields = new List<FlattenedField>();
        if (sample.ValueKind != JsonValueKind.Object)
            return fields;

        Recorrer(sample, "$", nivel: 0, maxDepth, fields);

        // Desambiguar nombres colisionados usando el segmento padre del path.
        ResolverColisiones(fields);
        return fields;
    }

    /// <summary>
    /// Versión multi-muestra: aplane N objetos de datos y fusione los campos descubiertos
    /// por JsonPath (unión, conservando el orden de primera aparición).
    ///
    /// Resuelve las limitaciones de muestrear un solo registro:
    ///   - Campos null en el primer registro pero con valor en otros → se mapean
    ///   - Campos null en TODAS las muestras → se mapean igual como TEXT (nullable),
    ///     porque la columna existe en el esquema de origen
    ///   - Conflicto de tipos entre muestras → ensanchado: INTEGER → DECIMAL → TEXT;
    ///     BOOLEAN mezclado con cualquier otro tipo → TEXT
    /// </summary>
    public static List<FlattenedField> FlattenMany(IEnumerable<JsonElement> samples, int maxDepth = 6)
    {
        // Unión por JsonPath con orden de primera aparición EXPLÍCITO (lista de paths +
        // diccionario de tipos observados; null = visto como null).
        var orden = new List<string>();
        var tipos = new Dictionary<string, (string NombreCampo, List<string?> Tipos)>(StringComparer.Ordinal);

        foreach (var sample in samples)
        {
            if (sample.ValueKind != JsonValueKind.Object) continue;

            var campos = new List<FlattenedField>();
            var nulos  = new List<(string Path, string Nombre)>();
            Recorrer(sample, "$", nivel: 0, maxDepth, campos, nulos);

            foreach (var f in campos)
                Registrar(f.JsonPath, f.NombreCampo, f.TipoDato);
            foreach (var (path, nombre) in nulos)
                Registrar(path, nombre, tipo: null);
        }

        var fields = orden
            .Select(path => new FlattenedField
            {
                JsonPath    = path,
                NombreCampo = tipos[path].NombreCampo,
                TipoDato    = EnsancherTipo(tipos[path].Tipos)
            })
            // Si un path solo se vio null PERO existe algún campo hijo suyo (en otra
            // muestra era un objeto), el null es fantasma: el estructural gana.
            .Where(f => !tipos[f.JsonPath].Tipos.All(t => t == null)
                     || !orden.Any(h => h != f.JsonPath
                                        && (h.StartsWith(f.JsonPath + ".", StringComparison.Ordinal)
                                            || h.StartsWith(f.JsonPath + "[", StringComparison.Ordinal))))
            .ToList();

        ResolverColisiones(fields);
        return fields;

        void Registrar(string path, string nombre, string? tipo)
        {
            if (!tipos.TryGetValue(path, out var entrada))
            {
                orden.Add(path);
                tipos[path] = (nombre, new List<string?> { tipo });
            }
            else
            {
                entrada.Tipos.Add(tipo);
            }
        }
    }

    /// <summary>
    /// Lattice de ensanchado de tipos: INTEGER < DECIMAL < TEXT; BOOLEAN + otro → TEXT.
    /// Si solo se observaron nulls (campo sin valor en ninguna muestra) → TEXT.
    /// </summary>
    private static string EnsancherTipo(List<string?> tiposObservados)
    {
        var noNulos = tiposObservados.Where(t => t != null).Select(t => t!).Distinct().ToList();

        return noNulos.Count switch
        {
            0 => "TEXT", // null en todas las muestras → columna nullable con nombre descubierto
            1 => noNulos[0],
            _ => noNulos.All(t => t == "INTEGER" || t == "DECIMAL")
                ? "DECIMAL"
                : "TEXT"  // cualquier otra mezcla (BOOLEAN+numérico, TEXT+X) → TEXT
        };
    }

    private static void Recorrer(
        JsonElement element, string pathActual, int nivel, int maxDepth,
        List<FlattenedField> acc,
        List<(string Path, string Nombre)>? nulos = null)
    {
        if (nivel > maxDepth) return;

        foreach (var prop in element.EnumerateObject())
        {
            // Excluir metadata OData y propiedades internas
            if (prop.Name.StartsWith("__", StringComparison.Ordinal))
                continue;

            var valor = prop.Value;
            var pathHijo = $"{pathActual}.{prop.Name}";

            switch (valor.ValueKind)
            {
                case JsonValueKind.Object:
                    Recorrer(valor, pathHijo, nivel + 1, maxDepth, acc, nulos);
                    break;

                case JsonValueKind.Array:
                    if (valor.GetArrayLength() == 0) break; // array vacío: no se puede inferir
                    var primero = valor[0];
                    if (primero.ValueKind == JsonValueKind.Object)
                        Recorrer(primero, $"{pathHijo}[0]", nivel + 1, maxDepth, acc, nulos);
                    // array de escalares → se omite (no mapea limpio a una columna única)
                    break;

                case JsonValueKind.String:
                case JsonValueKind.Number:
                case JsonValueKind.True:
                case JsonValueKind.False:
                    acc.Add(new FlattenedField
                    {
                        JsonPath    = pathHijo,
                        NombreCampo = prop.Name,
                        TipoDato    = InferirTipo(valor)
                    });
                    break;

                // Null / Undefined: con Flatten() solo se omite; en multi-muestra se
                // registra la existencia del path para descubrirlo en otras muestras.
                case JsonValueKind.Null or JsonValueKind.Undefined:
                    nulos?.Add((pathHijo, prop.Name));
                    break;
            }
        }
    }

    private static string InferirTipo(JsonElement valor) => valor.ValueKind switch
    {
        JsonValueKind.True or JsonValueKind.False => "BOOLEAN",
        JsonValueKind.Number => valor.TryGetInt64(out _) ? "INTEGER" : "DECIMAL",
        _ => "TEXT"
    };

    /// <summary>
    /// Si dos campos distintos tienen el mismo NombreCampo (ej. 'externalCode' en dos ramas),
    /// prefija el nombre con el segmento padre del path para hacerlos únicos.
    /// </summary>
    private static void ResolverColisiones(List<FlattenedField> fields)
    {
        var grupos = fields
            .GroupBy(f => f.NombreCampo, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1);

        foreach (var grupo in grupos)
            foreach (var f in grupo)
                f.NombreCampo = $"{SegmentoPadre(f.JsonPath)}_{f.NombreCampo}";
    }

    /// <summary>
    /// Devuelve el segmento inmediatamente anterior a la hoja, sin índices de array.
    /// "$.jobInfoNav.results[0].emplStatusNav.externalCode" → "emplStatusNav".
    /// </summary>
    private static string SegmentoPadre(string path)
    {
        var segs = path.TrimStart('$', '.').Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (segs.Length < 2) return segs.Length == 1 ? segs[0] : "root";
        var padre = segs[^2];
        var corchete = padre.IndexOf('[');
        return corchete >= 0 ? padre[..corchete] : padre;
    }
}
