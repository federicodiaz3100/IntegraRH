using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;

namespace IntegraRH.Engine.Orchestration;

/// <summary>
/// Resolución <b>pre-resuelta</b> del token <c>xlate:&lt;dominio&gt;:&lt;campoLogico&gt;</c> para UN
/// tenant. <see cref="EntidadJsonBuilder"/> es estático/puro (sin repo), así que el lookup contra
/// <c>Config_CodigoEquivalencias</c> se resuelve acá —con el repo y el tenant del paso— y se le pasa
/// al builder como un diccionario <c>(dominio, campoLogico, codigoOrigen) → valorDestino</c>.
///
/// Semántica idéntica a <c>map:</c> en lo que respecta al valor: la clave de origen se compara con
/// <c>Trim()</c> y case-insensitive; un origen nulo/vacío matchea la fila con <c>CodigoOrigen=''</c>
/// (default de clave vacía); sin coincidencia el builder aplica la política del mapping: LEGACY
/// conserva el valor crudo, mientras la equivalencia estricta bloquea códigos informados desconocidos.
/// El tratamiento de vacíos también es configurable. El caso bidimensional (documento) sale
/// del MISMO <c>codigoOrigen</c> con dos filas de distinto <c>campoLogico</c> (idType/idCountry), lo
/// que elimina la desincronización que causaba el HTTP 400.
/// </summary>
public sealed class CrosswalkResolver
{
    /// <summary>Separador de la clave compuesta (unit separator, como <c>CalcularHash</c>).</summary>
    private const char Separador = '\u001F';

    private readonly Dictionary<string, string> _mapa;

    private readonly Action<string, string>? _avisarFaltante;
    private readonly HashSet<string> _avisados = new(StringComparer.OrdinalIgnoreCase);

    private CrosswalkResolver(Dictionary<string, string> mapa, Action<string, string>? avisarFaltante = null)
    {
        _mapa = mapa;
        _avisarFaltante = avisarFaltante;
    }

    /// <summary>Resolver sin filas: devuelve null; el builder aplica la política de cada mapping.</summary>
    public static CrosswalkResolver Vacio { get; } =
        new(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

    /// <summary>True si no hay ninguna equivalencia cargada.</summary>
    public bool EstaVacio => _mapa.Count == 0;

    /// <summary>
    /// Carga el resolver para el tenant del paso, sólo si alguna mapping usa el token <c>xlate:</c>
    /// (evita dos queries por paso en interfaces que no lo usan). Las filas se acotan al tenant
    /// destino (<paramref name="tenantPaso"/>; '' cuando el paso no es tenant-scoped) y a las vigentes.
    /// </summary>
    public static async Task<CrosswalkResolver> CargarAsync(
        IRepository repo, IEnumerable<TransformMapping> mappings, string? tenantPaso,
        CancellationToken ct = default, Action<string, string>? avisarFaltante = null)
    {
        var usanXlate = mappings.Any(m =>
            (m.Transformacion ?? string.Empty).Trim()
                .StartsWith("xlate:", StringComparison.OrdinalIgnoreCase));
        if (!usanXlate) return Vacio;

        var tenantKey = tenantPaso ?? string.Empty;
        var dominios      = await repo.GetCatalogoDominiosAsync(ct);
        var equivalencias = await repo.GetCodigoEquivalenciasAsync(tenantKey, soloVigentes: true, ct: ct);
        return Construir(dominios, equivalencias, avisarFaltante);
    }

    /// <summary>
    /// Construye el resolver a partir del diccionario de dominios (para resolver <c>DominioID → Codigo</c>)
    /// y las filas del crosswalk ya acotadas al tenant. Una fila cuyo dominio no existe se descarta.
    /// </summary>
    public static CrosswalkResolver Construir(
        IEnumerable<ConfigCatalogoDominio> dominios,
        IEnumerable<ConfigCodigoEquivalencia> equivalencias, Action<string, string>? avisarFaltante = null)
    {
        var codigoPorId = new Dictionary<int, string>();
        foreach (var d in dominios) codigoPorId[d.DominioID] = d.Codigo;

        var mapa = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var eq in equivalencias)
        {
            if (!eq.EsVigente || !codigoPorId.TryGetValue(eq.DominioID, out var codigo)) continue;
            mapa[Clave(codigo, eq.CampoLogico, eq.CodigoOrigen)] = eq.ValorDestino;
        }
        return new CrosswalkResolver(mapa, avisarFaltante);
    }

    private static string Clave(string dominio, string campoLogico, string? codigoOrigen) =>
        dominio + Separador + campoLogico + Separador + (codigoOrigen?.Trim() ?? string.Empty);

    /// <summary>
    /// Resuelve el <c>ValorDestino</c> para <c>(dominio, campoLogico, codigoOrigen)</c>, o <c>null</c>
    /// si no hay coincidencia; el caller decide según las políticas de equivalencia y ausencia.
    /// </summary>
    public string? Resolver(string dominio, string campoLogico, string? codigoOrigen)
    {
        if (_mapa.TryGetValue(Clave(dominio, campoLogico, codigoOrigen), out var valor)) return valor;
        // Una advertencia por campo y paso, sin volcar datos crudos de empleados al log.
        if (_avisarFaltante is not null && _avisados.Add(dominio + Separador + campoLogico))
            _avisarFaltante(dominio, campoLogico);
        return null;
    }
}
