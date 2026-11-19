using System.Globalization;
using System.Text.RegularExpressions;

namespace IntegraRH.Core;

/// <summary>
/// Normalización y formateo del watermark de descubrimiento incremental (checkpoint).
///
/// El watermark se guarda en <c>Config_InterfaceCheckpoint.UltimoCheckpoint</c> como una
/// cadena CANÓNICA cuyo significado depende del tipo declarado en
/// <c>Config_Endpoints.CheckpointTipo</c> (datetime | number | text):
///
///   datetime → 'yyyy-MM-dd HH:mm:ss' (UTC). Canónico ordenable lexicográficamente = cronológico.
///   number   → valor decimal invariante, sin separadores de miles ni símbolo de moneda.
///   text     → el valor crudo tal cual.
///
/// La normalización absorbe las distintas codificaciones que llegan del origen (p. ej. el
/// sobre OData <c>/Date(1601968193000+0000)/</c> de SAP, ISO-8601, o epoch-ms numérico), de
/// modo que el MAX se mide sobre valores comparables y el literal del filtro se emite en la
/// forma que el origen espera. Es pura (sin DB ni HTTP) y la comparten Data y Engine.
/// </summary>
public static class CheckpointValue
{
    public const string TipoDatetime = "datetime";
    public const string TipoNumber   = "number";
    public const string TipoText     = "text";

    /// <summary>Formato canónico de fecha-hora guardado en el watermark (UTC, sin zona).</summary>
    public const string FormatoCanonico = "yyyy-MM-dd HH:mm:ss";

    // /Date(1601968193000+0000)/  ·  /Date(1601968193000-0300)/  ·  /Date(1601968193000)/
    private static readonly Regex RxEnvelope =
        new(@"^/Date\((-?\d+)(?:([+-]\d{4}))?\)/$", RegexOptions.Compiled);

    /// <summary>Tipo efectivo: normaliza null/vacio/desconocido a datetime (default histórico).</summary>
    public static string TipoEfectivo(string? tipo) => tipo?.Trim().ToLowerInvariant() switch
    {
        TipoNumber or "int" or "integer" or "decimal" or "double" or "float" => TipoNumber,
        TipoText or "string" or "nvarchar" => TipoText,
        _ => TipoDatetime,
    };

    /// <summary>Operador efectivo del filtro (ge por defecto, inclusivo).</summary>
    public static string OperadorEfectivo(string? op) =>
        string.Equals(op?.Trim(), "gt", StringComparison.OrdinalIgnoreCase) ? "gt" : "ge";

