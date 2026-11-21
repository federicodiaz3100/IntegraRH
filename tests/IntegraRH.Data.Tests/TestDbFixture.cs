using Microsoft.Data.Sqlite;
using IntegraRH.Data.Security;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Utilidades compartidas por los tests de FEAT-002: crea bases PLANAS reales con el schema
/// canónico y N filas conocidas, sobre archivos temporales (nunca la base de prueba original).
/// </summary>
internal static class TestDb
{
    // Schema mínimo pero suficiente: las 3 tablas Config_* (gate del estado B) + Config_AuthParams
    // (para la inyección de secrets). Replica las columnas relevantes del schema canónico.
    private const string Schema = @"
CREATE TABLE Config_Authentication (
    AuthID               INTEGER PRIMARY KEY AUTOINCREMENT,
    SistemaOrigen        TEXT    NOT NULL UNIQUE,
    TipoAuth             TEXT    NOT NULL,
    AuthURL              TEXT    NULL,
    MetodoHTTP           TEXT    NOT NULL DEFAULT 'POST',
    ApiKey               TEXT    NULL,
    ApiSecret            TEXT    NULL,
    Username             TEXT    NULL,
    Password             TEXT    NULL,
    CompanyId            TEXT    NULL,
    ClientId             TEXT    NULL,
    OAuthGrantType       TEXT    NULL,
    JSON_Path_Token      TEXT    NULL,
    TokenActual          TEXT    NULL,
    FechaExpiracionToken TEXT    NULL,
    EsActivo             INTEGER NOT NULL DEFAULT 1,
    FechaCreacion        TEXT    NOT NULL DEFAULT (datetime('now')),
    FechaActualizacion   TEXT    NULL
);
CREATE TABLE Config_AuthParams (
    AuthParamID        INTEGER PRIMARY KEY AUTOINCREMENT,
    AuthID             INTEGER NOT NULL,
    ParamNombre        TEXT    NOT NULL,
    ParamValor         TEXT    NULL,
    EsSensible         INTEGER NOT NULL DEFAULT 0,
    EsActivo           INTEGER NOT NULL DEFAULT 1,
    FechaCreacion      TEXT    NOT NULL DEFAULT (datetime('now')),
    FechaActualizacion TEXT    NULL,
    UNIQUE (AuthID, ParamNombre)
);
CREATE TABLE Config_InterfaceTipos (
    TipoInterfaceID INTEGER PRIMARY KEY AUTOINCREMENT,
    Codigo TEXT NOT NULL UNIQUE,
    Nombre TEXT NOT NULL,
    Descripcion TEXT NULL,
    SoloLectura INTEGER NOT NULL DEFAULT 0,
    EsSistema INTEGER NOT NULL DEFAULT 0,
    RequiereResguardoReal INTEGER NOT NULL DEFAULT 0,
    ModoCatalogo INTEGER NOT NULL DEFAULT 0
);
CREATE TABLE Config_Interfaces (
    InterfaceID     INTEGER PRIMARY KEY AUTOINCREMENT,
    NombreInterface TEXT    NOT NULL UNIQUE,
    Descripcion     TEXT    NULL,
    TipoInterfaceID INTEGER NULL,
    TipoUnidadTiempo TEXT   NOT NULL DEFAULT 'MINUTOS',
    IntervaloTiempo INTEGER NOT NULL DEFAULT 5,
    HoraInicio      TEXT    NULL,
    HoraFinPermitida TEXT   NULL,
    UltimaEjecucion TEXT    NULL,
    ProximaEjecucion TEXT   NULL,
    EjecutandoPor    TEXT   NULL,
    LeaseHasta       TEXT   NULL,
    ParametrosEjecucion TEXT NULL,
    EsActivo        INTEGER NOT NULL DEFAULT 1,
    FechaCreacion   TEXT    NOT NULL DEFAULT (datetime('now'))
);
CREATE TABLE Config_Endpoints (
    EndpointID     INTEGER PRIMARY KEY AUTOINCREMENT,
    SistemaOrigen  TEXT    NOT NULL,
    AuthID         INTEGER NULL,
    NombreEndpoint TEXT    NOT NULL,
    URL_Base       TEXT    NOT NULL,
    RutaEndpoint   TEXT    NOT NULL,
    MetodoHTTP     TEXT    NOT NULL DEFAULT 'GET',
    TablaStagingDestino TEXT NOT NULL DEFAULT 'Staging_GenericData',
    SinApi         INTEGER NOT NULL DEFAULT 0,
    TipoBody       TEXT    NOT NULL DEFAULT 'NONE',
    BodyTemplate   TEXT    NULL,
    TenantCode     TEXT    NULL,
    SoportaPaginacion       INTEGER NOT NULL DEFAULT 0,
    TipoPaginacion          TEXT    NULL,
    JSONPath_PaginaActual   TEXT    NULL,
    JSONPath_TotalPaginas   TEXT    NULL,
    JSONPath_TotalRegistros TEXT    NULL,
    JSONPath_EsUltimaPagina TEXT    NULL,
    JSONPath_CursorSiguiente TEXT   NULL,
    NombreParamPagina       TEXT    NULL,
    NombreParamTamano       TEXT    NULL,
    TamanoPagina            INTEGER NULL,
    JSONPath_NodosDatos TEXT NULL DEFAULT '$.data',
    PaginaInicial  INTEGER NOT NULL DEFAULT 1,
    CheckpointHabilitado INTEGER NOT NULL DEFAULT 0,
    CheckpointCampo      TEXT    NULL,
    CheckpointTipo       TEXT    NULL,
    CheckpointOperador   TEXT    NULL,
    Tratar404ComoFallida INTEGER NOT NULL DEFAULT 0,
    EsActivo       INTEGER NOT NULL DEFAULT 1,
    FechaCreacion  TEXT    NOT NULL DEFAULT (datetime('now'))
);
CREATE TABLE Config_EndpointHeaders (
    HeaderID      INTEGER PRIMARY KEY AUTOINCREMENT,
    EndpointID    INTEGER NOT NULL,
    HeaderNombre  TEXT    NOT NULL,
    HeaderValor   TEXT    NULL,
    EsDinamico    INTEGER NOT NULL DEFAULT 0,
    EsActivo      INTEGER NOT NULL DEFAULT 1
);
CREATE TABLE Config_EndpointParams (
    ParamID         INTEGER PRIMARY KEY AUTOINCREMENT,
    EndpointID      INTEGER NOT NULL,
    NombreParametro TEXT    NOT NULL,
    ValorParametro  TEXT    NOT NULL,
    EsDinamico      INTEGER NOT NULL DEFAULT 0,
    EsActivo        INTEGER NOT NULL DEFAULT 1
);
CREATE TABLE Config_FieldMappings (
    MappingID           INTEGER PRIMARY KEY AUTOINCREMENT,
    EndpointID          INTEGER NOT NULL,
    JSON_Path           TEXT    NOT NULL,
    ColumnaStaging      TEXT    NOT NULL,
    TipoDato            TEXT    NOT NULL DEFAULT 'TEXT',
    NombreCampoDestino  TEXT    NULL,
    EsClaveNegocio      INTEGER NOT NULL DEFAULT 0,
    EsActivo            INTEGER NOT NULL DEFAULT 1
);
CREATE TABLE Config_EndpointColumnMappings (
    MappingID     INTEGER PRIMARY KEY AUTOINCREMENT,
    EndpointID    INTEGER NOT NULL,
    RutaJSON      TEXT    NOT NULL,
    NombreColumna TEXT    NOT NULL,
    TipoDato      TEXT    NOT NULL DEFAULT 'TEXT',
    EsClave       INTEGER NOT NULL DEFAULT 0,
    Orden         INTEGER NOT NULL DEFAULT 0,
    EsActivo      INTEGER NOT NULL DEFAULT 1
);
CREATE TABLE Config_InterfaceVariables (
    InterfaceVariableID INTEGER PRIMARY KEY AUTOINCREMENT,
    InterfaceID INTEGER NOT NULL,
    Nombre TEXT NOT NULL COLLATE NOCASE,
    EndpointIDOrigen INTEGER NOT NULL,
    CampoOrigen TEXT NOT NULL,
    CampoFiltro TEXT NOT NULL,
    ParametroCorrelacion TEXT NOT NULL,
    TipoDato TEXT NOT NULL DEFAULT 'INTEGER',
    EndpointIDFallback INTEGER NULL,
    CampoCorrelacionFallback TEXT NULL,
    RutaRespuestaFallback TEXT NULL,
    EsActivo INTEGER NOT NULL DEFAULT 1,
    UNIQUE (InterfaceID, Nombre),
    FOREIGN KEY (InterfaceID) REFERENCES Config_Interfaces(InterfaceID) ON DELETE CASCADE
);
CREATE TABLE Config_TransformMappings (
    TransformMappingID   INTEGER PRIMARY KEY AUTOINCREMENT,
    InterfaceID          INTEGER NOT NULL,
    CampoDestino         TEXT    NOT NULL,
    EndpointIDOrigen     INTEGER NOT NULL DEFAULT 0,
    NombreCampoOrigen    TEXT    NOT NULL DEFAULT '',
    EsObligatorio        INTEGER NOT NULL DEFAULT 0,
    ExigirEquivalencia    INTEGER NOT NULL DEFAULT 0,
    TratamientoVacio     TEXT NOT NULL DEFAULT 'LEGACY',
    EsClaveConsolidacion INTEGER NOT NULL DEFAULT 0,
    RutaDestino          TEXT    NULL,
    Orden                INTEGER NOT NULL DEFAULT 0,
    EsActivo             INTEGER NOT NULL DEFAULT 1,
    ValorConstante       TEXT NULL,
    Transformacion       TEXT NULL,
    ReconciliacionID     INTEGER NULL,
    EndpointID_Destino   INTEGER NULL
);
CREATE TABLE Config_InterfaceSteps (
    StepID              INTEGER PRIMARY KEY AUTOINCREMENT,
    InterfaceID         INTEGER NOT NULL,
    OrdenPaso           INTEGER NOT NULL,
    TipoPaso            TEXT    NOT NULL,
    EndpointID_Inbound  INTEGER NULL,
    EndpointID_Outbound INTEGER NULL,
    TransformHandler    TEXT    NULL,
    TenantId            TEXT    NULL,
    TenantHeaderNombre  TEXT    NULL,
    ModoIncremental     INTEGER NOT NULL DEFAULT 0,
    BodyTemplate        TEXT    NULL,
    Filtro              TEXT    NULL,
    RequiereReconciliacionID INTEGER NULL,
    ReconciliacionID    INTEGER NULL,
    EsActivo            INTEGER NOT NULL DEFAULT 1,
    UNIQUE (InterfaceID, OrdenPaso)
);
CREATE TABLE Config_Tenants (
    TenantID            INTEGER PRIMARY KEY AUTOINCREMENT,
    AuthID              INTEGER NOT NULL,
    TenantCode          TEXT    NOT NULL,
    NombreTenant        TEXT    NULL,
    EsActivo            INTEGER NOT NULL DEFAULT 1,
    FechaSincronizacion TEXT    NULL,
    FechaCreacion       TEXT    NOT NULL DEFAULT (datetime('now')),
    UNIQUE (AuthID, TenantCode)
);
CREATE TABLE Log_ExecutionBatches (
    LoteID                   INTEGER PRIMARY KEY AUTOINCREMENT,
    InterfaceID              INTEGER NULL,
    EndpointID               INTEGER NULL,
    SistemaOrigen            TEXT    NOT NULL DEFAULT '',
    NombreInterface          TEXT    NOT NULL DEFAULT '',
    Estado                   TEXT    NOT NULL DEFAULT 'EN_PROCESO',
    FechaInicio              TEXT    NOT NULL DEFAULT (datetime('now')),
    FechaFin                 TEXT    NULL,
    TiempoTotal_Ms           INTEGER NULL,
    TotalRegistrosProcesados INTEGER NOT NULL DEFAULT 0,
    RegistrosRecibidos       INTEGER NOT NULL DEFAULT 0,
    RegistrosNuevos          INTEGER NOT NULL DEFAULT 0,
    RegistrosModificados     INTEGER NOT NULL DEFAULT 0,
    RegistrosSinCambios      INTEGER NOT NULL DEFAULT 0,
    RegistrosError           INTEGER NOT NULL DEFAULT 0,
    HostEjecucion            TEXT    NULL,
    UsuarioEjecucion         TEXT    NULL,
    ModoEjecucion            TEXT    NULL,
    MensajeErrorGeneral      TEXT    NULL
);
CREATE TABLE Staging_GenericData (
    StagingID          INTEGER PRIMARY KEY AUTOINCREMENT,
    EndpointID         INTEGER NOT NULL,
    LoteID             INTEGER NOT NULL,
    TenantId           TEXT    NULL,
    TipoNovedad        TEXT    NULL,
    FechaProcesamiento TEXT    NOT NULL DEFAULT (datetime('now')),
    Value001           TEXT    NULL,
    Value002           TEXT    NULL
);
CREATE TABLE Staging_RecordState (
    RecordStateID INTEGER PRIMARY KEY AUTOINCREMENT,
    EndpointID    INTEGER NOT NULL,
    TenantId      TEXT    NOT NULL DEFAULT '',
    ClaveNegocio  TEXT    NOT NULL,
    HashContenido TEXT    NOT NULL,
    UltimoLoteID  INTEGER NULL,
    FechaPrimera  TEXT    NOT NULL DEFAULT (datetime('now')),
    FechaUltima   TEXT    NOT NULL DEFAULT (datetime('now')),
    UNIQUE (EndpointID, TenantId, ClaveNegocio)
);
CREATE TABLE Config_InterfaceCheckpoint (
    InterfaceID        INTEGER NOT NULL,
    EndpointID         INTEGER NOT NULL,
    UltimoCheckpoint   TEXT    NOT NULL,
    UltimoLoteID       INTEGER NULL,
    FechaActualizacion TEXT    NOT NULL DEFAULT (datetime('now')),
    PRIMARY KEY (InterfaceID, EndpointID)
);
CREATE TABLE Log_ExecutionSteps (
    StepID      INTEGER PRIMARY KEY AUTOINCREMENT,
    LoteID      INTEGER NOT NULL,
    PasoNumero  INTEGER NOT NULL,
    BloqueosValidacion INTEGER NULL,
    NombrePaso  TEXT    NOT NULL,
    EstadoPaso  TEXT    NOT NULL DEFAULT 'INICIADO',
    FechaInicio TEXT    NOT NULL DEFAULT (datetime('now')),
    FechaFin    TEXT    NULL,
    Duracion_Ms INTEGER NULL,
    DetalleError TEXT   NULL
);
CREATE TABLE Log_PaginacionInbound (
    PaginacionID INTEGER PRIMARY KEY AUTOINCREMENT,
    LoteID       INTEGER NOT NULL,
    EndpointID   INTEGER NOT NULL,
    NumeroPagina INTEGER NOT NULL,
    Estado       TEXT    NOT NULL DEFAULT 'EN_PROCESO',
    FechaInicio  TEXT    NOT NULL DEFAULT (datetime('now')),
    FechaFin     TEXT    NULL,
    Duracion_Ms  INTEGER NULL,
    DetalleError TEXT    NULL
);
CREATE TABLE Log_ReconciliacionDetalle (
    DetalleID          INTEGER PRIMARY KEY AUTOINCREMENT,
    LoteID             INTEGER NOT NULL,
    InterfaceID        INTEGER NOT NULL,
    ReconciliacionID   INTEGER NOT NULL,
    ClaveNegocio       TEXT    NULL,
    ClaveNormalizada   TEXT    NULL,
    Codigo             TEXT    NOT NULL,
    Accion             TEXT    NOT NULL,
    EndpointID_Destino INTEGER NULL,
    Motivo             TEXT    NULL,
    FechaCreacion      TEXT    NOT NULL DEFAULT (datetime('now'))
);
CREATE TABLE Outbound_PayloadQueue (
    OutboundID         INTEGER PRIMARY KEY AUTOINCREMENT,
    LoteID             INTEGER NOT NULL,
    InterfaceID        INTEGER NOT NULL,
    EndpointID_Destino INTEGER NOT NULL,
    PayloadJSON        TEXT    NOT NULL,
    Estado             TEXT    NOT NULL DEFAULT 'PENDIENTE',
    Intentos           INTEGER NOT NULL DEFAULT 0,
    HTTP_StatusCode    INTEGER NULL,
    RespuestaDestino   TEXT    NULL,
    DetalleError       TEXT    NULL,
    FechaCreacion      TEXT    NOT NULL DEFAULT (datetime('now')),
    FechaEnvio         TEXT    NULL,
    PathVariables      TEXT    NULL,
    MotivoBloqueo      TEXT    NULL,
    FechaBloqueo       TEXT    NULL
);
CREATE TABLE Log_OutboundDespachos (
    DespachoID INTEGER PRIMARY KEY AUTOINCREMENT,
    LoteID_Ejecucion INTEGER NOT NULL, StepID INTEGER NULL,
    OutboundID INTEGER NOT NULL, LoteID_Origen INTEGER NOT NULL,
    EndpointID_Destino INTEGER NOT NULL, FechaInicio TEXT NOT NULL,
    FechaFin TEXT NULL, Resultado TEXT NOT NULL DEFAULT 'INICIADO',
    HTTP_StatusCode INTEGER NULL, Detalle TEXT NULL
);
CREATE INDEX IX_Despachos_Lote ON Log_OutboundDespachos(LoteID_Ejecucion, StepID);";

