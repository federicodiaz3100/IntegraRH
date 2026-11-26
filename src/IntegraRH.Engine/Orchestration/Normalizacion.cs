using System.Globalization;
using System.Text;

namespace IntegraRH.Engine.Orchestration;

/// <summary>
/// Funciones puras de normalización (para claves de correlación) y de transformación
/// de valores de salida (para el JSON que arma el transform). Sin estado ni dependencias:
/// unit-testeables. Los tokens son los que se configuran en Config_Reconciliaciones
/// (Normalizacion_*) y Config_TransformMappings.Transformacion.
/// </summary>
public static class Normalizacion
{
    /// <summary>
    /// Normaliza un valor usado como clave de correlación. Tokens:
    /// <c>'digits'</c> (solo dígitos), <c>'upper'</c> (mayúsculas + trim),
    /// <c>'trim'</c>, <c>null</c>/vacío (solo trim). Compara formatos dispares
    /// del mismo documento (p. ej. <c>20-07341220-0</c> == <c>20073412200</c>).
    /// <c>'map:home=2,work=1'</c> traduce el valor al literal del par coincidente
    /// (case-insensitive); sin coincidencia devuelve el crudo. Sirve para casar
    /// vocabularios dispares entre origen y destino (p. ej. SSFF <c>home</c> ==
    /// Visma <c>idAddressType 2</c>) cuando no existe ningún valor naturalmente igual.
    /// </summary>
    public static string NormalizarClave(string? valor, string? token)
    {
        var v = (valor ?? string.Empty).Trim();
        var tok = (token ?? string.Empty).Trim();
        if (tok.StartsWith("map:", StringComparison.OrdinalIgnoreCase))
            return AplicarMapaClave(v, tok.Substring(4));
        switch (tok.ToLowerInvariant())
        {
            case "digits":
                var sb = new StringBuilder(v.Length);
                foreach (var c in v)
                    if (char.IsDigit(c)) sb.Append(c);
                return sb.ToString();
            case "upper":
                return v.ToUpperInvariant();
            case "trim":
            default:
                return v;
        }
    }

    /// <summary>
    /// Value-lookup para claves de correlación: <c>'home=2,work=1'</c> con valor
    /// <c>home</c> devuelve <c>2</c>. Sin coincidencia, devuelve el crudo (para que
    /// el caller trate el unmatched como clave distinta, no como vacía).
    /// </summary>
    private static string AplicarMapaClave(string v, string spec)
    {
        foreach (var par in spec.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = par.Split('=', 2);
            if (kv.Length == 2 &&
                string.Equals(kv[0].Trim(), v, StringComparison.OrdinalIgnoreCase))
                return kv[1].Trim();
        }
        return v;
    }

    /// <summary>
    /// Aplica una transformación al valor de origen antes de escribirlo en el JSON de
    /// salida. Tokens: <c>'sfdate_mdyyyy_iso'</c> (SuccessFactors <c>MM/DD/YYYY</c> ->
    /// <c>yyyy-MM-ddTHH:mm:ss</c>), <c>'trim'</c>, <c>'upper'</c>, <c>'digits'</c>,
    /// <c>'digits_dash'</c> (identificador de documento: ver
    /// <see cref="ConservarDigitosYGuiones"/>).
    /// <c>null</c>/vacío = tal cual. Un <c>sfdate</c> no parseable devuelve <c>null</c>
    /// (para que la obligatoriedad del destino lo detecte, en vez de propagar basura).
    /// </summary>
    public static string? AplicarTransformacion(string? valor, string? token)
    {
        var tok = (token ?? string.Empty).Trim().ToLowerInvariant();
        if (tok.Length == 0) return valor;

        switch (tok)
        {
            case "sfdate_mdyyyy_iso":
                return ConvertirFechaSf(valor);
            case "fecha_dia":
                // Día calendario yyyy-MM-dd. ConvertirFechaSf ya convierte /Date(ms)/ en UTC.
                return ConvertirFechaSf(valor) is { } fecha ? fecha[..10] : null;
            case "digits":
                return NormalizarClave(valor, "digits");
            case "digits_dash":
                return ConservarDigitosYGuiones(valor);
            case "upper":
                return valor?.Trim().ToUpperInvariant();
            case "trim":
                return valor?.Trim();
            default:
                // Token desconocido: no romper, pasar el valor tal cual.
                return valor;
        }
    }

