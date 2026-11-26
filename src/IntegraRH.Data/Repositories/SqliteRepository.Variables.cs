using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.Sqlite;
using IntegraRH.Core.Models;

namespace IntegraRH.Data.Repositories;

public partial class SqliteRepository
{
    private const string VariablesDdl = """
        CREATE TABLE IF NOT EXISTS Config_InterfaceVariables (
            InterfaceVariableID INTEGER PRIMARY KEY AUTOINCREMENT,
            InterfaceID INTEGER NOT NULL,
            Nombre TEXT NOT NULL COLLATE NOCASE,
            EndpointIDOrigen INTEGER NOT NULL,
            CampoOrigen TEXT NOT NULL,
            CampoFiltro TEXT NOT NULL,
            ParametroCorrelacion TEXT NOT NULL,
            TipoDato TEXT NOT NULL DEFAULT 'INTEGER' CHECK (TipoDato IN ('INTEGER','STRING','FECHA')),
            EndpointIDFallback INTEGER NULL,
            CampoCorrelacionFallback TEXT NULL,
            RutaRespuestaFallback TEXT NULL,
            EsActivo INTEGER NOT NULL DEFAULT 1,
            UNIQUE (InterfaceID, Nombre),
            FOREIGN KEY (InterfaceID) REFERENCES Config_Interfaces(InterfaceID) ON DELETE CASCADE
        );
        """;

    /// <summary>Migración F3 aislada del bootstrap general, útil para ensayos sobre copias.</summary>
    public async Task EnsureVariablesSchemaAsync(CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await MigrarVariablesAsync(conn, ct);
    }