    static TestDb() => SqlCipherProvider.Init();

    /// <summary>Devuelve una ruta temporal única (archivo aún no creado).</summary>
    public static string NewTempDbPath(string? dirName = null)
    {
        var dir = dirName is null
            ? Path.GetTempPath()
            : Path.Combine(Path.GetTempPath(), $"integrarh-{Guid.NewGuid():N}", dirName);
        if (dirName is not null) Directory.CreateDirectory(dir);
        return Path.Combine(dir, $"integrarh-{Guid.NewGuid():N}.db");
    }

    /// <summary>
    /// Crea una base PLANA (sin cifrar) con el schema y, opcionalmente, un conjunto de auths.
    /// Cada tupla es (SistemaOrigen, TipoAuth, Username, esActivo).
    /// </summary>
    public static void CreatePlain(
        string dbPath,
        IEnumerable<(string Sistema, string TipoAuth, string? Username, bool EsActivo)>? auths = null,
        int interfaces = 0,
        int endpoints = 0)
    {
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        };
        using var conn = new SqliteConnection(csb.ConnectionString);
        conn.Open();
        ExecScript(conn, Schema);

        if (auths is not null)
        {
            foreach (var (sistema, tipo, user, activo) in auths)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText =
                    "INSERT INTO Config_Authentication (SistemaOrigen, TipoAuth, Username, EsActivo) " +
                    "VALUES ($s, $t, $u, $a);";
                cmd.Parameters.AddWithValue("$s", sistema);
                cmd.Parameters.AddWithValue("$t", tipo);
                cmd.Parameters.AddWithValue("$u", (object?)user ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$a", activo ? 1 : 0);
                cmd.ExecuteNonQuery();
            }
        }

