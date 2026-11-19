using System.Text.RegularExpressions;

namespace IntegraRH.Engine.Orchestration;

/// <summary>
/// Evaluador de condiciones para el filtro del paso CONSOLIDATE_TRANSFORM
/// (Config_InterfaceSteps.Filtro). NO convierte al motor en un ETL: existe solo
/// para acotar la cantidad de registros entregados cuando la API de origen no
/// ofrece ese filtro (las que sí lo ofrecen se filtran server-side en su BodyTemplate).
///
/// Sintaxis: condiciones 'campo op valor' separadas por ';' (todas combinadas AND).
/// Operadores (misma gramática de {{collect:...|filtro=valor}}):
///   =    igualdad exacta
///   !=   distinta (campo vacío cuenta como distinta de un valor no vacío)
///   ~=   contiene, sin distinguir mayúsculas
///   &gt; &gt;= &lt; &lt;=  comparación textual (útil en formatos yyyyMMddHHmmss)
///   in   el campo coincide con alguno de la lista separada por comas
///
/// El campo se busca por nombre (sin distinguir mayúsculas) en los campos de
/// origen de la entidad consolidada; un campo inexistente se trata como vacío.
/// </summary>
public static partial class FiltroCondiciones
{
    /// <summary>Una condición ya parseada.</summary>
    public sealed record Condicion(string Campo, string Op, string Valor);

    [GeneratedRegex(
        @"^(?<campo>[A-Za-z_][A-Za-z0-9_.]*)\s*(?<op>>=|<=|!=|~=|\bin\b|=|>|<)\s*(?<valor>.+)$",
        RegexOptions.IgnoreCase)]
    private static partial Regex PatternCondicion();

    /// <summary>
    /// Parsea la expresión completa. Null/blank → sin condiciones.
    /// Lanza FormatException con mensaje claro si alguna condición está mal formada.
    /// </summary>
    public static List<Condicion> Parsear(string? expresion)
    {
        var condiciones = new List<Condicion>();
        if (string.IsNullOrWhiteSpace(expresion)) return condiciones;

        foreach (var parte in expresion.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var m = PatternCondicion().Match(parte);
            if (!m.Success)
                throw new FormatException(
                    $"Filtro inválido '{parte}'. Se esperaba 'campo op valor' " +
                    $"(operadores: = != ~= > >= < <= in).");

            var op = m.Groups["op"].Value.ToLowerInvariant();
            var valor = m.Groups["valor"].Value.Trim();

            // El regex es ávido por caracteres: "campo >=" terminaría parseado como
            // op='>' valor='=' por backtracking. Un valor compuesto solo por caracteres
            // de operador nunca es un valor real → condición mal formada.
            if (valor.Length > 0 && valor.All(c => "=<>~!".Contains(c)))
                throw new FormatException(
                    $"Filtro inválido '{parte}': falta el valor después del operador.");

            if (op == "in" && valor.Length == 0)
                throw new FormatException($"Filtro 'in' sobre '{m.Groups["campo"].Value}' sin valores.");

            condiciones.Add(new Condicion(m.Groups["campo"].Value, op, valor));
        }

        if (condiciones.Count == 0)
            throw new FormatException($"El filtro '{expresion}' no contiene ninguna condición válida.");

        return condiciones;
    }

    /// <summary>
    /// true si los campos de la entidad cumplen TODAS las condiciones (AND).
    /// Sin condiciones → siempre true.
    /// </summary>
    public static bool Cumple(
        IReadOnlyDictionary<string, string?> campos,
        IReadOnlyList<Condicion> condiciones)
    {
        foreach (var c in condiciones)
        {
            // Campo inexistente o null se trata como '' (vacío)
            var valorCampo = campos.TryGetValue(c.Campo, out var v) ? v ?? "" : "";
            if (!CumpleUna(valorCampo, c)) return false;
        }
        return true;
    }

    private static bool CumpleUna(string valorCampo, Condicion c)
    {
        switch (c.Op)
        {
            case "=":  return string.Equals(valorCampo, c.Valor, StringComparison.Ordinal);
            case "!=": return !string.Equals(valorCampo, c.Valor, StringComparison.Ordinal);
            case "~=": return valorCampo.Contains(c.Valor, StringComparison.OrdinalIgnoreCase);
            case ">":  return string.CompareOrdinal(valorCampo, c.Valor) > 0;
            case ">=": return string.CompareOrdinal(valorCampo, c.Valor) >= 0;
            case "<":  return string.CompareOrdinal(valorCampo, c.Valor) < 0;
            case "<=": return string.CompareOrdinal(valorCampo, c.Valor) <= 0;
            case "in":
                return c.Valor
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Any(x => string.Equals(valorCampo, x, StringComparison.Ordinal));
            default:
                throw new FormatException($"Operador de filtro no soportado: '{c.Op}'.");
        }
    }

    /// <summary>
    /// Indexa los campos para búsqueda sin distinguir mayúsculas. En entidades N:1
    /// donde el mismo campo aparece en varios orígenes, el primer valor no vacío gana.
    /// </summary>
    public static Dictionary<string, string?> NormalizarCampos(IEnumerable<KeyValuePair<string, string?>> campos)
    {
        var dict = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in campos)
        {
            // primer valor no vacío gana (entidades N:1 con el mismo campo en varios orígenes)
            if (!dict.TryGetValue(k, out var actual) || (string.IsNullOrEmpty(actual) && !string.IsNullOrEmpty(v)))
                dict[k] = v;
        }
        return dict;
    }
}
