using System.Globalization;
using System.Text.RegularExpressions;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;

namespace IntegraRH.Engine.Orchestration;

/// <summary>
/// Resuelve los placeholders de BodyTemplate y URLs de un endpoint inbound.
///
/// Estáticos/relativos (se calculan en cada request):
///   {{startDate}} / {{endDate}}          → ayer / hoy, formato yyyyMMdd
///   {{startDateTime}} / {{endDateTime}}  → ayer / hoy, formato yyyyMMddHHmmss
///                                          (GeoVictoria ListActivityPunch exige 14 dígitos)
///   {{page}} / {{pageSize}}              → página actual / TamanoPagina
///
/// (El descubrimiento incremental ya NO usa placeholder: es configuración estructurada del
///  endpoint —campo+tipo+operador— y PaginationEngine genera el $filter. Ver CheckpointValue.)
///
/// Dinámico entre endpoints:
///   {{collect:&lt;endpointID&gt;:&lt;campo&gt;[@&lt;directiva&gt;][|&lt;campoFiltro&gt;=&lt;valor&gt;][;&lt;campoFiltro&gt;=&lt;valor&gt;...]}}
///     → valores DISTINCT del campo mapeado en el ÚLTIMO lote de staging del endpoint
///       origen, unidos por coma. Filtros opcionales combinados con AND; operadores:
///       =  !=  ~= (contiene)  >  >=  <  <=  in (lista separada por comas).
///       Directiva de salida (opcional, pegada al campo con '@'):
///         @quote  → cada valor entre comillas simples y con ' escapado como '' (literal
///                   OData v2 para in (...)). Sin ella el join es RAW (default histórico,
///                   requerido por cuerpos JSON; no cambiar).
///         @oreq:<campo>  → OR de eq del OData v2: '<campo> eq "'v1'" or <campo> eq "'v2'"'
///                   (SSFF v2 RECHAZA 'campo in (...)', que es operador v4). <campo> es la
///                   propiedad destino del filtro (puede diferir del campo coleccionado); los
///                   valores se citan igual que @quote. Sin paréntesis externos: la plantilla
///                   provee el agrupamiento si se combina con otros AND. 0 valores → aborta.
///                   Ej: $filter={{collect:30:relatedPersonIdExternal@oreq:personIdExternal}}
///                     → personIdExternal eq '6357_d1' or personIdExternal eq '6357_d2'
///         @alta:<epDestino>[:<campoLegajo>]  → FALLBACK cuando el snapshot da 0 valores: en vez
///                   de abortar, toma el id de la ULTIMA alta (outbound ENVIADO) a <epDestino>
///                   cuyo campo de cuerpo <campoLegajo> (default 'fileNumber') coincida con el
///                   valor de ese mismo filtro en el collect. Sirve para leer los SUBDOMINIOS de
///                   un legajo NUEVO ya creado por el alta del empleado en la MISMA corrida (el
///                   snapshot aún no lo trae). Si tampoco hay alta previa, sigue fallando alto.
///                   Ej: {{collect:16:IdEmployee@alta:21:fileNumber|fileNumber={{param:empleado}}}}
///       Ej: {{collect:16:employeeId|jobCategory=Chofer}}
///       Ej: {{collect:16:employeeId|jobCategory in Chofer,Móvil;name~=María}}
///       Ej: {{collect:30:personIdExternal@quote}}  → '6357_d1','6357_d2' (para in (...))
///
/// Por corrida (inyección a demanda desde el disparo manual):
///   {{param:&lt;clave&gt;}}  → valor provisto por IntegrationContext.Parametros (crudo, sin citar).
///       El disparo manual guarda {clave:valor} en Config_Interfaces.ParametrosEjecucion; el
///       Orchestrator lo carga al abrir el lote. Clave ausente → aborta (falla alto).
///       El valor debe casar ^[A-Za-z0-9_.\-]+$ (ids tipo 103310, 6357_d1); caracteres como
///       ' " & espacio u otros se rechazan para impedir inyección de filtro OData/URL.
///       Ej: $filter=personIdExternal eq '{{param:empleado}}'
///
/// Si un {{collect}} no produce valores, el request se aborta con error claro
/// (mejor fallar que enviar una lista vacía que la API rechaza o, peor, ignora).
/// </summary>
public static class TemplateResolver
{
    private static readonly Regex CollectRx = new(
        @"\{\{\s*collect:([^}]+)\}\}",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // {{param:clave}} → valor de corrida provisto por IntegrationContext.Parametros.
    private static readonly Regex ParamRx = new(
        @"\{\{\s*param:\s*([A-Za-z_][A-Za-z0-9_]*)\s*\}\}",
        RegexOptions.Compiled);

    // Allowlist v1 de caracteres del valor de un {{param}}: ids seguros para OData/URL.
    private static readonly Regex ParamValorRx = new(
        @"^[A-Za-z0-9_.\-]+$", RegexOptions.Compiled);

    // Valor centinela para el predicado "sin coincidencias" cuando un collect con directiva
    // @oreq/@quote no trae valores en el lote en curso: el filtro resultante no puede casar
    // con ningún registro real (el prefijo lo vuelve inalcanzable) y el paso devuelve 0 filas
    // en vez de abortar el lote o, peor, reciclar valores de un lote anterior.
    private const string CollectVacio = "__integrarh_collect_vacio__";

    /// <summary>Resuelve todos los placeholders (estáticos + param + collect) de una plantilla.</summary>
    public static async Task<string> ResolverAsync(
        string template, ConfigEndpoint endpoint, int paginaActual,
        IRepository repo, IReadOnlyDictionary<string, string>? parametros = null,
        CancellationToken ct = default, long? loteActual = null)
    {
        var hoy = DateTime.Now;
        var resuelto = template
            .Replace("{{startDate}}",   hoy.AddDays(-1).ToString("yyyyMMdd"))
            .Replace("{{endDate}}",     hoy.ToString("yyyyMMdd"))
            .Replace("{{startDateTime}}", hoy.AddDays(-1).ToString("yyyyMMddHHmmss"))
            .Replace("{{endDateTime}}", hoy.ToString("yyyyMMddHHmmss"))
            .Replace("{{page}}",        paginaActual.ToString())
            .Replace("{{pageSize}}",    (endpoint.TamanoPagina ?? 100).ToString());

        // {{param:clave}} desde los parámetros de corrida (falla alto si falta la clave).
        resuelto = ResolverParametros(resuelto, parametros);

        return await ResolverCollectAsync(resuelto, repo, ct, loteActual);
    }

    /// <summary>
    /// Reemplaza los <c>{{param:clave}}</c> por su valor crudo desde <paramref name="parametros"/>.
    /// Aborta si falta la clave o si el valor trae caracteres fuera de la allowlist (inyección).
    /// Sin placeholders param es no-op (devuelve la plantilla tal cual).
    /// </summary>
    public static string ResolverParametros(string template, IReadOnlyDictionary<string, string>? parametros)
    {
        if (string.IsNullOrEmpty(template) || !template.Contains("param:", StringComparison.OrdinalIgnoreCase))
            return template;

        var errores = new List<string>();
        var resultado = template;

        foreach (Match m in ParamRx.Matches(template))
        {
            var clave = m.Groups[1].Value;
            string? valor;
            if (parametros is null || !parametros.TryGetValue(clave, out valor))
            {
                errores.Add($"falta el valor del parámetro '{{{{param:{clave}}}}}' (¿el disparo a demanda lo provee?)");
                continue;
            }
            if (!ParamValorRx.IsMatch(valor))
            {
                errores.Add($"valor inválido para '{{{{param:{clave}}}}}': solo se permiten letras, dígitos, '_', '.' y '-'.");
                continue;
            }
            resultado = resultado.Replace(m.Value, valor);
        }

        if (errores.Count > 0)
            throw new InvalidOperationException(
                $"No se pudo resolver {{{{param}}}} en la plantilla: {string.Join(" | ", errores)}");

        return resultado;
    }

    /// <summary>
    /// Resuelve únicamente los placeholders {{collect:...}} (para URLs ya armadas).
    /// Si se informa <paramref name="loteActual" />, la lectura de staging se acota al lote de la
    /// corrida en curso: un endpoint origen que devolvió 0 filas AHORA no recicla valores de un
    /// lote anterior (collect obsoleto).
    /// </summary>
    public static async Task<string> ResolverCollectAsync(
        string template, IRepository repo, CancellationToken ct = default, long? loteActual = null)
    {
        if (string.IsNullOrEmpty(template) || !template.Contains("collect:", StringComparison.OrdinalIgnoreCase))
            return template;

        // Regex solo coincide con placeholders completos; si uno falla, abortamos todo
        // el request con el mensaje del primer error.
        var errores = new List<string>();

        // EvalMatch no soporta async: coleccionamos los matches, resolvemos y reemplazamos.
        var matches = CollectRx.Matches(template);
        var resultado = template;

        foreach (Match m in matches)
        {
            var spec = m.Groups[1].Value; // "16:employeeId|jobCategory=Chofer"
            string reemplazo;
            try
            {
                var (epID, campo, filtros, quote, oreqCampo, alta) = Parsear(spec);
                var valores = await repo.GetStagingFieldValuesAsync(epID, campo, filtros, ct, loteActual);

                if (valores.Count == 0)
                {
                    // Fallback @alta:<ep> solo si el collect lo declara y hay un filtro de igualdad
                    // sobre el campo de legajo que identifique AL empleado (no a cualquier alta):
                    // el empleado puede ser NUEVO en esta corrida y aún no estar en el snapshot,
                    // pero ya creado por el alta outbound que corrió en un paso anterior.
                    var legajo = alta is null
                        ? null
                        : filtros?.FirstOrDefault(f => f.Op == "=" &&
                            string.Equals(f.Campo, alta.Value.CampoLegajo, StringComparison.OrdinalIgnoreCase)).Valor;
                    var idAlta = (alta is null || string.IsNullOrEmpty(legajo))
                        ? null
                        : await repo.ObtenerIdDesdeAltaAsync(alta.Value.Endpoint, alta.Value.CampoLegajo, legajo!, ct);

                    if (string.IsNullOrEmpty(idAlta))
                    {
                        // Fallback @alta DECLARADO pero la alta aún no está ENVIADA: típico de una
                        // SIMULACIÓN de un legajo NUEVO (el create no corrió, así que el id de Visma
                        // no existe todavía). Excepción específica para que el orquestador, en modo
                        // simulación, pueda OMITIR el paso dependiente sin abortar el lote.
                        if (alta is not null)
                            throw new AltaIdPendienteException(
                                $"{{{{collect:{spec}}}}}: el fallback @alta:{alta.Value.Endpoint} no encontró " +
                                $"una alta ENVIADA del legajo (id de Visma aún no generado).");

                        // Sin @alta y con directiva de filtro OData, 0 valores NO es un error de
                        // configuración: el origen no trajo nada para este legajo/lote (ej. ep30 sin
                        // relaciones). Se emite un predicado inalcanzable para que el paso responda
                        // 0 filas en vez de abortar el lote. RAW (cuerpos JSON) mantiene el throw:
                        // una lista vacía rompería el formato del cuerpo.
                        if (oreqCampo is not null)
                        {
                            resultado = resultado.Replace(m.Value, $"{oreqCampo} eq '{CollectVacio}'");
                            continue;
                        }
                        if (quote)
                        {
                            resultado = resultado.Replace(m.Value, $"'{CollectVacio}'");
                            continue;
                        }

                        // I3 (diseño 3.9): la colección vacía se distingue para registrar COLECCION_VACIA.
                        throw new IntegraRH.Core.Exceptions.ColeccionVaciaException(
                            $"{{{{collect:{spec}}}}} no encontró valores (¿el endpoint {epIDDe(spec)} ya ejecutó su paso inbound en este lote?)");
                    }

                    // El id del alta es un scalar: va crudo (sin @quote/@oreq), igual que un collect
                    // de a un valor en una ruta o un cuerpo.
                    resultado = resultado.Replace(m.Value, idAlta!);
                    continue;
                }

                // @oreq:<campo> → OR de eq del OData v2 (cada literal entrecomillado con ' → '').
                // @quote → literales OData v2 ('a','b'). Sin directiva se conserva el join RAW
                // (default: cuerpos JSON de GeoVictoria).
                reemplazo = oreqCampo is not null
                    ? string.Join(" or ", valores.Select(v => $"{oreqCampo} eq '{v.Replace("'", "''")}'"))
                    : quote
                        ? string.Join(",", valores.Select(v => "'" + v.Replace("'", "''") + "'"))
                        : string.Join(",", valores);
            }
            catch (Exception ex) when (ex is not AltaIdPendienteException
                                       && ex is not IntegraRH.Core.Exceptions.ColeccionVaciaException
                                       && (ex is ArgumentException or InvalidOperationException))
            {
                // AltaIdPendienteException se excluye a propósito: debe propagarse con su tipo
                // (no envolverse en la InvalidOperationException genérica de abajo) para que el
                // orquestador la reconozca en simulación y OMITE el paso sin abortar el lote.
                errores.Add(ex.Message.Replace("{0}", epIDDe(spec)));
                continue;
            }

            resultado = resultado.Replace(m.Value, reemplazo);
        }

        if (errores.Count > 0)
            throw new InvalidOperationException(
                $"No se pudo resolver {{collect}} en la plantilla: {string.Join(" | ", errores)}");

        return resultado;
    }

    /// <summary>
    /// Parsea "16:employeeId@quote|campo=valor;campo2 in a,b;campo3~=texto".
    /// Operadores soportados: =  !=  ~= (contiene)  >  >=  <  <=  in (lista separada por comas).
    /// Directiva de salida (pegada al campo con '@'): @quote | @q → literales OData entrecomillados;
    /// @oreq:&lt;campo&gt; → OR de eq del OData v2 contra &lt;campo&gt; destino.
    /// </summary>
    internal static (int EndpointID, string Campo, List<(string Campo, string Op, string Valor)> Filtros, bool Quote, string? OreqCampo, (int Endpoint, string CampoLegajo)? Alta) Parsear(string spec)
    {
        var partes    = spec.Split('|', 2);
        var campoSpec = partes[0].Split(':', 2);

        if (campoSpec.Length != 2 ||
            !int.TryParse(campoSpec[0].Trim(), out var epID) || epID <= 0)
            throw new ArgumentException(
                $"Formato inválido '{{{{collect:{spec}}}}}'. Use collect:<endpointID>:<campo>[|campo=valor].");

        var campo = campoSpec[1].Trim();
        if (campo.Length == 0)
            throw new ArgumentException($"'{{{spec}}}': falta el nombre de campo.");

        // Directiva de salida opt-in: sufijo '@token' pegado al campo (antes de los filtros).
        // @quote/@q → literales OData. @oreq:<campo> → OR de eq del v2. Un '@' sin directiva
        // válida rompe (falla alto) para no malinterpretar en silencio un nombre de campo que
        // contenga '@'.
        bool quote = false;
        string? oreqCampo = null;
        (int Endpoint, string CampoLegajo)? alta = null;
        var at = campo.LastIndexOf('@');
        if (at >= 0)
        {
            var full  = campo[(at + 1)..].Trim();                 // "quote" | "oreq:personIdExternal"
            var colon = full.IndexOf(':');
            var nombre = (colon >= 0 ? full[..colon] : full).Trim().ToLowerInvariant();
            var arg    = colon >= 0 ? full[(colon + 1)..].Trim() : string.Empty;

            switch (nombre)
            {
                case "quote" or "q":
                    if (arg.Length > 0)
                        throw new ArgumentException(
                            $"'@{nombre}' no acepta argumento en '{{{{collect:{spec}}}}}'.");
                    quote = true;
                    break;
                case "oreq":
                    if (arg.Length == 0)
                        throw new ArgumentException(
                            $"'@oreq' necesita el campo destino: @oreq:<campo> en '{{{{collect:{spec}}}}}'.");
                    oreqCampo = arg;
                    break;
                case "alta":
                    if (arg.Length == 0)
                        throw new ArgumentException(
                            $"'@alta' necesita el endpoint destino de la alta: @alta:<epDestino>[:<campoLegajo>] en '{{{{collect:{spec}}}}}'.");
                    var altaParts = arg.Split(':', 2);
                    if (!int.TryParse(altaParts[0].Trim(), out var altaEp) || altaEp <= 0)
                        throw new ArgumentException(
                            $"'@alta' necesita un endpointID numérico: @alta:<epDestino> en '{{{{collect:{spec}}}}}'.");
                    alta = (altaEp,
                        altaParts.Length > 1 && altaParts[1].Trim().Length > 0 ? altaParts[1].Trim() : "fileNumber");
                    break;
                default:
                    throw new ArgumentException(
                        $"Directiva desconocida '@{nombre}' en '{{{{collect:{spec}}}}}'. Use @quote, @oreq:<campo> o @alta:<ep> (o quite el '@').");
            }

            campo = campo[..at].Trim();
            if (campo.Length == 0)
                throw new ArgumentException($"'{{{spec}}}': falta el nombre de campo antes de @{nombre}.");
        }

        var filtros = new List<(string, string, string)>();
        if (partes.Length > 1)
        {
            foreach (var par in partes[1].Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var m = OperadorRx.Match(par);
                if (!m.Success)
                    throw new ArgumentException(
                        $"Filtro inválido '{par.Trim()}' en '{{{{collect:{spec}}}}}'. " +
                        "Use campo=valor (operadores: = != ~= > >= < <= in).");

                var op = m.Value.Trim(); // ' IN ' → 'IN' → normalizado abajo
                if (op.Equals("in", StringComparison.OrdinalIgnoreCase)) op = "in";
                var campoF = par[..m.Index].Trim();
                var valorF = par[(m.Index + m.Length)..].Trim();
                if (campoF.Length == 0 || valorF.Length == 0)
                    throw new ArgumentException(
                        $"Filtro inválido '{par.Trim()}' en '{{{{collect:{spec}}}}}': campo y valor son obligatorios.");

                filtros.Add((campoF, op, valorF));
            }
        }

        return (epID, campo, filtros, quote, oreqCampo, alta);
    }

    // Operador de filtro: dos caracteres primero (>=, <=, !=, ~=), luego uno (>, <, =),
    // y por último 'in' entre espacios (insensible a mayúsculas).
    private static readonly Regex OperadorRx = new(
        @"(!=|>=|<=|~=|>|<|=|\s[iI][nN]\s+)",
        RegexOptions.Compiled);

    // Para el mensaje de error: extraer el endpointID del spec (o devolver el spec crudo).
    private static string epIDDe(string spec)
    {
        var id = spec.Split(':', 2)[0].Trim();
        return int.TryParse(id, out _) ? id : spec;
    }
}

/// <summary>
/// Se lanza cuando un <c>{{collect:...@alta:&lt;ep&gt;}}</c> declara el fallback al id generado por
/// un alta, pero ese alta aún no está <c>ENVIADA</c> (no hay <c>RespuestaDestino</c> de donde tomar
/// el id). Típico de una SIMULACIÓN (dry-run) de un legajo NUEVO: el create no se envió, así que
/// el id de Visma no existe todavía y los subdominios dependientes no son previsualizables.
/// El orquestador la captura en modo simulación para OMITIR el paso dependiente sin abortar el lote.
/// Hereda de <see cref="InvalidOperationException"/> para no cambiar el comportamiento fuera de simulación.
/// </summary>
public sealed class AltaIdPendienteException : InvalidOperationException
{
    public AltaIdPendienteException(string message) : base(message) { }
}
