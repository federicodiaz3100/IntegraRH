using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;

namespace IntegraRH.Engine.Orchestration;

/// <summary>Dato no disponible para esta operación; no equivale a configuración inválida.</summary>
public sealed class VariableNoDisponibleException(string nombre, string motivo, bool pendiente = true, string? codigoMotivo = null)
    : Exception($"Variable '{nombre}': {motivo}")
{
    public string Nombre { get; } = nombre;
    public bool Pendiente { get; } = pendiente;

    /// <summary>
    /// Código de MotivoIncidencia para el registro de incidencias (diseño 3.9). Null cuando el sitio
    /// de lanzamiento aún no lo asigna; el capturador usa DATO_PENDIENTE o VALOR_INVALIDO según Pendiente.
    /// </summary>
    public string? CodigoMotivo { get; } = codigoMotivo;
}

/// <summary>Resolver por invocación: no comparte valores ni ausencias entre pasos o corridas.</summary>
public sealed class InterfaceVariableResolver(IRepository repo, IntegrationContext ctx, string? tenantId)
{
    private static readonly Regex Tokens = new(
        @"\{\{(?:var:(?<nombre>[A-Za-z_][A-Za-z0-9_]*)|(?<nombre>idPerson|idEmployee))\}\}",
        RegexOptions.CultureInvariant);
    private static readonly Regex TokensRuta = new(@"(?<!\{)\{(?<nombre>[A-Za-z_][A-Za-z0-9_]*)\}(?!\})");
    private static readonly Regex TokensUrl = new(Tokens + "|" + TokensRuta);
    private static readonly Regex TokensCodificados = new(
        @"%7B%7B(?:var%3A[A-Za-z_][A-Za-z0-9_]*|idPerson|idEmployee)%7D%7D|%7B[A-Za-z_][A-Za-z0-9_]*%7D",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // UrlBuilder codifica los parámetros estáticos; se recupera solo la sintaxis de variables.
    internal static string NormalizarTokensUrl(string url)
    {
        // Decodificar solo para validar; los datos de la URL conservan su codificación original.
        ValidarTokens(Uri.UnescapeDataString(url));
        return TokensCodificados.Replace(url, m => Uri.UnescapeDataString(m.Value));
    }
    private List<ConfigInterfaceVariable>? _config;
    private readonly Dictionary<string, (string Texto, JsonNode Nodo)> _valores = new(StringComparer.OrdinalIgnoreCase);

    public static bool TieneVariables(string? texto) => texto is not null && Tokens.IsMatch(texto);

    private static void ValidarTokens(string? texto)
    {
        if (texto is null) return;
        var sinTokens = Tokens.Replace(texto, "");
        if (sinTokens.Contains("{{var:", StringComparison.OrdinalIgnoreCase)
            || sinTokens.Contains("{{idPerson", StringComparison.Ordinal)
            || sinTokens.Contains("{{idEmployee", StringComparison.Ordinal))
            throw new InvalidOperationException("Sintaxis de variable inválida; use {{var:nombre}} con un identificador simple.");
    }

    private async Task<(string Texto, JsonNode Nodo)> ResolverAsync(string nombre, CancellationToken ct)
    {
        if (_valores.TryGetValue(nombre, out var conocido)) return conocido;
        _config ??= await repo.GetInterfaceVariablesAsync(ctx.InterfaceID, ct);
        var candidatas = _config.Where(v => v.EsActivo && v.Nombre.Equals(nombre, StringComparison.OrdinalIgnoreCase)).ToList();
        if (candidatas.Count != 1)
            throw new InvalidOperationException($"Variable '{nombre}': debe existir una única configuración activa en la interfaz.");
        var variable = candidatas[0];
        variable.Validar();
        if (!ctx.Parametros.TryGetValue(variable.ParametroCorrelacion, out var correlacion) || string.IsNullOrWhiteSpace(correlacion))
            throw new InvalidOperationException($"Variable '{nombre}': falta el parámetro '{variable.ParametroCorrelacion}'.");
        var valores = await repo.GetVariableSnapshotAsync(ctx.InterfaceID, ctx.LoteID, tenantId, variable, correlacion, ct);
        if (valores.Count > 1)
            throw new VariableNoDisponibleException(nombre, "snapshot ambiguo: se exige una única fila.", false, "VARIABLE_AMBIGUA");
        var valor = valores.SingleOrDefault();
        if (string.IsNullOrWhiteSpace(valor) && variable.EndpointIDFallback is int fallback && !ctx.EsSimulacion)
        {
            var respuestas = ctx.RespuestasConfirmadas.Where(r =>
                r.InterfaceID == ctx.InterfaceID && r.LoteIDOrigen == ctx.LoteID && r.LoteIDEjecucion == ctx.LoteID &&
                r.EndpointID == fallback && string.Equals(r.TenantId, tenantId ?? string.Empty, StringComparison.Ordinal) &&
                LeerEscalar(r.PayloadJson, "$." + variable.CampoCorrelacionFallback) == correlacion).ToList();
            if (respuestas.Count > 1)
                throw new VariableNoDisponibleException(nombre, "hay varias respuestas de alta para la misma correlación.", false, "VARIABLE_AMBIGUA");
            if (respuestas.Count == 1)
                valor = LeerEscalar(respuestas[0].RespuestaJson, variable.RutaRespuestaFallback!);
        }
        if (variable.TipoDato == "FECHA" && string.IsNullOrWhiteSpace(valor))
            throw new VariableNoDisponibleException(nombre, "fecha vacía.", pendiente: false, codigoMotivo: "FECHA_VACIA");
        if (string.IsNullOrWhiteSpace(valor))
            throw new VariableNoDisponibleException(nombre, "dato pendiente; requiere una consulta o un alta confirmada de esta corrida.", codigoMotivo: "DATO_PENDIENTE");
        JsonNode nodo;
        if (variable.TipoDato == "INTEGER")
        {
            if (!long.TryParse(valor, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numero))
                throw new VariableNoDisponibleException(nombre, "el valor no es un entero válido.", false, "VALOR_INVALIDO");
            valor = numero.ToString(CultureInfo.InvariantCulture);
            nodo = JsonValue.Create(numero)!;
        }
        else if (variable.TipoDato == "FECHA")
        {
            var normalizada = Normalizacion.AplicarTransformacion(valor, "fecha_dia");
            if (normalizada is null)
                throw new VariableNoDisponibleException(nombre, "fecha no parseable.", pendiente: false, codigoMotivo: "VALOR_INVALIDO");
            valor = normalizada;
            nodo = JsonValue.Create(valor)!;
        }
        else nodo = JsonValue.Create(valor)!;
        _valores[nombre] = (valor, nodo);
        return (valor, nodo);
    }

    private static string? LeerEscalar(string json, string ruta)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var nodo = doc.RootElement;
            foreach (var propiedad in ruta.Split('.').Skip(1))
            {
                if (nodo.ValueKind != JsonValueKind.Object || !nodo.TryGetProperty(propiedad, out nodo)) return null;
            }
            return nodo.ValueKind switch
            {
                JsonValueKind.String => nodo.GetString(),
                JsonValueKind.Number => nodo.GetRawText(),
                _ => null
            };
        }
        catch (JsonException) { return null; }
    }

    /// <summary>JSON tipado y variables de ruta crudas; el dispatcher las codifica una sola vez.</summary>
    public async Task<(string Json, string? PathVariables)> ResolverJsonAsync(
        string json, string? rutaDestino = null, CancellationToken ct = default)
    {
        var variablesRuta = new Dictionary<string, string>(StringComparer.Ordinal);
        if (rutaDestino is not null) rutaDestino = NormalizarTokensUrl(rutaDestino);
        ValidarTokens(json);
        ValidarTokens(rutaDestino);
        if (!TieneVariables(json) && !TieneVariables(rutaDestino) &&
            (rutaDestino is null || !TokensRuta.IsMatch(rutaDestino))) return (json, null);
        var raiz = JsonNode.Parse(json);
        async Task<JsonNode?> Visitar(JsonNode? nodo)
        {
            if (nodo is JsonObject objeto)
            {
                foreach (var par in objeto.ToList())
                {
                    if (TieneVariables(par.Key))
                        throw new InvalidOperationException("Las variables JSON se admiten en valores, no en nombres de propiedades.");
                    var nuevo = await Visitar(par.Value);
                    if (!ReferenceEquals(nuevo, par.Value)) objeto[par.Key] = nuevo;
                }
            }
            else if (nodo is JsonArray arreglo)
            {
                for (int i = 0; i < arreglo.Count; i++)
                {
                    var nuevo = await Visitar(arreglo[i]);
                    if (!ReferenceEquals(nuevo, arreglo[i])) arreglo[i] = nuevo;
                }
            }
            else if (nodo is JsonValue v && v.TryGetValue<string>(out var texto))
            {
                var coincidencias = Tokens.Matches(texto);
                foreach (Match m in coincidencias)
                {
                    var nombre = m.Groups["nombre"].Value;
                    var valor = await ResolverAsync(nombre, ct);
                    variablesRuta[nombre] = valor.Texto;
                    if (m.Value == texto) return valor.Nodo.DeepClone();
                }
                if (coincidencias.Count > 0)
                    return JsonValue.Create(Tokens.Replace(texto, m => _valores[m.Groups["nombre"].Value].Texto));
            }
            return nodo;
        }
        raiz = await Visitar(raiz);
        if (rutaDestino is not null)
        {
            if (TokensUrl.IsMatch(rutaDestino) && rutaDestino.Contains("://", StringComparison.Ordinal))
                ValidarUbicacionUrl(rutaDestino);
            foreach (Match m in TokensUrl.Matches(rutaDestino))
            {
                var nombre = m.Groups["nombre"].Value;
                variablesRuta[nombre] = (await ResolverAsync(nombre, ct)).Texto;
            }
        }
        return (raiz?.ToJsonString() ?? "null", variablesRuta.Count == 0 ? null : JsonSerializer.Serialize(variablesRuta));
    }

    /// <summary>Solo variables en segmentos de ruta o valores de query; nunca en la autoridad.</summary>
    public async Task<string> ResolverUrlAsync(string url, CancellationToken ct = default)
    {
        url = NormalizarTokensUrl(url);
        ValidarTokens(url);
        if (!TieneVariables(url)) return url;
        ValidarUbicacionUrl(url);
        foreach (Match m in Tokens.Matches(url))
            await ResolverAsync(m.Groups["nombre"].Value, ct);
        return Tokens.Replace(url, m => CodificarSegmento(_valores[m.Groups["nombre"].Value].Texto));
    }

    internal static string InterpolarRuta(string url, string? pathVariables)
    {
        url = NormalizarTokensUrl(url);
        ValidarTokens(url);
        if (!TokensUrl.IsMatch(url)) return url;
        ValidarUbicacionUrl(url);
        var valores = string.IsNullOrEmpty(pathVariables) ? null
            : JsonSerializer.Deserialize<Dictionary<string, string>>(pathVariables);
        return TokensUrl.Replace(url, m =>
        {
            var nombre = m.Groups["nombre"].Value;
            if (valores is null || !valores.TryGetValue(nombre, out var valor) || valor is null)
                throw new InvalidOperationException($"Falta la variable de ruta '{nombre}' del payload.");
            return CodificarSegmento(valor);
        });
    }

    internal static string CodificarSegmento(string valor)
    {
        // Evitar normalización de segmentos relativos por HttpClient/Uri.
        if (valor is "." or "..") throw new InvalidOperationException("Una variable de URL no puede ser un segmento relativo.");
        return Uri.EscapeDataString(valor);
    }

    internal static void ValidarUbicacionUrl(string url)
    {
        var inicio = url.IndexOf("://", StringComparison.Ordinal);
        var autoridadFin = inicio < 0 ? -1 : url.IndexOfAny(['/', '?', '#'], inicio + 3);
        var autoridad = autoridadFin < 0 ? url : url[..autoridadFin];
        if (inicio < 0 || autoridad.Contains('{'))
            throw new InvalidOperationException("Las variables no pueden modificar el esquema o el host de la URL.");
        var fragmento = url.IndexOf('#');
        if (fragmento >= 0 && url[fragmento..].Contains('{'))
            throw new InvalidOperationException("Las variables no pueden modificar el fragmento de la URL.");
        var query = url.IndexOf('?');
        if (query >= 0)
            foreach (var par in url[(query + 1)..].Split('&'))
                if (par.Split('=', 2)[0].Contains('{'))
                    throw new InvalidOperationException("Las variables de query deben estar en el valor, no en el nombre.");
    }
}