    /// <summary>
    /// Conserva dígitos y guiones y descarta el resto (puntos, espacios). Los documentos
    /// argentinos conviven en dos formatos y el destino valida un patrón distinto por tipo:
    /// DNI <c>^[1-9]\d{6,7}$</c> (sin separadores) y CUIL <c>^[23][0347]-\d{7,8}-\d$</c>
    /// (con guiones). <c>'digits'</c> dejaba el CUIL en <c>20073412200</c> y el destino lo
    /// rechazaba; este token entrega cada valor en la forma que exige su propio tipo
    /// (<c>23.445.567</c> -> <c>23445567</c>, <c>20-07341220-0</c> -> <c>20-07341220-0</c>).
    /// Es solo para el cuerpo de salida: las claves de correlación siguen comparándose con
    /// <c>'digits'</c>, que ignora los guiones a propósito.
    /// </summary>
    private static string? ConservarDigitosYGuiones(string? valor)
    {
        if (valor is null) return null;
        var sb = new StringBuilder(valor.Length);
        foreach (var c in valor.Trim())
            if (char.IsDigit(c) || c == '-') sb.Append(c);
        return sb.ToString();
    }

    /// <summary>Normalización explícita y simétrica de pares comparados.</summary>
    public static string NormalizarComparacion(string? valor, string? token)
    {
        var normalizacion = (token ?? "").Trim().ToLowerInvariant();
        if (normalizacion is not ("" or "trim" or "upper" or "digits"))
            throw new FormatException($"Normalización de comparación desconocida: '{token}'.");
        return NormalizarClave(valor, normalizacion);
    }

    private static readonly string[] FormatosFecha =
    {
        "MM/dd/yyyy", "M/d/yyyy", "yyyy-MM-dd", "yyyy-M-d"
    };

    /// <summary>
    /// Convierte una fecha de SuccessFactors al formato que acepta Visma
    /// (<c>yyyy-MM-ddTHH:mm:ss</c>). ACEPTA: <c>/Date(1767225600000)/</c> (mileisegundos
    /// UTC desde el epoch, el formato real que devuelve el OData de SF), <c>MM/DD/YYYY</c>
    /// (mes/día, no día/mes — pitfall verificado) e ISO tolerante. Devuelve <c>null</c> si
    /// no se puede parsear, para que la obligatoriedad del destino lo detecte en vez de
    /// propagar basura.
    /// </summary>
    private static string? ConvertirFechaSf(string? valor)
    {
        var v = (valor ?? string.Empty).Trim();
        if (v.Length == 0) return null;

        // Envolvente JSON de .NET: /Date(<ms>)/ o /Date(<ms>+0000)/
        if (v.StartsWith("/Date(", StringComparison.OrdinalIgnoreCase) && v.EndsWith(")/", StringComparison.OrdinalIgnoreCase))
        {
            var inner = v.Substring(6, v.Length - 8).Trim();
            if (inner.Length < 2) return null; // /Date()/ o basura corta
            var plus = inner.IndexOfAny(new[] { '+', '-' }, 1); // 1: no comer el signo del propio offset
            var digits = plus > 0 ? inner.Substring(0, plus) : inner;
            if (long.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms))
            {
                try
                {
                    return DateTimeOffset.FromUnixTimeMilliseconds(ms)
                        .UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
                }
                catch (ArgumentOutOfRangeException)
                {
                    return null; // ms fuera del rango representable
                }
            }
            return null;
        }

        if (DateTime.TryParseExact(
                v, FormatosFecha, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var dt))
            return dt.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);

        // Ya viene con hora (ISO completo) o en otro formato reconocible: normalizar a local sin zona.
        if (DateTime.TryParse(v, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var dt2))
            return dt2.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);

        return null;
    }
}
