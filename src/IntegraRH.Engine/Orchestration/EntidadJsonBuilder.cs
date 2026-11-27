using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using IntegraRH.Core.Interfaces;

namespace IntegraRH.Engine.Orchestration;

/// <summary>
/// Construye el JSON de salida de UNA entidad consolidada a partir de
/// Config_TransformMappings y las filas de staging del grupo. Es el corazón compartido
/// de los transforms (StagingToJson y Reconcile) para no duplicar la semántica.
///
/// Soporta, además del "valor desde campo de origen":
///   - Constantes: una mapping con ValorConstante no-nulo emite ese literal.
///   - Tipos JSON: Transformacion 'bool' | 'int' | 'number' | 'json' fuerza el nodo de
///     salida a booleano/entero/decimal/JSON crudo (Visma rechaza "true"/"5" como string).
///   - Transformación de valor: 'sfdate_mdyyyy_iso' | 'trim' | 'upper' | 'digits' |
///     'digits_dash' (ver Normalizacion).
///   - Value-lookup: 'map:CLAVE=VAL,CLAVE=VAL' traduce el valor de origen a otro literal
///     (case-insensitive en la clave de origen; si el destino es entero se emite como number).
///     Ej: gender del mediator de Visma exige enum numérico → 'map:M=1,F=2'.
///   - Arreglos: RutaDestino con segmento 'nombre[]' agrupa todos los campos de ese prefijo
///     en UN único elemento del array (p. ej. documents[]: idType, number, main, idCountry).
///   - Guardián de arreglo: RutaDestino 'nombre[]?campo' emite el arreglo SÓLO si el campo
///     guardián resolvió con valor. Sirve para bloques opcionales de una API que rechaza
///     mandarlos incompletos (p. ej. Visma: documents[] con documentIdentifier vacío →
///     400 DocumentIdentifierIsRequired; sin el bloque, el alta del familiar es válida).
///     El guardián se declara en una mapping del mismo arreglo y aplica a todas.
///
/// Incidencias (diseño 3.2): cada campo que no puede procesarse devuelve un
/// <see cref="IncidenciaMapping"/> con su motivo normalizado. Los consumidores (transforms)
/// los registran. El valor enviado no cambia salvo en los casos que bloquean la entidad.
/// </summary>
public static class EntidadJsonBuilder
{
    /// <summary>Arma el JsonObject de la entidad recorriendo las mappings por Orden.</summary>
    public static JsonObject ConstruirEntidad(
        IEnumerable<TransformMapping> mappings, IList<StagingRow> grupo,
        CrosswalkResolver? crosswalk = null)
    {
        var resultado = ConstruirValidada(mappings, grupo, crosswalk);
        if (resultado.Incidencias.Count > 0)
            throw new InvalidOperationException(string.Join("; ", resultado.Incidencias.Select(i => i.ToString())));
        return resultado.Entidad;
    }

    /// <summary>
    /// Bloqueo de un campo de la entidad (diseño 3.2). CampoDestino es el nombre del campo en el registro
    /// destino; Dominio y CampoLogico salen de la mapping; ValorCrudo es el dato de origen.
    /// </summary>
    public sealed record IncidenciaMapping(
        string CampoDestino, string? Dominio, string? CampoLogico, string ValorCrudo, string MotivoCodigo, string Detalle)
    {
        /// <summary>Texto legible "campo: motivo". Lo usan los logs y los mensajes de bloqueo.</summary>
        public override string ToString() => $"{CampoDestino}: {MotivoCodigo}";
    }

    /// <summary>
    /// Resultado del armado. <see cref="Incidencias"/> bloquean la entidad. <see cref="Informativas"/> se
    /// registran pero no bloquean: el valor enviado no cambia (diseño 3.2, T24 y T25, decisiones D4 y D5).
    /// </summary>
    public sealed record ResultadoEntidad(
        JsonObject Entidad, List<IncidenciaMapping> Incidencias, List<IncidenciaMapping> Informativas);