    /// <summary>
    /// Convierte un valor crudo del origen (o un watermark ya canónico) a su representación
    /// canónica según el tipo. Devuelve null si el crudo no es parseable para ese tipo.
    /// </summary>
    public static string? NormalizarACanonico(string? tipo, string? crudo)
    {
        if (crudo is null) return null;
        var t = TipoEfectivo(tipo);

        if (t == TipoDatetime)
        {
            var dt = ParseFecha(crudo.Trim());
            return dt?.ToUniversalTime().ToString(FormatoCanonico, CultureInfo.InvariantCulture);
        }

        if (t == TipoNumber)
        {
            var s = crudo.Trim();
            if (decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                return d.ToString(CultureInfo.InvariantCulture);
            // Acepta también la forma /Date(ms)/ cuando el campo llega como número-época.
            var env = RxEnvelope.Match(s);
            if (env.Success && long.TryParse(env.Groups[1].Value, out var ms))
                return ms.ToString(CultureInfo.InvariantCulture);
            return null;
        }

        // text: crudo tal cual (solo se descarta cadena enteramente vacía).
        return string.IsNullOrEmpty(crudo) ? null : crudo;
    }

    /// <summary>
    /// Compara dos valores CANÓNICOS del mismo tipo. Asume entradas ya normalizadas.
    /// </summary>
    public static int Compare(string? tipo, string? aCanonico, string? bCanonico)
    {
        var t = TipoEfectivo(tipo);
        if (t == TipoDatetime)
        {
            var da = ParseFecha(aCanonico ?? "");
            var db = ParseFecha(bCanonico ?? "");
            if (da is null && db is null) return 0;
            if (da is null) return -1;
            if (db is null) return 1;
            return DateTime.Compare(da.Value, db.Value);
        }
        if (t == TipoNumber)
        {
            var na = ParseNumero(aCanonico);
            var nb = ParseNumero(bCanonico);
            if (na is null && nb is null) return 0;
            if (na is null) return -1;
            if (nb is null) return 1;
            return na.Value.CompareTo(nb.Value);
        }
        return string.CompareOrdinal(aCanonico, bCanonico);
    }

    /// <summary>
    /// Dado un conjunto de valores crudos del origen (p. ej. la columna de staging de un lote),
    /// devuelve el MAX en representación canónica, o null si ninguno es parseable/vacío.
    /// </summary>
    public static string? Max(string? tipo, IEnumerable<string?> crudos)
    {
        string? best = null;
        foreach (var c in crudos)
        {
            var canon = NormalizarACanonico(tipo, c);
            if (canon is null) continue;
            if (best is null || Compare(tipo, canon, best) > 0) best = canon;
        }
        return best;
    }

    /// <summary>
    /// Emite el literal del origen a partir del watermark canónico:
    ///   datetime → datetime'2026-11-03T16:32:12'   (OData v2, separador T)
    ///   number   → 12345                            (raw)
    ///   text     → 'ABC'                            (comillas simples, con escape interno '')
    /// </summary>
    public static string FormatearLiteral(string? tipo, string canonico)
    {
        var t = TipoEfectivo(tipo);
        if (t == TipoDatetime)
        {
            var dt = ParseFecha(canonico) ?? DateTime.MinValue;
            return $"datetime'{dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)}'";
        }
        if (t == TipoNumber)
        {
            var n = ParseNumero(canonico);
            return (n ?? 0m).ToString(CultureInfo.InvariantCulture);
        }
        // text
        return "'" + canonico.Replace("'", "''") + "'";
    }

    /// <summary>
    /// Construye la expresión OData del filtro incremental (sin el prefijo <c>$filter=</c>):
    /// <c>&lt;campo&gt; &lt;operador&gt; &lt;literal&gt;</c>.
    /// </summary>
    public static string FormatearFiltro(string campo, string? operador, string? tipo, string canonico)
    {
        var op = OperadorEfectivo(operador);
        return $"{campo} {op} {FormatearLiteral(tipo, canonico)}";
    }

    // ── helpers de parseo ───────────────────────────────────────────────────

    private static decimal? ParseNumero(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        if (decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
        var env = RxEnvelope.Match(s);
        if (env.Success && long.TryParse(env.Groups[1].Value, out var ms)) return ms;
        return null;
    }

    /// <summary>
    /// Parsea una fecha desde las formas que puede traer el origen: sobre OData /Date(ms±off)/,
    /// epoch-ms o epoch-s numérico, o ISO-8601/parseable. Devuelve un DateTime en UTC.
    /// </summary>
    public static DateTime? ParseFecha(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();

        var env = RxEnvelope.Match(s);
        if (env.Success && long.TryParse(env.Groups[1].Value, out var ms))
            return DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;

        // Todo dígitos (con signo): epoch en ms (>=12 dígitos) o segundos (<=11).
        var core = s.StartsWith('-') ? s[1..] : s;
        if (core.Length > 0 && core.All(char.IsDigit))
        {
            if (long.TryParse(s, out var num))
            {
                if (core.Length >= 12) return DateTimeOffset.FromUnixTimeMilliseconds(num).UtcDateTime;
                if (core.Length >= 9)  return DateTimeOffset.FromUnixTimeSeconds(num).UtcDateTime;
            }
        }

        if (DateTime.TryParse(s, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt))
            return dt.ToUniversalTime();

        if (DateTime.TryParseExact(s, "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var iso))
            return iso.ToUniversalTime();

        return null;
    }
}
