using System.Globalization;
using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using IntegraRH.Core.Models;
// El nombre ConfigAuthentication vive en Core; SqlServerDestination arma la cadena
// de conexión directamente (no es un mecanismo HTTP, no usa IAuthProvider).
using AuthConfig = IntegraRH.Core.Models.ConfigAuthentication;

namespace IntegraRH.Engine.Http;

/// <summary>
/// Helpers para destinos outbound de tipo "base de datos": endpoints cuya URL_Base
/// usa el esquema sqlserver://. El dispatcher ejecuta un UPSERT (MERGE) de una fila
/// por payload en la tabla destino, reutilizando intacta la semántica de cola
/// (PENDIENTE/REINTENTO/ENVIADO/ERROR, dead-letter a los MaxIntentos).
///
/// Convención de configuración del endpoint destino:
///   URL_Base    → sqlserver://servidor[\instancia]/basedatos
///   Params      → TargetTable = dbo.NombreTabla (obligatorio)
///                 Encrypt / TrustServerCertificate (opcionales, override de la conexión)
///   AuthID      → Config_Authentication con TipoAuth SQL_SERVER (Username/Password);
///                 nulo = autenticación integrada de Windows
///   ColumnMappings → Config_EndpointColumnMappings: ruta del payload → columna,
///                 con TipoDato para la conversión y EsClave para el ON del MERGE.
///
/// Seguridad: los nombres de tabla/columna se validan como identificadores (los
/// valores de config nunca se interpolan crudos en el SQL) y los datos viajan
/// siempre como parámetros Dapper.
/// </summary>
public static class SqlServerDestination
{
    public const string Scheme = "sqlserver://";

    /// <summary>Nombre del parámetro de endpoint que declara la tabla destino.</summary>
    public const string ParamTargetTable = "TargetTable";

    /// <summary>Tolerante a espacios alrededor del valor guardado en config.</summary>
    public static bool EsSqlServer(string? urlBase) =>
        urlBase?.Trim().StartsWith(Scheme, StringComparison.OrdinalIgnoreCase) == true;

    // ── Conexión ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Descompone la URL sqlserver:// en (servidor, base de datos). Parsing manual
    /// (no System.Uri) para admitir instancias con backslash:
    ///   sqlserver://MISEQ\SQLEXPRESS/IntegraRHDemo → (MISEQ\SQLEXPRESS, IntegraRHDemo)
    ///   sqlserver://localhost:1433/prueba        → (localhost:1433, prueba)
    /// </summary>
    public static (string Servidor, string BaseDatos) ParsearConexion(string urlBase)
    {
        urlBase = urlBase.Trim();
        if (!EsSqlServer(urlBase))
            throw new ArgumentException($"No es una URL {Scheme}: {urlBase}", nameof(urlBase));

        var resto = urlBase[Scheme.Length..].Trim().TrimEnd('/');
        int sep = resto.LastIndexOf('/');
        if (sep <= 0 || sep == resto.Length - 1)
            throw new ArgumentException(
                $"Formato esperado {Scheme}<servidor>/<basedatos>. URL: {urlBase}", nameof(urlBase));

        return (resto[..sep], resto[(sep + 1)..]);
    }

    /// <summary>
    /// Arma la cadena de conexión. Con auth SQL_SERVER usa Username/Password;
    /// sin auth usa integrada de Windows (la cuenta del servicio del Engine).
    /// Defaults: Encrypt=True + TrustServerCertificate=True (típico on-premise con
    /// certificado auto-firmado); ambos overridables por params del endpoint.
    /// </summary>
    public static string BuildConnectionString(
        ConfigEndpoint endpoint, AuthConfig? auth)
    {
        var (servidor, basedatos) = ParsearConexion(endpoint.URL_Base);

        var csb = new SqlConnectionStringBuilder
        {
            DataSource     = servidor,
            InitialCatalog = basedatos,
            // Encrypt default True (Mandatory): confidencialidad on-premise (con TrustServerCertificate=True
            // no se valida el certificado, típico de SQL Server con cert auto-firmado).
            Encrypt = SqlConnectionEncryptOption.Mandatory,
        };
        if (SqlParameter(endpoint, "Encrypt", null) is { } enc)
            csb.Encrypt = SqlConnectionEncryptOption.Parse(enc);
        csb.TrustServerCertificate = bool.Parse(SqlParameter(endpoint, "TrustServerCertificate", "True")!);

        if (auth is not null && !string.IsNullOrEmpty(auth.Username))
        {
            csb.IntegratedSecurity = false;
            csb.UserID             = auth.Username;
            csb.Password           = auth.Password ?? string.Empty;
        }
        else
        {
            csb.IntegratedSecurity = true;
        }

        return csb.ConnectionString;
    }

