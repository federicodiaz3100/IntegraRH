namespace IntegraRH.Engine.Http;

/// <summary>Acredita el tenant usando los headers efectivos y todas sus declaraciones.</summary>
internal static class TenantHeaderScope
{
    public static bool TryResolve(string? esperado, string nombreHeader,
        IEnumerable<KeyValuePair<string, string>> declaraciones,
        IReadOnlyDictionary<string, string> efectivos, out string tenant)
    {
        tenant = string.Empty;
        bool EsTenant(string nombre) => nombre.Equals(nombreHeader, StringComparison.OrdinalIgnoreCase)
            || nombre.Equals(IntegraRH.Core.Models.TenantHeaderResolver.Default, StringComparison.OrdinalIgnoreCase);
        var valores = declaraciones.Where(h => EsTenant(h.Key)).Select(h => h.Value)
            .Distinct(StringComparer.Ordinal).ToList();
        var enviados = efectivos.Where(h => EsTenant(h.Key)).Select(h => h.Value)
            .Distinct(StringComparer.Ordinal).ToList();
        if (valores.Count > 1 || enviados.Count > 1) return false;
        var efectivo = enviados.SingleOrDefault() ?? string.Empty;
        if (efectivo.Any(c => char.IsWhiteSpace(c) || c is ',' or ';') ||
            !string.Equals(efectivo, esperado ?? string.Empty, StringComparison.Ordinal)) return false;
        tenant = efectivo;
        return true;
    }
}