    private static async Task MigrarVariablesAsync(SqliteConnection conn, CancellationToken ct)
    {
        using var tx = conn.BeginTransaction();
        await conn.ExecuteAsync(new CommandDefinition(VariablesDdl, transaction: tx, cancellationToken: ct));
        // Base anterior: el CHECK de TipoDato no admite FECHA y SQLite no lo cambia con ALTER.
        // Se reconstruye la tabla conservando InterfaceVariableID de cada fila.
        var ddlActual = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT sql FROM sqlite_master WHERE type='table' AND name='Config_InterfaceVariables'",
            transaction: tx, cancellationToken: ct));
        if (ddlActual is not null && !ddlActual.Contains("'FECHA'", StringComparison.Ordinal))
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "DROP TABLE IF EXISTS Config_InterfaceVariables_new;", transaction: tx, cancellationToken: ct));
            await conn.ExecuteAsync(new CommandDefinition(
                VariablesDdl.Replace("Config_InterfaceVariables (", "Config_InterfaceVariables_new (", StringComparison.Ordinal),
                transaction: tx, cancellationToken: ct));
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO Config_InterfaceVariables_new (InterfaceVariableID, InterfaceID, Nombre, EndpointIDOrigen,
                    CampoOrigen, CampoFiltro, ParametroCorrelacion, TipoDato, EndpointIDFallback,
                    CampoCorrelacionFallback, RutaRespuestaFallback, EsActivo)
                SELECT InterfaceVariableID, InterfaceID, Nombre, EndpointIDOrigen,
                    CampoOrigen, CampoFiltro, ParametroCorrelacion, TipoDato, EndpointIDFallback,
                    CampoCorrelacionFallback, RutaRespuestaFallback, EsActivo
                FROM Config_InterfaceVariables
                """, transaction: tx, cancellationToken: ct));
            await conn.ExecuteAsync(new CommandDefinition(
                "DROP TABLE Config_InterfaceVariables;", transaction: tx, cancellationToken: ct));
            await conn.ExecuteAsync(new CommandDefinition(
                "ALTER TABLE Config_InterfaceVariables_new RENAME TO Config_InterfaceVariables;",
                transaction: tx, cancellationToken: ct));
        }
        var columnas = (await conn.QueryAsync<string>(new CommandDefinition(
            "SELECT name FROM pragma_table_info('Config_TransformMappings')", transaction: tx, cancellationToken: ct)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (columnas.Count > 0)
        {
            if (!columnas.Contains("ExigirEquivalencia"))
                await conn.ExecuteAsync(new CommandDefinition(
                    "ALTER TABLE Config_TransformMappings ADD COLUMN ExigirEquivalencia INTEGER NOT NULL DEFAULT 0;",
                    transaction: tx, cancellationToken: ct));
            if (!columnas.Contains("TratamientoVacio"))
                await conn.ExecuteAsync(new CommandDefinition(
                    "ALTER TABLE Config_TransformMappings ADD COLUMN TratamientoVacio TEXT NOT NULL DEFAULT 'LEGACY';",
                    transaction: tx, cancellationToken: ct));
        }
        tx.Commit();
    }

    /// <summary>Tablas de configuración de IF_ESTRUCTURAS. Idempotente; se llama desde el bootstrap.</summary>
    private const string EstructurasEndpointsDdl = """
        CREATE TABLE IF NOT EXISTS Config_EstructurasEndpoints (
            TenantId    TEXT    NOT NULL,
            Rol         TEXT    NOT NULL CHECK (Rol IN ('EMPLEADO','HISTORIAL')),
            EndpointID  INTEGER NOT NULL REFERENCES Config_Endpoints(EndpointID),
            PRIMARY KEY (TenantId, Rol)
        );
        """;

    private const string EstructurasDominioDdl = """
        CREATE TABLE IF NOT EXISTS Config_EstructurasDominio (
            EstructuraID      INTEGER PRIMARY KEY AUTOINCREMENT,
            TenantId          TEXT    NOT NULL,
            Rol               TEXT    NOT NULL CHECK (Rol IN ('DOMINIO','PENDIENTE','FECHA_INICIO','FECHA_FIN')),
            Codigo            TEXT    NOT NULL,
            DominioID         INTEGER NULL REFERENCES Config_CatalogoDominios(DominioID),
            IdTypeStructure   INTEGER NULL CHECK (IdTypeStructure IS NULL OR IdTypeStructure > 0),
            EndpointIDOrigen  INTEGER NOT NULL REFERENCES Config_Endpoints(EndpointID),
            CampoOrigen       TEXT    NOT NULL,
            EsActivo          INTEGER NOT NULL DEFAULT 1,
            UNIQUE (TenantId, Codigo)
        );
        """;

    private const string EstructurasOperacionDdl = """
        CREATE TABLE IF NOT EXISTS Config_EstructurasOperacion (
            TenantId          TEXT    NOT NULL,
            Operacion         TEXT    NOT NULL CHECK (Operacion IN ('ALTA','MODIFICACION')),
            IdReasonType      INTEGER NOT NULL CHECK (IdReasonType > 0),
            Reason            TEXT    NOT NULL CHECK (length(trim(Reason)) BETWEEN 1 AND 100),
            FechaFinAbierta   TEXT    NOT NULL,
            PRIMARY KEY (TenantId, Operacion)
        );
        """;

    /// <summary>
    /// Índice único filtrado: admite varias filas con IdTypeStructure NULL (áreas, inicio y fin)
    /// y rechaza dos dominios con el mismo tipo en un tenant. Válido en SQLite y SQL Server.
    /// </summary>
    private const string EstructurasIndiceDdl = """
        CREATE UNIQUE INDEX IF NOT EXISTS UX_EstrDominio_Tipo
            ON Config_EstructurasDominio (TenantId, IdTypeStructure)
            WHERE IdTypeStructure IS NOT NULL;
        """;

    private static async Task MigrarEstructurasAsync(SqliteConnection conn, CancellationToken ct)
    {
        using var tx = conn.BeginTransaction();
        await conn.ExecuteAsync(new CommandDefinition(EstructurasEndpointsDdl, transaction: tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition(EstructurasDominioDdl, transaction: tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition(EstructurasOperacionDdl, transaction: tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition(EstructurasIndiceDdl, transaction: tx, cancellationToken: ct));
        tx.Commit();
    }

    public async Task<IReadOnlyList<EstructuraEndpointConfig>> GetEstructurasEndpointsAsync(string tenantId, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        return (await conn.QueryAsync<EstructuraEndpointConfig>(new CommandDefinition(
            "SELECT TenantId, Rol, EndpointID FROM Config_EstructurasEndpoints WHERE TenantId=@tenantId",
            new { tenantId }, cancellationToken: ct))).ToList();
    }

    public async Task<IReadOnlyList<EstructuraDominioConfig>> GetEstructurasDominiosAsync(string tenantId, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        return (await conn.QueryAsync<EstructuraDominioConfig>(new CommandDefinition("""
            SELECT TenantId, Rol, Codigo, DominioID, IdTypeStructure, EndpointIDOrigen, CampoOrigen, EsActivo
            FROM Config_EstructurasDominio WHERE TenantId=@tenantId ORDER BY EstructuraID
            """, new { tenantId }, cancellationToken: ct))).ToList();
    }

    public async Task<IReadOnlyList<EstructuraOperacionConfig>> GetEstructurasOperacionesAsync(string tenantId, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        return (await conn.QueryAsync<EstructuraOperacionConfig>(new CommandDefinition("""
            SELECT TenantId, Operacion, IdReasonType, Reason, FechaFinAbierta
            FROM Config_EstructurasOperacion WHERE TenantId=@tenantId
            """, new { tenantId }, cancellationToken: ct))).ToList();
    }

    public async Task<List<ConfigInterfaceVariable>> GetInterfaceVariablesAsync(int interfaceID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        return (await conn.QueryAsync<ConfigInterfaceVariable>(new CommandDefinition(
            "SELECT * FROM Config_InterfaceVariables WHERE InterfaceID=@interfaceID ORDER BY Nombre",
            new { interfaceID }, cancellationToken: ct))).ToList();
    }

    public async Task SaveInterfaceVariablesAsync(int interfaceID, List<ConfigInterfaceVariable> variables, CancellationToken ct = default)
    {
        if (variables.Select(v => v.Nombre).Distinct(StringComparer.OrdinalIgnoreCase).Count() != variables.Count)
            throw new InvalidOperationException("Los nombres de variable no pueden repetirse dentro de la interfaz.");
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        using var tx = conn.BeginTransaction();
        if (await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM Config_Interfaces WHERE InterfaceID=@interfaceID", new { interfaceID }, tx, cancellationToken: ct)) != 1)
            throw new InvalidOperationException("La interfaz de las variables no existe.");
        foreach (var variable in variables)
            await ValidarVariableReferenciasAsync(conn, tx, variable, ct);
        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM Config_InterfaceVariables WHERE InterfaceID=@interfaceID",
            new { interfaceID }, tx, cancellationToken: ct));
        foreach (var variable in variables)
        {
            var copia = variable.CopiarPara(interfaceID);
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO Config_InterfaceVariables (InterfaceID, Nombre, EndpointIDOrigen, CampoOrigen,
                    CampoFiltro, ParametroCorrelacion, TipoDato, EndpointIDFallback,
                    CampoCorrelacionFallback, RutaRespuestaFallback, EsActivo)
                VALUES (@InterfaceID, @Nombre, @EndpointIDOrigen, @CampoOrigen, @CampoFiltro,
                    @ParametroCorrelacion, @TipoDato, @EndpointIDFallback,
                    @CampoCorrelacionFallback, @RutaRespuestaFallback, @EsActivo)
                """, copia, tx, cancellationToken: ct));
        }
        tx.Commit();
    }

    private static async Task<(string Valor, string Filtro)> ValidarVariableReferenciasAsync(
        SqliteConnection conn, SqliteTransaction tx, ConfigInterfaceVariable variable, CancellationToken ct)
    {
        variable.Validar();
        var tabla = await conn.ExecuteScalarAsync<string>(new CommandDefinition(
            "SELECT TablaStagingDestino FROM Config_Endpoints WHERE EndpointID=@ep AND EsActivo=1",
            new { ep = variable.EndpointIDOrigen }, tx, cancellationToken: ct));
        if (!string.Equals(tabla, "Staging_GenericData", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Variable '{variable.Nombre}': el origen debe ser un endpoint activo de snapshot transaccional.");
        async Task<string> Columna(string campo)
        {
            var columnas = (await conn.QueryAsync<string>(new CommandDefinition("""
                SELECT ColumnaStaging FROM Config_FieldMappings
                WHERE EndpointID=@ep AND NombreCampoDestino=@campo AND EsActivo=1
                """, new { ep = variable.EndpointIDOrigen, campo }, tx, cancellationToken: ct))).ToList();
            if (columnas.Count != 1 || !Regex.IsMatch(columnas[0], @"\AValue[0-9]{3}\z"))
                throw new InvalidOperationException($"Variable '{variable.Nombre}': el campo '{campo}' debe tener un único mapping activo.");
            return columnas[0];
        }
        var valor = await Columna(variable.CampoOrigen);
        var filtro = await Columna(variable.CampoFiltro);
        if (variable.EndpointIDFallback is int fallback && await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT COUNT(*) FROM Config_Endpoints WHERE EndpointID=@fallback AND EsActivo=1 AND SinApi=0
            AND (URL_Base LIKE 'https://%' OR URL_Base LIKE 'http://%')
            """, new { fallback }, tx, cancellationToken: ct)) != 1)
            throw new InvalidOperationException($"Variable '{variable.Nombre}': el fallback debe ser un endpoint HTTP activo.");
        return (valor, filtro);
    }

    public async Task<List<string?>> GetVariableSnapshotAsync(int interfaceID, long loteID, string? tenantId,
        ConfigInterfaceVariable variable, string correlacion, CancellationToken ct = default)
    {
        if (variable.InterfaceID != interfaceID || !variable.EsActivo)
            throw new InvalidOperationException("La variable no pertenece a la interfaz o está inactiva.");
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        using var tx = conn.BeginTransaction(deferred: true);
        var (valor, filtro) = await ValidarVariableReferenciasAsync(conn, tx, variable, ct);
        if (await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM Log_ExecutionBatches WHERE LoteID=@loteID AND InterfaceID=@interfaceID",
            new { loteID, interfaceID }, tx, cancellationToken: ct)) != 1)
            throw new InvalidOperationException("El lote de resolución no pertenece a la interfaz actual.");
        // No DISTINCT: dos filas con la misma clave siguen siendo una identidad ambigua.
        var valores = (await conn.QueryAsync<string?>(new CommandDefinition($"""
            SELECT [{valor}] FROM Staging_GenericData
            WHERE LoteID=@loteID AND EndpointID=@ep AND COALESCE(TenantId,'')=@tenant
              AND [{filtro}]=@correlacion
            ORDER BY StagingID LIMIT 2
            """, new { loteID, ep = variable.EndpointIDOrigen, tenant = tenantId ?? string.Empty, correlacion },
            tx, cancellationToken: ct))).ToList();
        tx.Commit();
        return valores;
    }
}