    /// <summary>Lee un parámetro activo del endpoint por nombre (case-insensitive).</summary>
    private static string? SqlParameter(ConfigEndpoint endpoint, string nombre, string? defecto)
    {
        var p = endpoint.Params.FirstOrDefault(
            x => string.Equals(x.NombreParametro, nombre, StringComparison.OrdinalIgnoreCase)
                 && !string.IsNullOrWhiteSpace(x.ValorParametro));
        return p?.ValorParametro.Trim() ?? defecto;
    }

    /// <summary>Tabla destino declarada en Config_EndpointParams (TargetTable), validada.</summary>
    public static string ResolverTablaDestino(ConfigEndpoint endpoint)
    {
        var tabla = SqlParameter(endpoint, ParamTargetTable, null)
            ?? throw new InvalidOperationException(
                $"El endpoint sqlserver://{endpoint.NombreEndpoint} no tiene el parámetro " +
                $"{ParamTargetTable} (ej: dbo.Empleados) en Config_EndpointParams.");
        return ValidarObjeto(tabla);
    }

    // ── Validación de identificadores ────────────────────────────────────────

    // Identificador sin comillas: inicia con letra/underscore/#/@@ (temp tables y variables),
    // luego alfanumérico, @ o #.
    private static readonly System.Text.RegularExpressions.Regex IdSimple =
        new(@"^[@#A-Za-z_][A-Za-z0-9_@#]*$", System.Text.RegularExpressions.RegexOptions.Compiled);
    // Identificador entre corchetes: sin ']' interior (doble ]] de escape no se necesita aquí).
    private static readonly System.Text.RegularExpressions.Regex IdCorchete =
        new(@"^\[[^.\]\[\s][^.\]\[]*\]$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// Valida y normaliza un nombre de objeto SQL (columna, o tabla [esquema.][tabla])
    /// separando por '.' y validando cada parte como identificador. Cada parte válida
    /// queda entre corchetes: 'dbo.Empleados' → '[dbo].[Empleados]'.
    /// Lanza si contiene algo no identificable (anti-inyección desde valores de config).
    /// </summary>
    public static string ValidarObjeto(string nombre)
    {
        nombre = nombre.Trim();
        if (string.IsNullOrEmpty(nombre))
            throw new ArgumentException("Nombre de objeto SQL vacío.", nameof(nombre));

        var partes = nombre.Split('.');
        if (partes.Length > 3)
            throw new ArgumentException($"Demasiados segmentos en '{nombre}' (máx: servidor.bd.tabla/esquema.tabla).", nameof(nombre));

        var normalizadas = new string[partes.Length];
        for (int i = 0; i < partes.Length; i++)
        {
            var p = partes[i].Trim();
            if (IdCorchete.IsMatch(p))       normalizadas[i] = p;
            else if (IdSimple.IsMatch(p))    normalizadas[i] = $"[{p}]";
            else throw new ArgumentException(
                $"'{p}' no es un identificador SQL válido (en '{nombre}').", nameof(nombre));
        }
        return string.Join(".", normalizadas);
    }

    // ── Conversión de valores ────────────────────────────────────────────────

    /// <summary>
    /// Extrae la RutaJSON del payload y convierte el valor según TipoDato.
    /// Valores ausentes o vacíos → null (DBNull al ejecutar). Formatos de fecha
    /// aceptados: ISO 8601, yyyyMMddHHmmss y yyyyMMdd (formatos GeoVictoria).
    /// </summary>
    public static object? ValorParaColumna(JsonElement raiz, ConfigEndpointColumnMapping m)
    {
        var s = JsonPathNavigator.GetValue(raiz, m.RutaJSON);
        if (string.IsNullOrEmpty(s)) return DBNull.Value;

        switch (m.TipoDato?.Trim().ToUpperInvariant())
        {
            case "INT":
            case "INTEGER":
                return long.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)
                    ? l : throw new FormatException($"'{s}' no es un valor {m.TipoDato} válido para [{m.NombreColumna}] (ruta {m.RutaJSON}).");
            case "DECIMAL":
            case "NUMERIC":
            case "MONEY":
                return decimal.TryParse(s.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d)
                    ? d : throw new FormatException($"'{s}' no es un valor {m.TipoDato} válido para [{m.NombreColumna}] (ruta {m.RutaJSON}).");
            case "DATETIME":
            case "DATE":
                return ParsearFecha(s.Trim())
                    ?? throw new FormatException($"'{s}' no es una fecha válida para [{m.NombreColumna}] (ruta {m.RutaJSON}).");
            case "BIT":
                return s.Trim().ToLowerInvariant() switch
                {
                    "1" or "true" or "yes" or "si" or "sí" => true,
                    "0" or "false" or "no" => false,
                    _ => throw new FormatException($"'{s}' no es un valor BIT válido para [{m.NombreColumna}] (ruta {m.RutaJSON})."),
                };
            default: // TEXT / NVARCHAR / VARCHAR / no reconocido → string tal cual
                return s;
        }
    }