        for (int i = 1; i <= interfaces; i++)
            Exec(conn, "INSERT INTO Config_Interfaces (NombreInterface) VALUES ($n);", ("$n", $"iface-{i}"));

        for (int i = 1; i <= endpoints; i++)
            Exec(conn,
                "INSERT INTO Config_Endpoints (SistemaOrigen, NombreEndpoint, URL_Base, RutaEndpoint) " +
                "VALUES ($s, $n, 'http://x', '/y');",
                ("$s", "SYS"), ("$n", $"ep-{i}"));
    }

    /// <summary>
    /// Inserta un tenant en Config_Tenants (TEST-ONLY). Útil para los tests del reverse-sweep.
    /// </summary>
    public static void InsertTenant(
        SqliteConnection conn, int authID, string tenantCode, string? nombreTenant = null, bool esActivo = true)
    {
        Exec(conn,
            "INSERT INTO Config_Tenants (AuthID, TenantCode, NombreTenant, EsActivo, FechaSincronizacion) " +
            "VALUES ($a, $c, $n, $e, datetime('now'));",
            ("$a", authID), ("$c", tenantCode),
            ("$n", (object?)nombreTenant ?? DBNull.Value), ("$e", esActivo ? 1 : 0));
    }

    /// <summary>
    /// Inserta un lote (Log_ExecutionBatches) con la FechaInicio dada (TEST-ONLY) y devuelve
    /// su LoteID. Útil para los tests de la purga histórica (lotes viejos vs. recientes).
    /// </summary>
    public static long InsertBatch(SqliteConnection conn, string fechaInicio)
    {
        Exec(conn,
            "INSERT INTO Log_ExecutionBatches (SistemaOrigen, NombreInterface, FechaInicio) " +
            "VALUES ('SYS', 'iface', $f);",
            ("$f", fechaInicio));
        return LastInsertRowId(conn);
    }

    /// <summary>Inserta una fila de staging asociada a un lote (TEST-ONLY).</summary>
    public static void InsertStaging(SqliteConnection conn, long loteID, int endpointID = 1)
    {
        Exec(conn,
            "INSERT INTO Staging_GenericData (EndpointID, LoteID, Value001, Value002) " +
            "VALUES ($e, $l, 'a', 'b');",
            ("$e", endpointID), ("$l", loteID));
    }

    /// <summary>Inserta un step de ejecución asociado a un lote (TEST-ONLY).</summary>
    public static void InsertStep(SqliteConnection conn, long loteID, int pasoNumero = 1)
    {
        Exec(conn,
            "INSERT INTO Log_ExecutionSteps (LoteID, PasoNumero, NombrePaso) " +
            "VALUES ($l, $p, 'PASO');",
            ("$l", loteID), ("$p", pasoNumero));
    }

    /// <summary>Inserta una fila de paginación inbound asociada a un lote (TEST-ONLY).</summary>
    public static void InsertPagina(SqliteConnection conn, long loteID, int endpointID = 1, int numeroPagina = 1)
    {
        Exec(conn,
            "INSERT INTO Log_PaginacionInbound (LoteID, EndpointID, NumeroPagina) " +
            "VALUES ($l, $e, $p);",
            ("$l", loteID), ("$e", endpointID), ("$p", numeroPagina));
    }

    /// <summary>Inserta una fila outbound asociada a un lote con el Estado dado (TEST-ONLY).</summary>
    public static void InsertOutbound(SqliteConnection conn, long loteID, string estado,
        int interfaceID = 1, int endpointIDDestino = 1, int intentos = 0, string? payloadJson = null)
    {
        Exec(conn,
            "INSERT INTO Outbound_PayloadQueue (LoteID, InterfaceID, EndpointID_Destino, PayloadJSON, Estado, Intentos) " +
            "VALUES ($l, $i, $d, $p, $s, $n);",
            ("$l", loteID), ("$i", interfaceID), ("$d", endpointIDDestino),
            ("$p", (object?)payloadJson ?? "{}"), ("$s", estado), ("$n", intentos));
    }

    /// <summary>Inserta una fila de Staging_RecordState (TEST-ONLY); la purga NO debe tocarla.</summary>
    public static void InsertRecordState(SqliteConnection conn, int endpointID, string claveNegocio,
        string tenantId = "")
    {
        Exec(conn,
            "INSERT INTO Staging_RecordState (EndpointID, TenantId, ClaveNegocio, HashContenido) " +
            "VALUES ($e, $t, $c, 'hash');",
            ("$e", endpointID), ("$t", tenantId), ("$c", claveNegocio));
    }

    /// <summary>
    /// Inserta una fila de Log_ReconciliacionDetalle (TEST-ONLY); la purga debe
    /// eliminarla junto con su lote (cascada de hijos).
    /// </summary>
    public static void InsertReconcileDetalle(SqliteConnection conn, long loteID,
        int interfaceID = 1, int reconciliacionID = 1, string codigo = "C1",
        string accion = "ENQUEUE")
    {
        Exec(conn,
            "INSERT INTO Log_ReconciliacionDetalle (LoteID, InterfaceID, ReconciliacionID, Codigo, Accion) " +
            "VALUES ($l, $i, $r, $c, $a);",
            ("$l", loteID), ("$i", interfaceID), ("$r", reconciliacionID),
            ("$c", codigo), ("$a", accion));
    }

    public static long LastInsertRowId(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT last_insert_rowid();";
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    public static void Exec(SqliteConnection conn, string sql, params (string Name, object Value)[] ps)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in ps) cmd.Parameters.AddWithValue(name, value);
        cmd.ExecuteNonQuery();
    }

    private static void ExecScript(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    public static void CleanupDb(string dbPath)
    {
        SqliteConnection.ClearAllPools();
        foreach (var p in new[] { dbPath, dbPath + "-wal", dbPath + "-shm",
                                  dbPath + ".plain.bak", dbPath + ".enc.tmp" })
        {
            try { if (File.Exists(p)) File.Delete(p); } catch { /* best-effort */ }
        }
    }
}