    /// <summary>Campo armado. Bloquea indica si su incidencia bloquea la entidad.</summary>
    private sealed record ResultadoCampo(
        JsonNode? Nodo, bool Omitir = false, IncidenciaMapping? Incidencia = null, bool Bloquea = false);

    /// <summary>Nodo armado. Bloquea indica si su incidencia bloquea la entidad (por defecto, no bloquea).</summary>
    private sealed record ResultadoNodo(JsonNode? Nodo, IncidenciaMapping? Incidencia = null, bool Bloquea = false);

    /// <summary>Construcción con incidencias por entidad, sin convertir datos inválidos en fallo global.</summary>
    public static ResultadoEntidad ConstruirValidada(
        IEnumerable<TransformMapping> mappings, IList<StagingRow> grupo, CrosswalkResolver? crosswalk = null)
    {
        var ordenadas = mappings.OrderBy(m => m.Orden).ToList();
        foreach (var mapping in ordenadas) mapping.ValidarPoliticas();
        var incidencias = new List<IncidenciaMapping>();
        var informativas = new List<IncidenciaMapping>();
        var evaluadas = new Dictionary<TransformMapping, ResultadoCampo>();
        ResultadoCampo Evaluar(TransformMapping m)
        {
            if (!evaluadas.TryGetValue(m, out var campo))
                evaluadas[m] = campo = ConstruirCampo(m, ValorFuente(m, grupo), crosswalk);
            return campo;
        }

        // Guardianes de arreglo ('documents[]?documentIdentifier'): se resuelven ANTES de armar
        // el JSON porque el campo guardián puede venir DESPUÉS del resto del arreglo en Orden.
        // Se declara una vez por arreglo y aplica a todas sus mappings.
        var guardianes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var m in ordenadas)
        {
            var (_, rutaArreglo, guardian) = PartirRuta(m.RutaDestino);
            if (rutaArreglo is not null && guardian is not null)
                guardianes.TryAdd(rutaArreglo, guardian);
        }
        var emiteArreglo = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var (rutaArreglo, campoGuardian) in guardianes)
        {
            var declarante = ordenadas.FirstOrDefault(m =>
                string.Equals(PartirRuta(m.RutaDestino).RutaArreglo, rutaArreglo, StringComparison.Ordinal) &&
                string.Equals(m.CampoDestino, campoGuardian, StringComparison.OrdinalIgnoreCase));

            // Sin mapping para el guardián no hay nada que evaluar: se emite (comportamiento
            // histórico) para no vaciar un bloque por un nombre mal escrito en la config.
            var resultadoGuardian = declarante is null ? null : Evaluar(declarante);
            emiteArreglo[rutaArreglo] = resultadoGuardian is null
                || (resultadoGuardian.Incidencia is not null && resultadoGuardian.Bloquea)
                || (!resultadoGuardian.Omitir && !EsVacio(resultadoGuardian.Nodo));
        }

        var raiz = new JsonObject();
        foreach (var m in ordenadas)
        {
            var (ruta, rutaArreglo, _) = PartirRuta(m.RutaDestino);
            if (rutaArreglo is not null
                && emiteArreglo.TryGetValue(rutaArreglo, out var emite) && !emite)
                continue; // arreglo opcional sin dato: no se emite ninguno de sus campos

            var campo = Evaluar(m);
            if (campo.Incidencia is not null)
                (campo.Bloquea ? incidencias : informativas).Add(campo.Incidencia);
            if (!campo.Omitir) AsignarEnRuta(raiz, ruta, m.CampoDestino, campo.Nodo);
        }
        return new ResultadoEntidad(raiz, incidencias, informativas);
    }

    private static ResultadoCampo ConstruirCampo(TransformMapping m, string? fuente, CrosswalkResolver? crosswalk)
    {
        if (m.TratamientoVacio == "LEGACY" && !m.ExigirEquivalencia)
            return Desde(ConstruirNodo(m, fuente, crosswalk));
        var raw = m.ValorConstante ?? fuente;
        var transformacion = m.Transformacion?.Trim() ?? "";
        string? dominio = null;
        if (transformacion.StartsWith("xlate:", StringComparison.OrdinalIgnoreCase))
        {
            var partes = transformacion[6..].Split(':');
            if (partes.Length != 2 || partes.Any(string.IsNullOrWhiteSpace))
                throw new InvalidOperationException($"Mapping '{m.CampoDestino}': xlate requiere dominio y campo lógico.");
            dominio = partes[0].Trim();
            var traducido = crosswalk?.Resolver(dominio, partes[1].Trim(), raw);
            if (traducido is not null)
                return new(long.TryParse(traducido, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numero)
                    ? JsonValue.Create(numero) : JsonValue.Create(traducido));
            if (!string.IsNullOrWhiteSpace(raw) && m.ExigirEquivalencia)
                return new(null, Incidencia: Incidencia(m, dominio, "SIN_EQUIVALENCIA", raw, "equivalencia ausente o inactiva"), Bloquea: true);
        }
        if (string.IsNullOrWhiteSpace(raw))
        {
            switch (m.TratamientoVacio)
            {
                case "OMITIR": return new(null, Omitir: true);
                case "NULL": return new(null);
                case "BLOQUEAR":
                    return new(null, Incidencia: Incidencia(m, dominio, "VALOR_ORIGEN_VACIO", string.Empty, "dato de origen ausente"), Bloquea: true);
            }
        }
        return Desde(ConstruirNodo(m, fuente, crosswalk));
    }

    private static ResultadoCampo Desde(ResultadoNodo nodo) =>
        new(nodo.Nodo, Incidencia: nodo.Incidencia, Bloquea: nodo.Bloquea);

    /// <summary>Valida presencia sobre el JSON final, sin volver a transformar sus valores.</summary>
    /// <param name="yaReportados">
    /// Incidencias que el armado ya registró para esta entidad. Un campo obligatorio cuya causa ya está
    /// reportada (por ejemplo, un xlate sin equivalencia) no genera una segunda fila (diseño R5-6).
    /// </param>
    public static List<IncidenciaMapping> ValidarObligatorios(
        JsonNode? entidad, IEnumerable<TransformMapping> mappings, IEnumerable<IncidenciaMapping>? yaReportados = null)
    {
        var reportados = (yaReportados ?? Enumerable.Empty<IncidenciaMapping>())
            .Select(i => i.CampoDestino)
            .ToHashSet(StringComparer.Ordinal);
        var errores = new List<IncidenciaMapping>();
        foreach (var m in mappings.Where(m => m.EsObligatorio))
        {
            var (ruta, _, _) = PartirRuta(m.RutaDestino);
            var completa = string.IsNullOrWhiteSpace(ruta) ? m.CampoDestino : ruta + "." + m.CampoDestino;
            var segmentos = completa.Split('.', StringSplitOptions.RemoveEmptyEntries);
            if (TieneValor(entidad, segmentos, 0)) continue;
            if (reportados.Contains(m.CampoDestino)) continue;
            errores.Add(new IncidenciaMapping(
                m.CampoDestino, DominioDe(m), CampoLogicoDe(m), string.Empty,
                "OBLIGATORIO_VACIO", $"campo obligatorio vacío: {completa}"));
        }
        return errores.DistinctBy(e => e.Detalle).ToList();
    }

    private static bool TieneValor(JsonNode? nodo, string[] segmentos, int posicion)
    {
        if (posicion == segmentos.Length)
        {
            if (EsVacio(nodo)) return false;
            if (nodo is JsonValue valor && valor.TryGetValue<string>(out var texto) &&
                texto.Contains("{{", StringComparison.Ordinal)) return false;
            return nodo switch { JsonArray a => a.Count > 0, JsonObject o => o.Count > 0, _ => true };
        }
        if (nodo is not JsonObject objeto) return false;
        var segmento = segmentos[posicion];
        if (segmento.EndsWith("[]", StringComparison.Ordinal))
            return objeto[segmento[..^2]] is JsonArray arreglo && arreglo.Count > 0 &&
                arreglo.All(elemento => TieneValor(elemento, segmentos, posicion + 1));
        return TieneValor(objeto[segmento], segmentos, posicion + 1);
    }

    /// <summary>
    /// Valor de origen de una mapping: primera fila del grupo que pertenezca al endpoint de
    /// origen (el transform Reconcile reordena el grupo para que la fila preferida quede primera).
    /// Null cuando la mapping es una constante o el campo no está en la fila.
    /// </summary>
    private static string? ValorFuente(TransformMapping m, IList<StagingRow> grupo)
    {
        if (m.ValorConstante is not null) return null;
        var filaOrigen = grupo.FirstOrDefault(f => f.EndpointID == m.EndpointIDOrigen);
        return filaOrigen is not null && filaOrigen.Campos.TryGetValue(m.NombreCampoOrigen, out var v)
            ? v
            : null;
    }

    /// <summary>
    /// Separa la ruta de destino de su guardián de arreglo opcional:
    /// 'documents[]?documentIdentifier' → Ruta='documents[]', RutaArreglo='documents[]',
    /// Guardián='documentIdentifier'. Sin '[]?' devuelve la ruta intacta y los otros dos null.
    /// La ruta devuelta es la que usa <see cref="AsignarEnRuta"/> (sin el sufijo de guardián).
    /// </summary>
    private static (string? Ruta, string? RutaArreglo, string? Guardian) PartirRuta(string? ruta)
    {
        if (string.IsNullOrWhiteSpace(ruta) || !ruta.Contains("[]?", StringComparison.Ordinal))
            return (ruta, null, null);

        var segmentos = ruta.Split('.');
        string? rutaArreglo = null, guardian = null;
        for (int i = 0; i < segmentos.Length; i++)
        {
            var idx = segmentos[i].IndexOf("[]?", StringComparison.Ordinal);
            if (idx < 0) continue;

            var campo = segmentos[i][(idx + 3)..].Trim();
            if (campo.Length > 0)
            {
                segmentos[i] = segmentos[i][..(idx + 2)]; // 'nombre[]'
                rutaArreglo = string.Join('.', segmentos, 0, i + 1);
                guardian = campo;
            }
        }
        return (string.Join('.', segmentos), rutaArreglo, guardian);
    }

    /// <summary>Un nodo sin dato: null o string vacío/solo espacios. Los números y booleanos
    /// (incluido <c>false</c>/<c>0</c>) SÍ son valor y no se consideran vacíos.</summary>
    private static bool EsVacio(JsonNode? nodo) =>
        nodo is null
        || (nodo is JsonValue v && v.TryGetValue<string>(out var s) && string.IsNullOrWhiteSpace(s));

    /// <summary>
    /// Resuelve el nodo JSON de una mapping: constante > valor de origen, y aplica el
    /// tipo/transformación declarada en Transformacion. Devuelve también la incidencia cuando el
    /// valor no se puede convertir (el valor enviado no cambia).
    /// </summary>
    private static ResultadoNodo ConstruirNodo(
        TransformMapping m, string? valorFuente, CrosswalkResolver? crosswalk)
    {
        var raw   = m.ValorConstante ?? valorFuente;
        var tok   = (m.Transformacion ?? string.Empty).Trim().ToLowerInvariant();

        switch (tok)
        {
            case "bool":
                return new(raw is null ? null : JsonValue.Create(EsVerdad(raw)));

            case "int":
                if (string.IsNullOrWhiteSpace(raw)) return new(null);
                return long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)
                    ? new(JsonValue.Create(l))
                    // No parseable: no romper, dejar como string, e informar (D5).
                    : new(JsonValue.Create(raw), Incidencia(m, null, "VALOR_INVALIDO", raw, "entero no convertible: se envía el valor sin cambio"));

            case "number":
                if (string.IsNullOrWhiteSpace(raw)) return new(null);
                return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
                    ? new(JsonValue.Create(d))
                    : new(JsonValue.Create(raw), Incidencia(m, null, "VALOR_INVALIDO", raw, "número no convertible: se envía el valor sin cambio"));

            case "json":
                // crudo: permite un objeto/array literal en ValorConstante.
                if (raw is null) return new(null);
                try { return new(JsonNode.Parse(raw)); }
                catch (JsonException)
                {
                    return new(null, Incidencia(m, null, "VALOR_INVALIDO", raw, "JSON inválido"));
                }

            case var t when t.StartsWith("map:", StringComparison.Ordinal):
                // value-lookup: 'map:M=1,F=2' → traduce raw al literal del par coincidente.
                // Se toma del Transformacion original (no del tok en minúsculas) para conservar
                // el casing de los valores destino; la clave de origen se compara case-insensitive.
                return AplicarMapa(raw, (m.Transformacion ?? string.Empty).Trim().Substring(4), m);

            case var t when t.StartsWith("xlate:", StringComparison.Ordinal):
                // crosswalk de traducción: 'xlate:<dominio>:<campoLogico>' → traduce raw contra el
                // crosswalk del tenant (pre-resuelto en CrosswalkResolver). Se toma del Transformacion
                // original por el casing del dominio/campo.
                return AplicarXlate(raw, (m.Transformacion ?? string.Empty).Trim().Substring(6), crosswalk);

            default:
                // 'sfdate_mdyyyy_iso' | 'trim' | 'upper' | 'digits' | 'digits_dash' | vacío (tal cual) → string.
                var s = Normalizacion.AplicarTransformacion(raw, tok.Length == 0 ? null : tok);
                return new(s is null ? null : JsonValue.Create(s));
        }
    }

    /// <summary>
    /// Asigna un nodo en el JSON respetando rutas anidadas y segmentos de arreglo ('nombre[]').
    /// 'person.name' + campo 'id' → { "person": { "name": { "id": ... } } }
    /// 'documents[]' + campo 'number' → { "documents": [ { "number": ... } ] }
    /// Todos los campos que comparten un prefijo de arreglo caen en el PRIMER elemento.
    /// </summary>
    private static void AsignarEnRuta(JsonObject raiz, string? rutaDestino, string campo, JsonNode? valor)
    {
        JsonObject nodo = raiz;
        if (!string.IsNullOrWhiteSpace(rutaDestino))
        {
            foreach (var seg in rutaDestino.Split('.', StringSplitOptions.RemoveEmptyEntries))
            {
                if (seg.EndsWith("[]"))
                {
                    var nombre = seg[..^2];
                    if (nodo[nombre] is not JsonArray arr)
                    {
                        arr = new JsonArray();
                        nodo[nombre] = arr;
                    }
                    if (arr.Count == 0 || arr[0] is not JsonObject elem0)
                        arr.Add(new JsonObject());
                    nodo = (JsonObject)arr[0]!;
                }
                else
                {
                    if (nodo[seg] is not JsonObject hijo)
                    {
                        hijo = new JsonObject();
                        nodo[seg] = hijo;
                    }
                    nodo = hijo;
                }
            }
        }
        nodo[campo] = valor;
    }

    /// <summary>
    /// Value-lookup declarativo para 'map:K1=V1,K2=V2'. Compara el valor de origen (trim,
    /// case-insensitive) contra cada clave; si el destino es entero lo emite como number JSON
    /// (Visma mediator espera enum numérico), si no como string. Sin coincidencia deja el valor
    /// crudo y registra SIN_EQUIVALENCIA (decisión D4: el mapa no pasa por el crosswalk, así que la
    /// fila no ofrece "crear equivalencia").
    /// Un origen nulo se trata como clave vacía, de modo que un par con clave vacía ('...,=V')
    /// actúa de default para valores ausentes/vacíos. Si el spec no declara clave vacía, el nulo
    /// sigue devolviendo null sin incidencia (comportamiento histórico).
    /// </summary>
    private static ResultadoNodo AplicarMapa(string? raw, string spec, TransformMapping m)
    {
        var clave = raw?.Trim() ?? string.Empty;
        foreach (var par in spec.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = par.Split('=', 2);
            if (kv.Length == 2 &&
                string.Equals(kv[0].Trim(), clave, StringComparison.OrdinalIgnoreCase))
            {
                var val = kv[1].Trim();
                return new(long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
                    ? JsonValue.Create(n)
                    : JsonValue.Create(val));
            }
        }
        if (raw is null) return new(null);
        var incidencia = string.IsNullOrWhiteSpace(raw)
            ? null
            : Incidencia(m, null, "SIN_EQUIVALENCIA", raw, "valor sin coincidencia en el mapa map: revisar la configuración del mapping");
        return new(JsonValue.Create(raw), incidencia);
    }

    /// <summary>
    /// Value-lookup contra el crosswalk para 'xlate:&lt;dominio&gt;:&lt;campoLogico&gt;'. Traduce el valor
    /// de origen al <c>ValorDestino</c> de la fila del crosswalk del tenant (ver <see cref="CrosswalkResolver"/>).
    /// Sin coincidencia —o sin resolver cargado— deja el valor crudo y NO registra incidencia: la
    /// política la decide la mapping (ExigirEquivalencia=0, decisión A6). Si el destino es entero lo emite
    /// como number JSON, si no como string. Un origen nulo se trata como clave vacía.
    /// </summary>
    private static ResultadoNodo AplicarXlate(string? raw, string spec, CrosswalkResolver? crosswalk)
    {
        // spec = '<dominio>:<campoLogico>'; Split con límite 2 deja el campoLogico intacto tras el primer ':'.
        var partes      = spec.Split(':', 2);
        var dominio     = partes[0].Trim();
        var campoLogico = partes.Length > 1 ? partes[1].Trim() : string.Empty;

        var traducido = crosswalk?.Resolver(dominio, campoLogico, raw);
        if (traducido is null) return new(raw is null ? null : JsonValue.Create(raw));
        return new(long.TryParse(traducido, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? JsonValue.Create(n)
            : JsonValue.Create(traducido));
    }

    /// <summary>Construye una incidencia de la mapping. Dominio y CampoLogico salen de la mapping (diseño 3.2).</summary>
    private static IncidenciaMapping Incidencia(
        TransformMapping m, string? dominio, string motivoCodigo, string valorCrudo, string detalle) =>
        new(m.CampoDestino, dominio ?? DominioDe(m), CampoLogicoDe(m), valorCrudo, motivoCodigo, detalle);

    /// <summary>
    /// Dominio de la incidencia: el de la traducción xlate si la hay; si no, el primer segmento de
    /// RutaDestino sin el sufijo de arreglo; y si la ruta está vacía, CampoDestino (diseño 3.2).
    /// </summary>
    private static string DominioDe(TransformMapping m)
    {
        var t = (m.Transformacion ?? string.Empty).Trim();
        if (t.StartsWith("xlate:", StringComparison.OrdinalIgnoreCase))
        {
            var partes = t[6..].Split(':');
            if (partes.Length > 0 && !string.IsNullOrWhiteSpace(partes[0])) return partes[0].Trim();
        }
        var (ruta, _, _) = PartirRuta(m.RutaDestino);
        var primero = (ruta ?? string.Empty).Split('.', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(primero)) return primero.Replace("[]", string.Empty).Trim();
        return m.CampoDestino;
    }

    /// <summary>Campo lógico de la traducción xlate ('xlate:dominio:campoLogico' → campoLogico). Null si no hay xlate.</summary>
    private static string? CampoLogicoDe(TransformMapping m)
    {
        var t = (m.Transformacion ?? string.Empty).Trim();
        if (!t.StartsWith("xlate:", StringComparison.OrdinalIgnoreCase)) return null;
        var partes = t[6..].Split(':');
        return partes.Length > 1 && !string.IsNullOrWhiteSpace(partes[1]) ? partes[1].Trim() : null;
    }

    private static bool EsVerdad(string? valor) =>
        valor?.Trim().ToLowerInvariant() is "1" or "true" or "yes" or "si" or "sí";
}