    private static DateTime? ParsearFecha(string s)
    {
        string[] formatos = { "yyyy-MM-dd", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ss.fff",
                              "yyyy-MM-dd HH:mm:ss", "yyyyMMddHHmmss", "yyyyMMdd" };
        if (DateTime.TryParseExact(s, formatos, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var exacto))
            return exacto;
        if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var general))
            return general;
        if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto))
            return dto.LocalDateTime;
        return null;
    }

    // ── UPSERT ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Genera el MERGE para una fila: USING (SELECT @p AS col...) ON por claves,
    /// UPDATE de las no clave (si todas son clave se omite WHEN MATCHED) e INSERT.
    /// Las columnas llegan ya validadas por ValidarObjeto; los valores son parámetros.
    /// </summary>
    public static string BuildUpsertSql(string tabla, IReadOnlyList<ConfigEndpointColumnMapping> mappings)
    {
        var cols    = mappings.Select(m => ValidarObjeto(m.NombreColumna)).ToList();
        var claves  = mappings.Where(m => m.EsClave).Select(m => ValidarObjeto(m.NombreColumna)).ToList();
        if (claves.Count == 0)
            throw new InvalidOperationException(
                "El destino sqlserver:// requiere al menos una ColumnMapping con EsClave=1 (clave del upsert).");

        var noClaves = cols.Except(claves).ToList();

        var src = string.Join(", ",
            cols.Select((c, i) => $"@p{i} AS {c}"));
        var on = string.Join(" AND ",
            claves.Select(k => $"tgt.{k} = src.{k}"));
        var insertCols = string.Join(", ", cols);
        var insertVals = string.Join(", ", cols.Select((_, i) => $"@p{i}"));

        var sql =
            $"MERGE INTO {tabla} WITH (HOLDLOCK) AS tgt{Environment.NewLine}" +
            $"USING (SELECT {src}) AS src{Environment.NewLine}" +
            $"ON {on}{Environment.NewLine}";
        if (noClaves.Count > 0)
        {
            var updateSet = string.Join(", ",
                noClaves.Select(c => $"tgt.{c} = src.{c}"));
            sql += $"WHEN MATCHED THEN UPDATE SET {updateSet}{Environment.NewLine}";
        }
        sql += $"WHEN NOT MATCHED THEN INSERT ({insertCols}) VALUES ({insertVals});";
        return sql;
    }

    /// <summary>
    /// Ejecuta el UPSERT de un payload contra la tabla destino. Retorna un resumen
    /// para la bitácora (RespuestaDestino de la cola). Lanza ante errores de datos
    /// o conexión (el dispatcher aplica la semántica de reintento/dead-letter).
    /// </summary>
    public static async Task<string> EntregarAsync(
        ConfigEndpoint endpoint, AuthConfig? auth, string payloadJson, CancellationToken ct = default)
    {
        var mappings = endpoint.ColumnMappings
            .Where(m => m.EsActivo && !string.IsNullOrWhiteSpace(m.RutaJSON))
            .OrderBy(m => m.Orden)
            .ToList();
        if (mappings.Count == 0)
            throw new InvalidOperationException(
                $"El endpoint sqlserver://{endpoint.NombreEndpoint} no tiene Config_EndpointColumnMappings activos.");

        var tabla = ResolverTablaDestino(endpoint);

        JsonElement raiz;
        using (var doc = JsonDocument.Parse(payloadJson))
        {
            raiz = doc.RootElement.Clone();
        }

        var valores = new Dictionary<string, object?>();
        for (int i = 0; i < mappings.Count; i++)
            valores[$"p{i}"] = ValorParaColumna(raiz, mappings[i]);

        var sql = BuildUpsertSql(tabla, mappings);

        await using var conn = new SqlConnection(BuildConnectionString(endpoint, auth));
        await conn.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(sql, valores, commandTimeout: 30, cancellationToken: ct));

        // Resumen para bitácora: clave del MERGE con el valor efectivamente entregado.
        var partes = new List<string>();
        for (int i = 0; i < mappings.Count; i++)
            if (mappings[i].EsClave)
                partes.Add($"{mappings[i].NombreColumna}={valores[$"p{i}"]}");
        var resumen = string.Join(" | ", partes);
        return $"sqlserver: {tabla} upsert ({resumen})";
    }
}
