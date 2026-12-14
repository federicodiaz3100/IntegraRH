using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;

namespace IntegraRH.Data.Repositories;

/// <summary>
/// Implementación del repositorio usando SQLite + Dapper.
/// Es la única clase que conoce la base de datos — todo el resto del sistema
/// interactúa con datos a través de IRepository.
/// </summary>
public partial class SqliteRepository : IRepository
{
    private readonly string _connectionString;
    private readonly ILogger<SqliteRepository>? _logger;

    // Static constructor para configurar Dapper
    static SqliteRepository()
    {
        // Dapper mapea automáticamente con case-insensitive en SQLite
    }

    public SqliteRepository(string connectionString, ILogger<SqliteRepository>? logger = null)
    {
        _connectionString = connectionString;
        _logger = logger;
    }

    private SqliteConnection CreateConnection() =>
        new SqliteConnection(_connectionString);

    // =========================================================================
    // SCHEMA: inicialización en primer arranque
    // =========================================================================

    public async Task EnsureSchemaAsync(CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);

        // Activar WAL mode y foreign keys via comandos SQL (no en la connection string).
        // Se lee el valor efectivo que devuelve el PRAGMA en vez de tragar el fallo con un
        // catch vacío: si journal_mode no quedó en 'wal', la base funciona (DELETE) pero con
        // peor concurrencia Engine/Web, así que se deja rastro con un Warning (no es fatal).
        var journalMode = (await conn.QueryAsync<string>("PRAGMA journal_mode=WAL;")).FirstOrDefault();
        if (!string.Equals(journalMode, "wal", StringComparison.OrdinalIgnoreCase))
            _logger?.LogWarning(
                "journal_mode quedó en '{Mode}' en vez de 'wal'; la concurrencia Engine/Web puede degradarse.",
                journalMode);

        var foreignKeys = (await conn.QueryAsync<long>("PRAGMA foreign_keys=ON; PRAGMA foreign_keys;")).FirstOrDefault();
        if (foreignKeys != 1)
            _logger?.LogWarning(
                "foreign_keys quedó en '{Value}' en vez de 1; las restricciones de clave foránea no se aplican.",
                foreignKeys);

        // Solo verificar que las tablas existen. El .db se inicializa externamente con
        // schema_sqlite.sql via sqlite3.exe. Si el .db está vacío, lanzar error descriptivo.
        var tablaCount = await conn.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('Config_Authentication','Config_Interfaces','Config_Endpoints')");

        if (tablaCount < 3)
            throw new InvalidOperationException(
                "El schema SQLite no está inicializado. " +
                "Ejecuta: sqlite3.exe integrarh.db \".read schema_sqlite.sql\"");

        // Migración idempotente: agregar columnas de auditoría si faltan
        // (bases creadas antes de esta versión no las tienen).
        // Primero el saneado de nombres: una base provisionada desde un DDL con la columna
        // corrupta no tendría 'HoraInicio', y las queries de configuración y del scheduler
        // (§10.6) fallen contra ella.
        if (await SanearColumnaHoraInicioAsync(conn, ct))
            _logger?.LogInformation(
                "Config_Interfaces: se renombró la columna con el carácter invisible (U+200B) a 'HoraInicio'.");

        await MigrarColumnasAuditoriaAsync(conn, ct);
        await MigrarVariablesAsync(conn, ct);
        await MigrarEstructurasAsync(conn, ct);

        // Ensanchar Staging_GenericData a Value001..Value{MaxColumnas} en bases ya creadas
        // con el tope histórico de 50. Idempotente y metadata-only (ALTER ADD no reescribe filas).
        await MigrarColumnasStagingAsync(conn, ct);

        // Tablas agregadas en versiones recientes: CREATE IF NOT EXISTS idempotente para
        // bases ya provisionadas que no las tienen (las nuevas salen directo del schema).
        await conn.ExecuteAsync(
            @"CREATE TABLE IF NOT EXISTS Config_InterfaceCheckpoint (
                  InterfaceID        INTEGER NOT NULL,
                  EndpointID         INTEGER NOT NULL,
                  UltimoCheckpoint   TEXT    NOT NULL,
                  UltimoLoteID       INTEGER NULL,
                  FechaActualizacion TEXT    NOT NULL DEFAULT (datetime('now')),
                  PRIMARY KEY (InterfaceID, EndpointID)
              );");

        // Ledger por entidad de cada paso Reconcile (Alta/Mod/Sin-cambio/Cuarentena/No-tocar).
        // Bases ya provisionadas la obtienen en el boot; las nuevas salen del schema canónico.
        await conn.ExecuteAsync(
            @"CREATE TABLE IF NOT EXISTS Log_ReconciliacionDetalle (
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
              );");
        await conn.ExecuteAsync(
            @"CREATE INDEX IF NOT EXISTS IX_LogReconDetalle_LoteID
                  ON Log_ReconciliacionDetalle(LoteID);");
        await conn.ExecuteAsync(@"CREATE TABLE IF NOT EXISTS Log_OutboundDespachos (
            DespachoID INTEGER PRIMARY KEY AUTOINCREMENT,
            LoteID_Ejecucion INTEGER NOT NULL, StepID INTEGER NULL,
            OutboundID INTEGER NOT NULL, LoteID_Origen INTEGER NOT NULL,
            EndpointID_Destino INTEGER NOT NULL, FechaInicio TEXT NOT NULL,
            FechaFin TEXT NULL, Resultado TEXT NOT NULL DEFAULT 'INICIADO',
            HTTP_StatusCode INTEGER NULL, Detalle TEXT NULL);
            CREATE INDEX IF NOT EXISTS IX_Despachos_Lote ON Log_OutboundDespachos(LoteID_Ejecucion, StepID);");

        // Diccionario configurable de tipos de interfaz + flags de capacidad. El motor
        // ramifica sobre los FLAGS (datos), nunca sobre el Codigo/Nombre del tipo.
        await conn.ExecuteAsync(
            @"CREATE TABLE IF NOT EXISTS Config_InterfaceTipos (
                  TipoInterfaceID         INTEGER PRIMARY KEY AUTOINCREMENT,
                  Codigo                  TEXT    NOT NULL UNIQUE,
                  Nombre                  TEXT    NOT NULL,
                  Descripcion             TEXT    NULL,
                  SoloLectura             INTEGER NOT NULL DEFAULT 0,
                  EsSistema               INTEGER NOT NULL DEFAULT 0,
                  RequiereResguardoReal   INTEGER NOT NULL DEFAULT 0,
                  ModoCatalogo            INTEGER NOT NULL DEFAULT 0
              );");
        // Semilla del diccionario (idempotente por Codigo): garantiza que la UI y el motor
        // tengan los tipos aun en bases ya provisionadas que no los traían.
        await conn.ExecuteAsync(
            @"INSERT OR IGNORE INTO Config_InterfaceTipos
                  (TipoInterfaceID, Codigo, Nombre, Descripcion, SoloLectura, EsSistema, RequiereResguardoReal, ModoCatalogo) VALUES
                  (1, 'PRODUCTIVA', 'Productiva', 'Integración de cliente real que escribe en destino.', 0, 0, 1, 0),
                  (2, 'TENANT',     'Tenant',     'Mantenimiento de tenants del proveedor (Visma).',     0, 1, 0, 0),
                  (3, 'TEST',       'Test',       'Prueba aislada de alta/diagnóstico.',                 0, 1, 0, 0),
                  (4, 'SONDA',      'Sonda',      'Sonda de sólo lectura para capturar ids/catálogos.',  1, 1, 0, 0),
                  (5, 'CATALOGO',   'Catálogo',   'Captura de datos de referencia (catálogo).',          1, 0, 0, 1);");

        // Catálogo persistente por (endpoint, tenant): versión única, sin LoteID, con
        // provenance AUTO/MANUAL y baja lógica (EsVigente). Fuera de la purga histórica.
        // Las columnas Value001..ValueNNN se ensanchan abajo (mismo helper que Staging_GenericData).
        await conn.ExecuteAsync(
            @"CREATE TABLE IF NOT EXISTS Staging_Catalogo (
                  CatalogoID     INTEGER PRIMARY KEY AUTOINCREMENT,
                  EndpointID     INTEGER NOT NULL,
                  TenantId       TEXT    NOT NULL DEFAULT '',
                  ClaveNegocio   TEXT    NOT NULL,
                  HashContenido  TEXT    NULL,
                  Origen         TEXT    NOT NULL DEFAULT 'AUTO',
                  EsVigente      INTEGER NOT NULL DEFAULT 1,
                  UltimoLoteID   INTEGER NULL,
                  ModificadoPor  TEXT    NULL,
                  FechaPrimera   TEXT    NOT NULL DEFAULT (datetime('now')),
                  FechaUltima    TEXT    NOT NULL DEFAULT (datetime('now')),
                  UNIQUE (EndpointID, TenantId, ClaveNegocio)
              );
              CREATE INDEX IF NOT EXISTS IX_Catalogo_Endpoint
                  ON Staging_Catalogo(EndpointID, TenantId, EsVigente);");
        await EnsancharColumnasValorAsync(conn, "Staging_Catalogo", ct);

        // Crosswalk de traducción de códigos (token xlate:). Diccionario configurable de dominios
        // + filas de equivalencia tenant-scoped referenciadas al dominio. El motor resuelve por
        // DATOS (TenantId, Dominio, CampoLogico, CodigoOrigen), nunca por el literal del código.
        await conn.ExecuteAsync(
            @"CREATE TABLE IF NOT EXISTS Config_CatalogoDominios (
                  DominioID   INTEGER PRIMARY KEY AUTOINCREMENT,
                  Codigo      TEXT    NOT NULL UNIQUE,
                  Nombre      TEXT    NOT NULL,
                  Descripcion TEXT    NULL
              );");
        // Semilla del diccionario de dominios (idempotente por Codigo): agregar un dominio nuevo
        // ("tipo de estudio", "puesto") es una fila aquí o en la UI, no código.
        await conn.ExecuteAsync(
            @"INSERT OR IGNORE INTO Config_CatalogoDominios (DominioID, Codigo, Nombre, Descripcion) VALUES
                  (1, 'documentType',     'Tipo de documento', 'Traducción del tipo de documento de identidad (idType/idCountry).'),
                  (2, 'maritalStatus',    'Estado civil',      'Traducción del estado civil al id del proveedor.'),
                  (3, 'addressType',      'Tipo de dirección', 'Traducción del tipo de dirección.'),
                  (4, 'relationshipType', 'Tipo de relación',  'Traducción del tipo de relación/contacto.'),
                  (5, 'educationType',    'Tipo de estudio',   'Traducción del tipo de estudio/educación.'),
                  (6, 'positionType',     'Tipo de puesto',    'Traducción del tipo de puesto/posición.'),
                  (7, 'country',          'País',              'Traducción del país (idCountry).');");

        // Filas del crosswalk: clave de resolución (TenantId, DominioID, CampoLogico, CodigoOrigen).
        // CodigoOrigen NOT NULL DEFAULT '' para que el UNIQUE agrupe el default de clave vacía
        // (SQLite no agrupa NULLs). Origen AUTO/MANUAL con baja lógica (EsVigente).
        await conn.ExecuteAsync(
            @"CREATE TABLE IF NOT EXISTS Config_CodigoEquivalencias (
                  EquivalenciaID     INTEGER PRIMARY KEY AUTOINCREMENT,
                  TenantId           TEXT    NOT NULL DEFAULT '',
                  DominioID          INTEGER NOT NULL,
                  CampoLogico        TEXT    NOT NULL,
                  CodigoOrigen       TEXT    NOT NULL DEFAULT '',
                  ValorDestino       TEXT    NOT NULL,
                  EndpointIDDestino  INTEGER NULL,
                  Origen             TEXT    NOT NULL DEFAULT 'MANUAL',
                  EsVigente          INTEGER NOT NULL DEFAULT 1,
                  ModificadoPor      TEXT    NULL,
                  FechaCreacion      TEXT    NOT NULL DEFAULT (datetime('now')),
                  FechaModificacion  TEXT    NOT NULL DEFAULT (datetime('now')),
                  UNIQUE (TenantId, DominioID, CampoLogico, CodigoOrigen)
              );
              CREATE INDEX IF NOT EXISTS IX_CodigoEquivalencias_Tenant
                  ON Config_CodigoEquivalencias(TenantId, DominioID, EsVigente);");
    }

    /// <summary>
    /// Renombra a <c>HoraInicio</c> la columna de ventana horaria si la base la tiene con el
    /// nombre histórico corrompido (<c>HoraInicioPerm&#x200B;itida</c>, con un zero-width space
    /// incrustado entre <c>Perm</c> e <c>itida</c>). Los DDL de provisionamiento arrastraron ese
    /// nombre hasta 2026-10-28, así que una base nacida de ellos queda sin <c>HoraInicio</c> y el
    /// scheduler falla en el primer tick con <c>no such column</c>. Idempotente: solo actúa si
    /// falta el nombre limpio y existe el corrupto; los datos se conservan (RENAME COLUMN).
    /// </summary>
    private static async Task<bool> SanearColumnaHoraInicioAsync(
        Microsoft.Data.Sqlite.SqliteConnection conn, CancellationToken ct)
    {
        // Se escribe con el escape explícito y no con el carácter literal en el código: un
        // invisible en un identificador es justamente el bug que este método viene a sanear.
        const string Corrupta = "HoraInicioPerm\u200Bitida";

        var columnas = (await conn.QueryAsync<string>(
            "SELECT name FROM pragma_table_info('Config_Interfaces')")).ToList();

        var tieneLimpia   = columnas.Any(c => string.Equals(c, "HoraInicio", StringComparison.OrdinalIgnoreCase));
        var tieneCorrupta = columnas.Any(c => string.Equals(c, Corrupta, StringComparison.Ordinal));

        if (tieneLimpia || !tieneCorrupta) return false;

        // El identificador va entre comillas dobles porque contiene un carácter que SQLite no
        // acepta en un nombre sin delimitar.
        await conn.ExecuteAsync(
            "ALTER TABLE Config_Interfaces RENAME COLUMN \"" + Corrupta + "\" TO HoraInicio;");
        return true;
    }

    /// <summary>
    /// Agrega las columnas de auditoría a las tablas de log si no existen todavía.
    /// SQLite no soporta "ADD COLUMN IF NOT EXISTS", así que se consulta PRAGMA
    /// table_info y se hace ALTER TABLE solo para las columnas faltantes. Idempotente.
    /// </summary>
    private static async Task MigrarColumnasAuditoriaAsync(
        Microsoft.Data.Sqlite.SqliteConnection conn, CancellationToken ct)
    {
        // tabla → columnas (nombre, definición) que deberían existir
        var requeridas = new (string Tabla, (string Col, string Def)[] Cols)[]
        {
            ("Log_ExecutionBatches", new[]
            {
                ("RegistrosRecibidos",   "INTEGER NOT NULL DEFAULT 0"),
                ("RegistrosNuevos",      "INTEGER NOT NULL DEFAULT 0"),
                ("RegistrosModificados", "INTEGER NOT NULL DEFAULT 0"),
                ("RegistrosSinCambios",  "INTEGER NOT NULL DEFAULT 0"),
                ("RegistrosError",       "INTEGER NOT NULL DEFAULT 0"),
            }),
            ("Log_ExecutionSteps", new[]
            {
                ("RegistrosRecibidos",   "INTEGER NOT NULL DEFAULT 0"),
                ("RegistrosNuevos",      "INTEGER NOT NULL DEFAULT 0"),
                ("RegistrosModificados", "INTEGER NOT NULL DEFAULT 0"),
                ("RegistrosSinCambios",  "INTEGER NOT NULL DEFAULT 0"),
                ("RegistrosEntrada",     "INTEGER NULL"),
                ("RegistrosSalida",      "INTEGER NULL"),
                ("RegistrosDescartados", "INTEGER NULL"),
                ("BloqueosValidacion", "INTEGER NULL"),
            }),
            ("Log_PaginacionInbound", new[]
            {
                ("RegistrosRecibidos",   "INTEGER NOT NULL DEFAULT 0"),
                ("RegistrosNuevos",      "INTEGER NOT NULL DEFAULT 0"),
                ("RegistrosModificados", "INTEGER NOT NULL DEFAULT 0"),
                ("RegistrosSinCambios",  "INTEGER NOT NULL DEFAULT 0"),
            }),
            ("Config_InterfaceSteps", new[]
            {
                // Override de body a nivel paso (reemplaza el BodyTemplate del endpoint
                // en ese paso). Bases creadas antes de esta versión no la tienen.
                ("BodyTemplate", "TEXT NULL"),
                // Condiciones de filtrado para el paso CONSOLIDATE_TRANSFORM.
                ("Filtro", "TEXT NULL"),
                // Reconciliación que ejecuta este paso (permite varias por interfaz).
                ("ReconciliacionID", "INTEGER NULL"),
                ("RequiereReconciliacionID", "INTEGER NULL"),
            }),
            ("Config_Interfaces", new[]
            {
                // Reserva de trabajo del scheduler (§10.6): instancia que la ejecuta y vencimiento
                // del lease, ambos en UTC. Null = no en ejecución.
                ("EjecutandoPor", "TEXT NULL"),
                ("LeaseHasta",    "TEXT NULL"),
                // Parámetros de corrida a demanda (JSON {"clave":"valor"}). Scratch efímero: lo
                // escribe el disparo manual y lo consume/limpia el Orchestrator al abrir el lote.
                ("ParametrosEjecucion", "TEXT NULL"),
                // Clasificación de la interfaz (FK lógica a Config_InterfaceTipos). El motor lee
                // los flags del tipo (SoloLectura/RequiereResguardoReal/...), nunca el nombre.
                ("TipoInterfaceID", "INTEGER NULL"),
            }),
            ("Config_Endpoints", new[]
            {
                // Descubrimiento incremental genérico: watermark tipado por (interfaz, endpoint).
                // La definición (campo del mapping + tipo + operador) vive en el endpoint; el
                // valor observado se guarda en Config_InterfaceCheckpoint. Bases previas no las tienen.
                ("CheckpointHabilitado", "INTEGER NOT NULL DEFAULT 0"),
                ("CheckpointCampo",      "TEXT NULL"),
                ("CheckpointTipo",       "TEXT NULL"),
                ("CheckpointOperador",   "TEXT NULL"),
                // Endpoint virtual/sin API: ancla de schema para dominios de referencia sin API.
                // Con SinApi=1 el endpoint no se captura; la carga del catálogo es manual.
                ("SinApi",               "INTEGER NOT NULL DEFAULT 0"),
                // Guardia M1: 404 en la primera página de un GET = lectura fallida (no colección vacía).
                ("Tratar404ComoFallida", "INTEGER NOT NULL DEFAULT 0"),
            }),
            ("Config_TransformMappings", new[]
            {
                // Soporte de constantes y transformaciones en la construcción del JSON de salida
                // (idType=5, fechas SF MM/DD/YYYY -> ISO). Bases creadas antes no las tienen.
                ("ValorConstante", "TEXT NULL"),
                ("Transformacion", "TEXT NULL"),
                // Reconciliación dueña del mapeo (payload por entidad); NULL = compartido.
                ("ReconciliacionID", "INTEGER NULL"),
                // Destino dueño del mapeo (cuerpo distinto alta vs update en un mismo dominio);
                // NULL = aplica a cualquier destino (retrocompatible).
                ("EndpointID_Destino", "INTEGER NULL"),
                ("EsObligatorio", "INTEGER NOT NULL DEFAULT 0"),
            }),
            ("Config_ReconciliacionCampos", new[] { ("Normalizacion", "TEXT NULL") }),
            ("Config_Reconciliaciones", new[]
            {
                // CSV de endpoints que alimentan la IZQUIERDA de esta reconciliación; necesario
                // cuando una interfaz alberga varias. NULL = todo menos la derecha (histórico).
                ("EndpointsIzquierda", "TEXT NULL"),
            }),
            ("Outbound_PayloadQueue", new[]
            {
                // Variables de ruta por payload (JSON {"clave":"valor"}) para destinos con id
                // variable (p. ej. /employee/{idVisma}/relative). Bases previas no la tienen.
                ("PathVariables", "TEXT NULL"),
                ("MotivoBloqueo", "TEXT NULL"),
                ("FechaBloqueo", "TEXT NULL"),
            }),
            ("Log_ExecutionBatches", new[]
            {
                // Modo de ejecución del lote: 'SIMULACIÓN' en dry-run, NULL en firme/programada.
                // Bases creadas antes de esta columna no la tienen; EnsureSchema la añade con ALTER.
                ("ModoEjecucion", "TEXT NULL"),
            }),
            ("Log_ErrorDiagnostico", new[]
            {
                // Atajo interactivo para resolver (Fase 2): URL, tipo, contexto JSON y estado del atajo
                // Bases creadas antes de esta versión (fase 1) no las tienen.
                ("RutaAtajo", "TEXT NULL"),
                ("TipoAtajo", "TEXT NULL"),
                ("ContextoAtajo_JSON", "TEXT NULL"),
                ("EstadoAtajo", "TEXT NULL"),
                // Información del paso
                ("NombrePaso", "TEXT NULL"),
                ("Paso_OrdenEjecucion", "REAL NULL"),
                // Codigo HTTP de respuesta (para errores de API)
                ("HTTP_StatusCode", "INTEGER NULL"),
                // Referencia de endpoint de origen
                ("EndpointID_Origen", "INTEGER NULL"),
                // Clave de negocio del registro
                ("ClaveNegocio", "TEXT NULL"),
            }),
        };

        foreach (var (tabla, cols) in requeridas)
        {
            // Saltar si la tabla no existe (bases de prueba mínimas u homogéneas que no la
            // incluyen): ALTER sobre una tabla ausente lanzaría "no such table".
            var existeTabla = await conn.ExecuteScalarAsync<long>(
                "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name = @t;",
                new { t = tabla });
            if (existeTabla == 0) continue;

            // Columnas existentes de la tabla
            var existentes = (await conn.QueryAsync<string>(
                $"SELECT name FROM pragma_table_info('{tabla}')"))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var (col, def) in cols)
            {
                if (!existentes.Contains(col))
                    await conn.ExecuteAsync($"ALTER TABLE {tabla} ADD COLUMN {col} {def};");
            }
        }
    }

    /// <summary>
    /// Ensancha <c>Staging_GenericData</c> hasta <see cref="IntegraRH.Core.StagingSchema.MaxColumnas"/>
    /// columnas de datos (Value001..ValueNN). Las bases provisionadas con el DDL del tope histórico
    /// de 50 no traen las columnas nuevas, y un INSERT que mapee a Value051+ fallaria con
    /// "no such column". SQLite no soporta "ADD COLUMN IF NOT EXISTS", asi que se consulta
    /// PRAGMA table_info y se ALTER-Agrega solo las faltantes. Idempotente y metadata-only.
    /// </summary>
    private static async Task MigrarColumnasStagingAsync(
        Microsoft.Data.Sqlite.SqliteConnection conn, CancellationToken ct)
        => await EnsancharColumnasValorAsync(conn, "Staging_GenericData", ct);

    /// <summary>
    /// Ensancha una tabla con layout Value001..ValueNNN hasta <see cref="IntegraRH.Core.StagingSchema.MaxColumnas"/>
    /// columnas de datos. SQLite no soporta "ADD COLUMN IF NOT EXISTS", así que consulta PRAGMA
    /// table_info y ALTERA sólo las faltantes. Idempotente y metadata-only. No-op si la tabla no
    /// existe (bases de prueba mínimas, o Staging_Catalogo antes de su CREATE en el boot).
    /// </summary>
    private static async Task EnsancharColumnasValorAsync(
        Microsoft.Data.Sqlite.SqliteConnection conn, string tabla, CancellationToken ct)
    {
        // Saltar si la tabla no existe (bases de prueba minimas que no la incluyen).
        var existeTabla = await conn.ExecuteScalarAsync<long>(
            "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name = @t;",
            new { t = tabla });
        if (existeTabla == 0) return;

        var existentes = (await conn.QueryAsync<string>(
            $"SELECT name FROM pragma_table_info('{tabla}')"))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        for (int i = 1; i <= IntegraRH.Core.StagingSchema.MaxColumnas; i++)
        {
            var col = IntegraRH.Core.StagingSchema.Columna(i);
            if (!existentes.Contains(col))
                await conn.ExecuteAsync($"ALTER TABLE {tabla} ADD COLUMN {col} TEXT NULL;");
        }
    }

    private static IEnumerable<string> SplitStatements(string sql)
    {
        // Dividir por ';' ignorando comentarios y strings
        var statements = new List<string>();
        var current    = new StringBuilder();
        bool inString  = false;
        bool inComment = false;

        for (int i = 0; i < sql.Length; i++)
        {
            char c = sql[i];

            if (!inString && i + 1 < sql.Length && c == '-' && sql[i + 1] == '-')
            {
                // Comentario de línea: saltear hasta \n
                while (i < sql.Length && sql[i] != '\n') i++;
                continue;
            }

            if (c == '\'' && !inComment) inString = !inString;

            if (!inString && c == ';')
            {
                statements.Add(current.ToString().Trim());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0)
            statements.Add(current.ToString().Trim());

        return statements;
    }

    // =========================================================================
    // CONFIGURACIÓN: lectura de tablas Config_*
    // =========================================================================

    public async Task<ConfigInterface?> GetInterfaceAsync(int interfaceID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var row = await conn.QueryFirstOrDefaultAsync<dynamic>(
            @"SELECT InterfaceID, NombreInterface, Descripcion, TipoInterfaceID,
                     TipoUnidadTiempo, IntervaloTiempo,
                     HoraInicio, HoraFinPermitida,
                     UltimaEjecucion, ProximaEjecucion,
                     EjecutandoPor, LeaseHasta,
                     EsActivo, FechaCreacion, ParametrosEjecucion
              FROM Config_Interfaces
              WHERE InterfaceID = @id AND EsActivo = 1",
            new { id = interfaceID });

        if (row is null) return null;

        var iface = MapInterface(row);
        iface.ParametrosEjecucion = (string?)row.ParametrosEjecucion;
        // El motor lee los flags de capacidad del tipo al cargar la interfaz (ver Orchestrator).
        iface.Tipo = await GetInterfaceTipoAsync(conn, iface.TipoInterfaceID);
        iface.Steps = (await GetStepsAsync(conn, interfaceID)).ToList();
        return iface;
    }

    public async Task<List<ConfigInterface>> GetInterfacesPendientesAsync(CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var rows = await conn.QueryAsync<dynamic>(
            @"SELECT InterfaceID, NombreInterface, Descripcion,
                     TipoUnidadTiempo, IntervaloTiempo,
                     HoraInicio, HoraFinPermitida,
                     UltimaEjecucion, ProximaEjecucion,
                     EjecutandoPor, LeaseHasta,
                     EsActivo, FechaCreacion, TipoInterfaceID
              FROM Config_Interfaces
              WHERE EsActivo = 1
                AND (EjecutandoPor IS NULL OR LeaseHasta < datetime('now'))
                AND (ProximaEjecucion IS NULL OR datetime('now') >= ProximaEjecucion)
                AND time('now','localtime') BETWEEN
                    COALESCE(HoraInicio, '00:00:00') AND
                    COALESCE(HoraFinPermitida, '23:59:59')
              ORDER BY ProximaEjecucion ASC");

        var result = new List<ConfigInterface>();
        foreach (var row in rows)
        {
            var iface  = MapInterface(row);
            iface.Steps = await GetStepsAsync(conn, iface.InterfaceID);
            result.Add(iface);
        }
        return result;
    }

    /// <summary>
    /// Reserva (claim) atómica de la próxima interfaz pendiente — §10.6 del documento técnico.
    /// Un solo UPDATE toma la fila y le fija dueño (<c>EjecutandoPor</c>) y vencimiento del lease
    /// (<c>LeaseHasta</c>, UTC), de modo que dos instancias del Engine nunca obtienen la misma
    /// interfaz: SQLite serializa los escritores y el <c>WHERE</c> externo reimprime la condición
    /// de libre porque el subselecto y el UPDATE evalúan en instantes distintos.
    /// Un lease <em>vencido</em> se puede reclamar: así un Engine que muere a mitad no bloquea
    /// la interfaz para siempre.
    /// </summary>
    /// <returns>InterfaceID reclamado, o null si no hay ninguna disponible.</returns>
    public async Task<int?> ReclamarInterfacePendienteAsync(
        string instancia, int leaseSegundos, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        // UPDATE ... RETURNING: la reserva y la lectura del id claimed son un solo statement,
        // requisito para que dos reclamos concurrentes salgan disjuntos. Requiere SQLite >= 3.35.
        return await conn.QueryFirstOrDefaultAsync<int?>(
            @"UPDATE Config_Interfaces
                 SET EjecutandoPor = @instancia,
                     LeaseHasta    = datetime('now', '+' || @segundos || ' seconds')
               WHERE InterfaceID = (
                        SELECT InterfaceID FROM Config_Interfaces
                         WHERE EsActivo = 1
                           AND (EjecutandoPor IS NULL OR LeaseHasta < datetime('now'))
                           AND (ProximaEjecucion IS NULL OR datetime('now') >= ProximaEjecucion)
                           AND time('now','localtime') BETWEEN
                               COALESCE(HoraInicio, '00:00:00') AND
                               COALESCE(HoraFinPermitida, '23:59:59')
                         ORDER BY ProximaEjecucion ASC
                         LIMIT 1)
                 AND (EjecutandoPor IS NULL OR LeaseHasta < datetime('now'))
              RETURNING InterfaceID",
            new { instancia, segundos = leaseSegundos });
    }

    /// <summary>
    /// Reserva una interfaz concreta (disparo manual o ejecución por id). Misma semántica
    /// atómica que <see cref="ReclamarInterfacePendienteAsync"/> pero sin elegir por orden:
    /// solo la toma si está libre (claim ausente o lease vencido).
    /// </summary>
    /// <returns>True si la reserva salió; false si ya está en ejecución.</returns>
    public async Task<bool> ReclamarInterfaceAsync(
        int interfaceID, string instancia, int leaseSegundos, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var n = await conn.ExecuteAsync(
            @"UPDATE Config_Interfaces
                 SET EjecutandoPor = @instancia,
                     LeaseHasta    = datetime('now', '+' || @segundos || ' seconds')
               WHERE InterfaceID = @id
                 AND EsActivo = 1
                 AND (EjecutandoPor IS NULL OR LeaseHasta < datetime('now'))",
            new { id = interfaceID, instancia, segundos = leaseSegundos });
        return n == 1;
    }

    /// <summary>
    /// Extiende el lease de una interfaz que esta instancia tiene en ejecución (heartbeat).
    /// Devuelve false si la reserva ya no es de nosotros (lease vencido y reclamada por otra
    /// instancia, o corrida terminada): el llamador debe dejar de refrescar.
    /// </summary>
    public async Task<bool> RenovarLeaseAsync(
        int interfaceID, string instancia, int leaseSegundos, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var n = await conn.ExecuteAsync(
            @"UPDATE Config_Interfaces
                 SET LeaseHasta = datetime('now', '+' || @segundos || ' seconds')
               WHERE InterfaceID = @id AND EjecutandoPor = @instancia",
            new { id = interfaceID, instancia, segundos = leaseSegundos });
        return n == 1;
    }

    public async Task<List<ConfigInterface>> GetInterfacesProximasAsync(CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var rows = await conn.QueryAsync<dynamic>(
            @"SELECT InterfaceID, NombreInterface, Descripcion,
                     TipoUnidadTiempo, IntervaloTiempo,
                     HoraInicio, HoraFinPermitida,
                     UltimaEjecucion, ProximaEjecucion,
                     EjecutandoPor, LeaseHasta,
                     EsActivo, FechaCreacion, TipoInterfaceID
              FROM Config_Interfaces
              WHERE EsActivo = 1
                AND ProximaEjecucion IS NOT NULL
                AND ProximaEjecucion > datetime('now')
              ORDER BY ProximaEjecucion ASC
              LIMIT 10");

        var result = new List<ConfigInterface>();
        foreach (var row in rows)
        {
            var iface  = MapInterface(row);
            iface.Steps = await GetStepsAsync(conn, iface.InterfaceID);
            result.Add(iface);
        }
        return result;
    }

    private static ConfigInterface MapInterface(dynamic row) => new()
    {
        InterfaceID      = (int)row.InterfaceID,
        NombreInterface  = (string)row.NombreInterface,
        Descripcion      = (string?)row.Descripcion,
        TipoUnidadTiempo = (string)row.TipoUnidadTiempo,
        IntervaloTiempo  = (int)row.IntervaloTiempo,
        HoraInicioPermitida = ParseTime(row.HoraInicio),
        HoraFinPermitida    = ParseTime(row.HoraFinPermitida),
        UltimaEjecucion  = ParseDateTime(row.UltimaEjecucion),
        ProximaEjecucion = ParseDateTime(row.ProximaEjecucion),
        EjecutandoPor    = (string?)row.EjecutandoPor,
        LeaseHasta       = ParseDateTime(row.LeaseHasta),
        EsActivo         = (long)row.EsActivo == 1,
        TipoInterfaceID  = row.TipoInterfaceID is null ? null : (int?)(long)row.TipoInterfaceID
    };

    /// <summary>
    /// Carga el tipo de interfaz (con sus flags de capacidad) para el motor. Null si
    /// <paramref name="tipoInterfaceID"/> es null o el tipo no existe. Se resuelve con una
    /// query dedicada (no por JOIN) para mantener <see cref="MapInterface"/> uniforme y evitar
    /// ambigüedad de columnas (Descripcion existe en ambas tablas).
    /// </summary>
    private static async Task<ConfigInterfaceTipo?> GetInterfaceTipoAsync(
        SqliteConnection conn, int? tipoInterfaceID)
    {
        if (tipoInterfaceID is not int id) return null;
        var row = await conn.QueryFirstOrDefaultAsync<dynamic>(
            @"SELECT TipoInterfaceID, Codigo, Nombre, Descripcion,
                     SoloLectura, EsSistema, RequiereResguardoReal, ModoCatalogo
              FROM Config_InterfaceTipos WHERE TipoInterfaceID = @id", new { id });
        return row is null ? null : MapTipo(row);
    }

    private static ConfigInterfaceTipo MapTipo(dynamic row) => new()
    {
        TipoInterfaceID       = (int)(long)row.TipoInterfaceID,
        Codigo                = (string)row.Codigo,
        Nombre                = (string)row.Nombre,
        Descripcion           = (string?)row.Descripcion,
        SoloLectura           = (long)row.SoloLectura == 1,
        EsSistema             = (long)row.EsSistema == 1,
        RequiereResguardoReal = (long)row.RequiereResguardoReal == 1,
        ModoCatalogo          = (long)row.ModoCatalogo == 1,
    };

    private async Task<List<ConfigInterfaceStep>> GetStepsAsync(
        SqliteConnection conn, int interfaceID)
    {
        var rows = await conn.QueryAsync<dynamic>(
            @"SELECT StepID, InterfaceID, OrdenPaso, TipoPaso AS TipoPasoRaw,
                     EndpointID_Inbound, EndpointID_Outbound, TransformHandler, TenantId, TenantHeaderNombre,
                     ModoIncremental, BodyTemplate, Filtro, ReconciliacionID, RequiereReconciliacionID, EsActivo
              FROM Config_InterfaceSteps
              WHERE InterfaceID = @id
              ORDER BY OrdenPaso ASC",
            new { id = interfaceID });

        var steps = new List<ConfigInterfaceStep>();
        foreach (var r in rows)
        {
            steps.Add(new ConfigInterfaceStep
            {
                StepID              = (int)(long)r.StepID,
                InterfaceID         = (int)(long)r.InterfaceID,
                OrdenPaso           = (int)(long)r.OrdenPaso,
                TipoPasoRaw         = (string)r.TipoPasoRaw,
                EndpointID_Inbound  = r.EndpointID_Inbound  is null ? null : (int?)(long)r.EndpointID_Inbound,
                EndpointID_Outbound = r.EndpointID_Outbound is null ? null : (int?)(long)r.EndpointID_Outbound,
                TransformHandler    = (string?)r.TransformHandler,
                TenantId            = (string?)r.TenantId,
                TenantHeaderNombre  = (string?)r.TenantHeaderNombre,
                ModoIncremental     = (long)r.ModoIncremental == 1,
                BodyTemplate        = (string?)r.BodyTemplate,
                Filtro              = (string?)r.Filtro,
                ReconciliacionID    = r.ReconciliacionID is null ? null : (int?)(long)r.ReconciliacionID,
                RequiereReconciliacionID = r.RequiereReconciliacionID is null ? null : (int?)(long)r.RequiereReconciliacionID,
                EsActivo            = (long)r.EsActivo == 1
            });
        }
        return steps;
    }

    public async Task<ConfigEndpoint?> GetEndpointAsync(int endpointID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();

        var row = await conn.QueryFirstOrDefaultAsync<dynamic>(
            @"SELECT EndpointID, SistemaOrigen, AuthID, NombreEndpoint,
                     URL_Base, RutaEndpoint, MetodoHTTP, TablaStagingDestino, SinApi,
                     TipoBody, BodyTemplate, TenantCode,
                     SoportaPaginacion, TipoPaginacion AS TipoPaginacionRaw,
                     JSONPath_PaginaActual, JSONPath_TotalPaginas, JSONPath_TotalRegistros,
                     JSONPath_EsUltimaPagina, JSONPath_CursorSiguiente,
                     NombreParamPagina, NombreParamTamano, TamanoPagina,
                     JSONPath_NodosDatos, PaginaInicial, EsActivo,
                     CheckpointHabilitado, CheckpointCampo, CheckpointTipo, CheckpointOperador,
                     Tratar404ComoFallida
              FROM Config_Endpoints
              WHERE EndpointID = @id AND EsActivo = 1",
            new { id = endpointID });

        if (row is null) return null;

        var endpoint = MapEndpoint(row);

        // Cargar headers activos
        endpoint.Headers = (await conn.QueryAsync<ConfigEndpointHeader>(
            @"SELECT HeaderID, EndpointID, HeaderNombre, HeaderValor, EsDinamico, EsActivo
              FROM Config_EndpointHeaders
              WHERE EndpointID = @id AND EsActivo = 1",
            new { id = endpointID })).ToList();

        // Cargar params activos
        endpoint.Params = (await conn.QueryAsync<ConfigEndpointParam>(
            @"SELECT ParamID, EndpointID, NombreParametro, ValorParametro, EsDinamico, EsActivo
              FROM Config_EndpointParams
              WHERE EndpointID = @id AND EsActivo = 1",
            new { id = endpointID })).ToList();

        // Cargar field mappings activos
        endpoint.FieldMappings = (await conn.QueryAsync<ConfigFieldMapping>(
            @"SELECT MappingID, EndpointID, JSON_Path, ColumnaStaging,
                     TipoDato, NombreCampoDestino, EsClaveNegocio, EsActivo
              FROM Config_FieldMappings
              WHERE EndpointID = @id AND EsActivo = 1
              ORDER BY MappingID ASC",
            new { id = endpointID })).ToList();

        // Cargar mapeos payload→columna activos (destinos sqlserver://)
        endpoint.ColumnMappings = (await conn.QueryAsync<ConfigEndpointColumnMapping>(
            @"SELECT MappingID, EndpointID, RutaJSON, NombreColumna, TipoDato,
                     EsClave, Orden, EsActivo
              FROM Config_EndpointColumnMappings
              WHERE EndpointID = @id AND EsActivo = 1
              ORDER BY Orden ASC, MappingID ASC",
            new { id = endpointID })).ToList();

        return endpoint;
    }

    private static ConfigEndpoint MapEndpoint(dynamic row) => new()
    {
        EndpointID           = (int)row.EndpointID,
        SistemaOrigen        = (string)row.SistemaOrigen,
        AuthID               = row.AuthID is null ? null : (int?)((long)row.AuthID),
        NombreEndpoint       = (string)row.NombreEndpoint,
        URL_Base             = (string)row.URL_Base,
        RutaEndpoint         = (string)row.RutaEndpoint,
        MetodoHTTP           = (string)row.MetodoHTTP,
        TablaStagingDestino  = (string)row.TablaStagingDestino,
        SinApi               = row.SinApi is not null && (long)row.SinApi == 1,
        Tratar404ComoFallida = row.Tratar404ComoFallida is not null && (long)row.Tratar404ComoFallida == 1,
        TipoBody             = (string)row.TipoBody,
        BodyTemplate         = (string?)row.BodyTemplate,
        TenantCode           = (string?)row.TenantCode,
        SoportaPaginacion    = (long)row.SoportaPaginacion == 1,
        TipoPaginacionRaw    = (string?)row.TipoPaginacionRaw,
        JSONPath_PaginaActual    = (string?)row.JSONPath_PaginaActual,
        JSONPath_TotalPaginas    = (string?)row.JSONPath_TotalPaginas,
        JSONPath_TotalRegistros  = (string?)row.JSONPath_TotalRegistros,
        JSONPath_EsUltimaPagina  = (string?)row.JSONPath_EsUltimaPagina,
        JSONPath_CursorSiguiente = (string?)row.JSONPath_CursorSiguiente,
        NombreParamPagina    = (string?)row.NombreParamPagina,
        NombreParamTamano    = (string?)row.NombreParamTamano,
        TamanoPagina         = row.TamanoPagina is null ? null : (int?)((long)row.TamanoPagina),
        JSONPath_NodosDatos  = (string?)row.JSONPath_NodosDatos ?? "$.data",
        PaginaInicial        = (int)(long)row.PaginaInicial,
        CheckpointHabilitado = row.CheckpointHabilitado is not null && (long)row.CheckpointHabilitado == 1,
        CheckpointCampo      = (string?)row.CheckpointCampo,
        CheckpointTipo       = (string?)row.CheckpointTipo,
        CheckpointOperador   = (string?)row.CheckpointOperador,
        EsActivo             = (long)row.EsActivo == 1
    };

    public async Task<ConfigAuthentication?> GetAuthAsync(int authID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();

        var row = await conn.QueryFirstOrDefaultAsync<dynamic>(
            @"SELECT AuthID, SistemaOrigen, TipoAuth AS TipoAuthRaw, AuthURL, MetodoHTTP,
                     ApiKey, ApiSecret, Username, Password,
                     CompanyId, ClientId, OAuthGrantType,
                     JSON_Path_Token, TokenActual, FechaExpiracionToken,
                     EsActivo
              FROM Config_Authentication
              WHERE AuthID = @id AND EsActivo = 1",
            new { id = authID });

        if (row is null) return null;

        var auth = new ConfigAuthentication
        {
            AuthID               = (int)(long)row.AuthID,
            SistemaOrigen        = (string)row.SistemaOrigen,
            TipoAuthRaw          = (string)row.TipoAuthRaw,
            AuthURL              = (string?)row.AuthURL,
            MetodoHTTP           = (string)row.MetodoHTTP,
            ApiKey               = (string?)row.ApiKey,
            ApiSecret            = (string?)row.ApiSecret,
            Username             = (string?)row.Username,
            Password             = (string?)row.Password,
            CompanyId            = (string?)row.CompanyId,
            ClientId             = (string?)row.ClientId,
            OAuthGrantType       = (string?)row.OAuthGrantType,
            JSON_Path_Token      = (string?)row.JSON_Path_Token,
            TokenActual          = (string?)row.TokenActual,
            FechaExpiracionToken = ParseDateTime(row.FechaExpiracionToken),
            EsActivo             = (long)row.EsActivo == 1
        };

        // Cargar parámetros extendidos
        var paramRows = await conn.QueryAsync<dynamic>(
            @"SELECT ParamNombre, ParamValor
              FROM Config_AuthParams
              WHERE AuthID = @id AND EsActivo = 1",
            new { id = authID });

        foreach (var p in paramRows)
            auth.Params[(string)p.ParamNombre] = (string?)p.ParamValor ?? string.Empty;

        return auth;
    }

    // ── CRUD Authentication (Bloque B) ─────────────────────────────────────────

    public async Task<List<ConfigAuthentication>> GetAllAuthsAsync(CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var rows = await conn.QueryAsync<dynamic>(
            @"SELECT AuthID, SistemaOrigen, TipoAuth AS TipoAuthRaw, AuthURL, MetodoHTTP,
                     ApiKey, ApiSecret, Username, Password, CompanyId, ClientId, OAuthGrantType,
                     JSON_Path_Token, TokenActual, FechaExpiracionToken, EsActivo
              FROM Config_Authentication ORDER BY SistemaOrigen");
        var result = new List<ConfigAuthentication>();
        foreach (var r in rows) result.Add(MapAuthRow(r));
        return result;
    }

    public async Task<ConfigAuthentication?> GetAuthByIdAnyAsync(int authID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var r = await conn.QueryFirstOrDefaultAsync<dynamic>(
            @"SELECT AuthID, SistemaOrigen, TipoAuth AS TipoAuthRaw, AuthURL, MetodoHTTP,
                     ApiKey, ApiSecret, Username, Password, CompanyId, ClientId, OAuthGrantType,
                     JSON_Path_Token, TokenActual, FechaExpiracionToken, EsActivo
              FROM Config_Authentication WHERE AuthID = @id", new { id = authID });
        if (r is null) return null;
        var auth = MapAuthRow(r);
        var paramRows = await conn.QueryAsync<dynamic>(
            @"SELECT ParamNombre, ParamValor FROM Config_AuthParams
              WHERE AuthID = @id AND EsActivo = 1", new { id = authID });
        foreach (var p in paramRows)
            auth.Params[(string)p.ParamNombre] = (string?)p.ParamValor ?? string.Empty;
        return auth;
    }

    public async Task<ConfigAuthentication?> GetAuthBySistemaOrigenAsync(string sistemaOrigen, CancellationToken ct = default)
    {
        // Idéntico a GetAuthByIdAnyAsync (mismo SELECT de columnas con TipoAuth AS TipoAuthRaw,
        // mismo MapAuthRow y misma carga de Params) salvo que filtra por SistemaOrigen (columna
        // UNIQUE) en vez de por AuthID. Parámetro Dapper, nunca interpolación. Devuelve el objeto
        // COMPLETO (incl. EsActivo real) para que la inyección de secrets pueda re-guardar sin pisar
        // campos directos.
        using var conn = CreateConnection();
        var r = await conn.QueryFirstOrDefaultAsync<dynamic>(
            @"SELECT AuthID, SistemaOrigen, TipoAuth AS TipoAuthRaw, AuthURL, MetodoHTTP,
                     ApiKey, ApiSecret, Username, Password, CompanyId, ClientId, OAuthGrantType,
                     JSON_Path_Token, TokenActual, FechaExpiracionToken, EsActivo
              FROM Config_Authentication WHERE SistemaOrigen = @s", new { s = sistemaOrigen });
        if (r is null) return null;
        var auth = MapAuthRow(r);
        var paramRows = await conn.QueryAsync<dynamic>(
            @"SELECT ParamNombre, ParamValor FROM Config_AuthParams
              WHERE AuthID = @id AND EsActivo = 1", new { id = auth.AuthID });
        foreach (var p in paramRows)
            auth.Params[(string)p.ParamNombre] = (string?)p.ParamValor ?? string.Empty;
        return auth;
    }

    private static ConfigAuthentication MapAuthRow(dynamic r) => new()
    {
        AuthID               = (int)(long)r.AuthID,
        SistemaOrigen        = (string)r.SistemaOrigen,
        TipoAuthRaw          = (string)r.TipoAuthRaw,
        AuthURL              = (string?)r.AuthURL,
        MetodoHTTP           = (string)r.MetodoHTTP,
        ApiKey               = (string?)r.ApiKey,
        ApiSecret            = (string?)r.ApiSecret,
        Username             = (string?)r.Username,
        Password             = (string?)r.Password,
        CompanyId            = (string?)r.CompanyId,
        ClientId             = (string?)r.ClientId,
        OAuthGrantType       = (string?)r.OAuthGrantType,
        JSON_Path_Token      = (string?)r.JSON_Path_Token,
        TokenActual          = (string?)r.TokenActual,
        FechaExpiracionToken = ParseDateTime(r.FechaExpiracionToken),
        EsActivo             = (long)r.EsActivo == 1
    };

    public async Task<int> SaveAuthAsync(ConfigAuthentication auth, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        using var tx = conn.BeginTransaction();
        try
        {
            int authId;
            if (auth.AuthID == 0)
            {
                // INSERT
                authId = (int)await conn.ExecuteScalarAsync<long>(
                    @"INSERT INTO Config_Authentication
                        (SistemaOrigen, TipoAuth, AuthURL, MetodoHTTP, ApiKey, ApiSecret,
                         Username, Password, CompanyId, ClientId, OAuthGrantType, JSON_Path_Token, EsActivo)
                      VALUES (@SistemaOrigen, @TipoAuth, @AuthURL, @MetodoHTTP, @ApiKey, @ApiSecret,
                              @Username, @Password, @CompanyId, @ClientId, @OAuthGrantType, @JsonPathToken, @EsActivo);
                      SELECT last_insert_rowid();",
                    new {
                        auth.SistemaOrigen, TipoAuth = auth.TipoAuthRaw, auth.AuthURL, auth.MetodoHTTP,
                        auth.ApiKey, auth.ApiSecret, auth.Username, auth.Password, auth.CompanyId,
                        auth.ClientId, auth.OAuthGrantType, JsonPathToken = auth.JSON_Path_Token,
                        EsActivo = auth.EsActivo ? 1 : 0
                    }, tx);
            }
            else
            {
                // UPDATE — sensibles solo si vienen con valor (COALESCE conserva el guardado si es null)
                authId = auth.AuthID;
                await conn.ExecuteAsync(
                    @"UPDATE Config_Authentication SET
                        SistemaOrigen  = @SistemaOrigen,
                        TipoAuth       = @TipoAuth,
                        AuthURL        = @AuthURL,
                        MetodoHTTP     = @MetodoHTTP,
                        ApiKey         = COALESCE(@ApiKey, ApiKey),
                        ApiSecret      = COALESCE(@ApiSecret, ApiSecret),
                        Username       = @Username,
                        Password       = COALESCE(@Password, Password),
                        CompanyId      = @CompanyId,
                        ClientId       = @ClientId,
                        OAuthGrantType = @OAuthGrantType,
                        JSON_Path_Token= @JsonPathToken,
                        EsActivo       = @EsActivo,
                        FechaActualizacion = datetime('now')
                      WHERE AuthID = @AuthID",
                    new {
                        auth.AuthID, auth.SistemaOrigen, TipoAuth = auth.TipoAuthRaw, auth.AuthURL,
                        auth.MetodoHTTP, auth.ApiKey, auth.ApiSecret, auth.Username, auth.Password,
                        auth.CompanyId, auth.ClientId, auth.OAuthGrantType,
                        JsonPathToken = auth.JSON_Path_Token, EsActivo = auth.EsActivo ? 1 : 0
                    }, tx);
            }

            // Upsert de AuthParams (los sensibles con valor vacío = conservar, se omiten)
            foreach (var (nombre, valor) in auth.Params)
            {
                await conn.ExecuteAsync(
                    @"INSERT INTO Config_AuthParams (AuthID, ParamNombre, ParamValor, EsActivo)
                      VALUES (@AuthID, @Nombre, @Valor, 1)
                      ON CONFLICT(AuthID, ParamNombre) DO UPDATE SET
                          ParamValor = excluded.ParamValor, EsActivo = 1,
                          FechaActualizacion = datetime('now')",
                    new { AuthID = authId, Nombre = nombre, Valor = valor }, tx);
            }

            tx.Commit();
            return authId;
        }
        catch { tx.Rollback(); throw; }
    }

    public async Task DeleteAuthAsync(int authID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.ExecuteAsync(
            "UPDATE Config_Authentication SET EsActivo = 0, FechaActualizacion = datetime('now') WHERE AuthID = @id",
            new { id = authID });
    }

    // ── CRUD Endpoints (Bloque B) ──────────────────────────────────────────────

    public async Task<List<ConfigEndpoint>> GetAllEndpointsAsync(CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var rows = await conn.QueryAsync<dynamic>(
            @"SELECT EndpointID, SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint,
                     MetodoHTTP, TablaStagingDestino, SinApi, TipoBody, BodyTemplate, TenantCode,
                     SoportaPaginacion, TipoPaginacion AS TipoPaginacionRaw,
                     JSONPath_PaginaActual, JSONPath_TotalPaginas, JSONPath_TotalRegistros,
                     JSONPath_EsUltimaPagina, JSONPath_CursorSiguiente,
                     NombreParamPagina, NombreParamTamano, TamanoPagina,
                     JSONPath_NodosDatos, PaginaInicial, EsActivo,
                     CheckpointHabilitado, CheckpointCampo, CheckpointTipo, CheckpointOperador,
                     Tratar404ComoFallida
              FROM Config_Endpoints ORDER BY SistemaOrigen, NombreEndpoint");
        return rows.Select(r => (ConfigEndpoint)MapEndpoint(r)).ToList();
    }

    public async Task<ConfigEndpoint?> GetEndpointByIdAnyAsync(int endpointID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var row = await conn.QueryFirstOrDefaultAsync<dynamic>(
            @"SELECT EndpointID, SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint,
                     MetodoHTTP, TablaStagingDestino, SinApi, TipoBody, BodyTemplate, TenantCode,
                     SoportaPaginacion, TipoPaginacion AS TipoPaginacionRaw,
                     JSONPath_PaginaActual, JSONPath_TotalPaginas, JSONPath_TotalRegistros,
                     JSONPath_EsUltimaPagina, JSONPath_CursorSiguiente,
                     NombreParamPagina, NombreParamTamano, TamanoPagina,
                     JSONPath_NodosDatos, PaginaInicial, EsActivo,
                     CheckpointHabilitado, CheckpointCampo, CheckpointTipo, CheckpointOperador,
                     Tratar404ComoFallida
              FROM Config_Endpoints WHERE EndpointID = @id", new { id = endpointID });
        if (row is null) return null;
        var ep = (ConfigEndpoint)MapEndpoint(row);
        ep.Headers = (await conn.QueryAsync<ConfigEndpointHeader>(
            @"SELECT HeaderID, EndpointID, HeaderNombre, HeaderValor, EsDinamico, EsActivo
              FROM Config_EndpointHeaders WHERE EndpointID = @id AND EsActivo = 1", new { id = endpointID })).ToList();
        ep.Params = (await conn.QueryAsync<ConfigEndpointParam>(
            @"SELECT ParamID, EndpointID, NombreParametro, ValorParametro, EsDinamico, EsActivo
              FROM Config_EndpointParams WHERE EndpointID = @id AND EsActivo = 1", new { id = endpointID })).ToList();
        ep.FieldMappings = (await conn.QueryAsync<ConfigFieldMapping>(
            @"SELECT MappingID, EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsClaveNegocio, EsActivo
              FROM Config_FieldMappings WHERE EndpointID = @id AND EsActivo = 1
              ORDER BY MappingID ASC", new { id = endpointID })).ToList();
        ep.ColumnMappings = (await conn.QueryAsync<ConfigEndpointColumnMapping>(
            @"SELECT MappingID, EndpointID, RutaJSON, NombreColumna, TipoDato, EsClave, Orden, EsActivo
              FROM Config_EndpointColumnMappings WHERE EndpointID = @id
              ORDER BY Orden ASC, MappingID ASC", new { id = endpointID })).ToList();
        return ep;
    }

    public async Task<int> SaveEndpointAsync(ConfigEndpoint e, CancellationToken ct = default)
    {
        // Endpoint virtual (SinApi): URL_Base/RutaEndpoint son NOT NULL en schema pero un endpoint sin
        // API no apunta a ningún recurso; se autocompleta el placeholder 'manual://' si viene vacío para
        // satisfacer NOT NULL y dejar explícita la intención. El motor nunca llama a un endpoint SinApi.
        if (e.SinApi && string.IsNullOrWhiteSpace(e.URL_Base))
            e.URL_Base = ConfigEndpoint.ManualPlaceholder;

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        using var tx = conn.BeginTransaction();
        try
        {
            var p = new {
                e.SistemaOrigen, e.AuthID, e.NombreEndpoint, e.URL_Base, e.RutaEndpoint, e.MetodoHTTP,
                e.TablaStagingDestino, e.TipoBody, e.BodyTemplate, e.TenantCode, SinApi = e.SinApi ? 1 : 0,
                Soporta = e.SoportaPaginacion ? 1 : 0, TipoPag = e.TipoPaginacionRaw,
                e.JSONPath_PaginaActual, e.JSONPath_TotalPaginas, e.JSONPath_TotalRegistros,
                e.JSONPath_EsUltimaPagina, e.JSONPath_CursorSiguiente,
                e.NombreParamPagina, e.NombreParamTamano, e.TamanoPagina,
                e.JSONPath_NodosDatos, e.PaginaInicial, EsActivo = e.EsActivo ? 1 : 0,
                CheckHabilitado = e.CheckpointHabilitado ? 1 : 0,
                e.CheckpointCampo, e.CheckpointTipo, e.CheckpointOperador,
                e.EndpointID
            };
            int id;
            if (e.EndpointID == 0)
            {
                id = (int)await conn.ExecuteScalarAsync<long>(
                    @"INSERT INTO Config_Endpoints
                        (SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP,
                         TablaStagingDestino, SinApi, TipoBody, BodyTemplate, TenantCode,
                         SoportaPaginacion, TipoPaginacion, JSONPath_PaginaActual, JSONPath_TotalPaginas,
                         JSONPath_TotalRegistros, JSONPath_EsUltimaPagina, JSONPath_CursorSiguiente,
                         NombreParamPagina, NombreParamTamano, TamanoPagina, JSONPath_NodosDatos, PaginaInicial, EsActivo,
                         CheckpointHabilitado, CheckpointCampo, CheckpointTipo, CheckpointOperador)
                      VALUES (@SistemaOrigen, @AuthID, @NombreEndpoint, @URL_Base, @RutaEndpoint, @MetodoHTTP,
                              @TablaStagingDestino, @SinApi, @TipoBody, @BodyTemplate, @TenantCode,
                              @Soporta, @TipoPag, @JSONPath_PaginaActual, @JSONPath_TotalPaginas,
                              @JSONPath_TotalRegistros, @JSONPath_EsUltimaPagina, @JSONPath_CursorSiguiente,
                              @NombreParamPagina, @NombreParamTamano, @TamanoPagina, @JSONPath_NodosDatos, @PaginaInicial, @EsActivo,
                              @CheckHabilitado, @CheckpointCampo, @CheckpointTipo, @CheckpointOperador);
                      SELECT last_insert_rowid();", p, tx);
            }
            else
            {
                id = e.EndpointID;
                await conn.ExecuteAsync(
                    @"UPDATE Config_Endpoints SET
                        SistemaOrigen=@SistemaOrigen, AuthID=@AuthID, NombreEndpoint=@NombreEndpoint,
                        URL_Base=@URL_Base, RutaEndpoint=@RutaEndpoint, MetodoHTTP=@MetodoHTTP,
                        TablaStagingDestino=@TablaStagingDestino, SinApi=@SinApi, TipoBody=@TipoBody, BodyTemplate=@BodyTemplate,
                        TenantCode=@TenantCode, SoportaPaginacion=@Soporta, TipoPaginacion=@TipoPag,
                        JSONPath_PaginaActual=@JSONPath_PaginaActual, JSONPath_TotalPaginas=@JSONPath_TotalPaginas,
                        JSONPath_TotalRegistros=@JSONPath_TotalRegistros, JSONPath_EsUltimaPagina=@JSONPath_EsUltimaPagina,
                        JSONPath_CursorSiguiente=@JSONPath_CursorSiguiente, NombreParamPagina=@NombreParamPagina,
                        NombreParamTamano=@NombreParamTamano, TamanoPagina=@TamanoPagina,
                        JSONPath_NodosDatos=@JSONPath_NodosDatos, PaginaInicial=@PaginaInicial, EsActivo=@EsActivo,
                        CheckpointHabilitado=@CheckHabilitado, CheckpointCampo=@CheckpointCampo,
                        CheckpointTipo=@CheckpointTipo, CheckpointOperador=@CheckpointOperador
                      WHERE EndpointID=@EndpointID", p, tx);
            }

            // Reemplazar Headers y Params (borrado físico + reinserción; es config)
            await conn.ExecuteAsync("DELETE FROM Config_EndpointHeaders WHERE EndpointID=@id", new { id }, tx);
            foreach (var h in e.Headers.Where(h => !string.IsNullOrWhiteSpace(h.HeaderNombre)))
                await conn.ExecuteAsync(
                    @"INSERT INTO Config_EndpointHeaders (EndpointID, HeaderNombre, HeaderValor, EsDinamico, EsActivo)
                      VALUES (@id, @n, @v, @d, 1)",
                    new { id, n = h.HeaderNombre, v = h.HeaderValor, d = h.EsDinamico ? 1 : 0 }, tx);

            await conn.ExecuteAsync("DELETE FROM Config_EndpointParams WHERE EndpointID=@id", new { id }, tx);
            foreach (var pr in e.Params.Where(p => !string.IsNullOrWhiteSpace(p.NombreParametro)))
                await conn.ExecuteAsync(
                    @"INSERT INTO Config_EndpointParams (EndpointID, NombreParametro, ValorParametro, EsDinamico, EsActivo)
                      VALUES (@id, @n, @v, @d, 1)",
                    new { id, n = pr.NombreParametro, v = pr.ValorParametro, d = pr.EsDinamico ? 1 : 0 }, tx);

            // Reemplazar mapeos payload→columna (destinos sqlserver://; config, borrado físico + reinserción)
            await conn.ExecuteAsync("DELETE FROM Config_EndpointColumnMappings WHERE EndpointID=@id", new { id }, tx);
            int orden = 0;
            foreach (var cm in e.ColumnMappings.Where(m => !string.IsNullOrWhiteSpace(m.RutaJSON) && !string.IsNullOrWhiteSpace(m.NombreColumna)))
                await conn.ExecuteAsync(
                    @"INSERT INTO Config_EndpointColumnMappings
                        (EndpointID, RutaJSON, NombreColumna, TipoDato, EsClave, Orden, EsActivo)
                      VALUES (@id, @ruta, @col, @tipo, @clave, @orden, 1)",
                    new {
                        id, ruta = cm.RutaJSON.Trim(), col = cm.NombreColumna.Trim(),
                        tipo = string.IsNullOrWhiteSpace(cm.TipoDato) ? "TEXT" : cm.TipoDato,
                        clave = cm.EsClave ? 1 : 0, orden = ++orden
                    }, tx);

            tx.Commit();
            return id;
        }
        catch { tx.Rollback(); throw; }
    }

    public async Task DeleteEndpointAsync(int endpointID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.ExecuteAsync(
            "UPDATE Config_Endpoints SET EsActivo = 0 WHERE EndpointID = @id", new { id = endpointID });
    }

    public async Task<HashSet<int>> GetEndpointIdsSyncTenantsAsync(CancellationToken ct = default)
    {
        using var conn = CreateConnection();

        // Clasificador por USO: pareja de lectura de EsSyncTenants(ConfigInterface) de Interfaces.razor.
        // Ambos asumen el valor canónico en mayúsculas 'SYNC_TENANTS' tal como lo persiste el <select>
        // de la UI y el seed. EsSyncTenants compara con OrdinalIgnoreCase (defensivo en memoria);
        // esta lectura usa el literal case-sensitive de SQLite porque solo se persiste la forma
        // canónica. Si en el futuro otra ruta pudiera guardar variantes de capitalización, la
        // normalización corresponde al único punto de escritura (el <select>), no a esta consulta.
        var ids = await conn.QueryAsync<long>(
            @"SELECT DISTINCT EndpointID_Inbound
                FROM Config_InterfaceSteps
               WHERE TipoPaso = 'SYNC_TENANTS'
                 AND EndpointID_Inbound IS NOT NULL");

        return ids.Select(x => (int)x).ToHashSet();
    }

    // ── CRUD FieldMappings (Bloque B) ──────────────────────────────────────────

    public async Task<List<ConfigFieldMapping>> GetFieldMappingsAnyAsync(int endpointID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var rows = await conn.QueryAsync<ConfigFieldMapping>(
            @"SELECT MappingID, EndpointID, JSON_Path, ColumnaStaging, TipoDato,
                     NombreCampoDestino, EsClaveNegocio, EsActivo
              FROM Config_FieldMappings WHERE EndpointID = @id ORDER BY MappingID", new { id = endpointID });
        return rows.ToList();
    }

    public async Task SaveFieldMappingsAsync(int endpointID, List<ConfigFieldMapping> mappings, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        using var tx = conn.BeginTransaction();
        try
        {
            await conn.ExecuteAsync("DELETE FROM Config_FieldMappings WHERE EndpointID=@id", new { id = endpointID }, tx);
            foreach (var m in mappings.Where(m => !string.IsNullOrWhiteSpace(m.JSON_Path) && !string.IsNullOrWhiteSpace(m.ColumnaStaging)))
                await conn.ExecuteAsync(
                    @"INSERT INTO Config_FieldMappings
                        (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsClaveNegocio, EsActivo)
                      VALUES (@id, @Path, @Col, @Tipo, @Nombre, @Clave, @Activo)",
                    new {
                        id = endpointID, Path = m.JSON_Path, Col = m.ColumnaStaging,
                        Tipo = string.IsNullOrEmpty(m.TipoDato) ? "TEXT" : m.TipoDato,
                        Nombre = m.NombreCampoDestino, Clave = m.EsClaveNegocio ? 1 : 0,
                        Activo = m.EsActivo ? 1 : 0
                    }, tx);
            tx.Commit();
        }
        catch { tx.Rollback(); throw; }
    }

    // ── CRUD Interfaces + Steps (Bloque B) ─────────────────────────────────────

    public async Task<int> SaveInterfaceAsync(ConfigInterface i, CancellationToken ct = default)
    {
        using var conn = CreateConnection();

        // Recalcular ProximaEjecucion al guardar, según el nuevo intervalo.
        // Para MINUTOS se alinea a la "grilla" dentro de la hora (ej: guardar a las
        // :48 con intervalo 10 → próxima a las :50). Para HORAS/DIAS se usa ahora+intervalo.
        var proxima = CalcularProximaEjecucion(i.TipoUnidadTiempo, i.IntervaloTiempo, DateTime.UtcNow);

        var p = new {
            i.NombreInterface, i.Descripcion, i.TipoUnidadTiempo, i.IntervaloTiempo,
            HoraInicio = i.HoraInicioPermitida?.ToString("HH:mm:ss") ?? "00:00:00",
            HoraFin = i.HoraFinPermitida?.ToString("HH:mm:ss") ?? "23:59:59",
            EsActivo = i.EsActivo ? 1 : 0, i.InterfaceID, i.TipoInterfaceID,
            Proxima = proxima.ToString("yyyy-MM-dd HH:mm:ss")
        };
        if (i.InterfaceID == 0)
            return (int)await conn.ExecuteScalarAsync<long>(
                @"INSERT INTO Config_Interfaces
                    (NombreInterface, Descripcion, TipoInterfaceID, TipoUnidadTiempo, IntervaloTiempo, HoraInicio, HoraFinPermitida, EsActivo, ProximaEjecucion)
                  VALUES (@NombreInterface, @Descripcion, @TipoInterfaceID, @TipoUnidadTiempo, @IntervaloTiempo, @HoraInicio, @HoraFin, @EsActivo, @Proxima);
                  SELECT last_insert_rowid();", p);
        await conn.ExecuteAsync(
            @"UPDATE Config_Interfaces SET
                NombreInterface=@NombreInterface, Descripcion=@Descripcion, TipoInterfaceID=@TipoInterfaceID, TipoUnidadTiempo=@TipoUnidadTiempo,
                IntervaloTiempo=@IntervaloTiempo, HoraInicio=@HoraInicio, HoraFinPermitida=@HoraFin, EsActivo=@EsActivo,
                ProximaEjecucion=@Proxima
              WHERE InterfaceID=@InterfaceID", p);
        return i.InterfaceID;
    }

    /// <summary>
    /// Calcula la próxima ejecución a partir de un instante base (en UTC).
    /// MINUTOS: se alinea al próximo múltiplo del intervalo dentro de la hora
    ///   (ej: base 10:48 con intervalo 10 → 10:50; base 10:50 → 11:00).
    /// HORAS/DIAS: base + intervalo.
    /// </summary>
    internal static DateTime CalcularProximaEjecucion(string? tipoUnidad, int intervalo, DateTime baseUtc)
    {
        if (intervalo <= 0) intervalo = 1;
        var unidad = (tipoUnidad ?? "MINUTOS").ToUpperInvariant();

        switch (unidad)
        {
            case "HORAS":
                return baseUtc.AddHours(intervalo);
            case "DIAS":
                return baseUtc.AddDays(intervalo);
            default: // MINUTOS: alinear a la grilla dentro de la hora
                var truncado = new DateTime(baseUtc.Year, baseUtc.Month, baseUtc.Day,
                                            baseUtc.Hour, baseUtc.Minute, 0, DateTimeKind.Utc);
                // minutos transcurridos desde el tope de la hora
                int bloquesPasados = truncado.Minute / intervalo;
                var proxima = truncado.AddMinutes((bloquesPasados + 1) * intervalo - truncado.Minute);
                return proxima;
        }
    }

    public async Task DeleteInterfaceAsync(int interfaceID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.ExecuteAsync(
            "UPDATE Config_Interfaces SET EsActivo = 0 WHERE InterfaceID = @id", new { id = interfaceID });
    }

    public async Task SaveInterfaceStepsAsync(int interfaceID, List<ConfigInterfaceStep> steps, CancellationToken ct = default)
    {
        ConfigInterfaceStep.ValidarDependencias(steps);
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        using var tx = conn.BeginTransaction();
        try
        {
            foreach (var requerida in steps.Where(s => s.RequiereReconciliacionID.HasValue)
                         .Select(s => s.RequiereReconciliacionID!.Value).Distinct())
                if (await conn.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM Config_Reconciliaciones WHERE ReconciliacionID=@requerida AND InterfaceID=@interfaceID",
                    new { requerida, interfaceID }, tx) != 1)
                    throw new InvalidOperationException("La reconciliación requerida no pertenece a la interfaz.");
            await conn.ExecuteAsync("DELETE FROM Config_InterfaceSteps WHERE InterfaceID=@id", new { id = interfaceID }, tx);
            int orden = 1;
            foreach (var s in steps.OrderBy(s => s.OrdenPaso))
                await conn.ExecuteAsync(
                    @"INSERT INTO Config_InterfaceSteps
                        (InterfaceID, OrdenPaso, TipoPaso, EndpointID_Inbound, EndpointID_Outbound,
                         TransformHandler, TenantId, TenantHeaderNombre, ModoIncremental, BodyTemplate, Filtro, ReconciliacionID, RequiereReconciliacionID, EsActivo)
                      VALUES (@id, @Orden, @Tipo, @In, @Out, @Transform, @Tenant, @TenantHeader, @Incr, @Body, @Filtro, @Recon, @Requerida, @Activo)",
                    new {
                        id = interfaceID, Orden = orden++, Tipo = s.TipoPasoRaw,
                        In = s.EndpointID_Inbound, Out = s.EndpointID_Outbound,
                        Transform = s.TransformHandler, Tenant = s.TenantId,
                        TenantHeader = string.IsNullOrWhiteSpace(s.TenantHeaderNombre) ? null : s.TenantHeaderNombre.Trim(),
                        Incr = s.ModoIncremental ? 1 : 0, Body = s.BodyTemplate,
                        Filtro = s.Filtro,
                        Recon = s.ReconciliacionID,
                        Requerida = s.RequiereReconciliacionID,
                        Activo = s.EsActivo ? 1 : 0
                    }, tx);
            tx.Commit();
        }
        catch { tx.Rollback(); throw; }
    }

    public async Task<bool> TriggerInterfaceAsync(int interfaceID, CancellationToken ct = default)
        => await TriggerInterfaceAsync(interfaceID, null, ct);

    public async Task<bool> TriggerInterfaceAsync(
        int interfaceID, IReadOnlyDictionary<string, string>? parametros, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        // La validación dura vive acá: solo encola interfaces activas. Con
        // ProximaEjecucion NULL el scheduler la toma en el próximo tick vía el claim
        // (ReclamarInterfacePendienteAsync), respetando igualmente la ventana horaria.
        // Si la interfaz está en ejecución (lease vigente), el disparo manual no duplica la
        // corrida: queda pendiente hasta que termine la que ya vuela.
        //
        // Si trae parámetros de corrida, se serializan a JSON y se guardan en el scratch
        // ParametrosEjecucion (que el Engine consume/limpia al abrir el lote). Sin parámetros
        // se deja NULL, para no heredar valores de un disparo anterior.
        string? json = (parametros is not null && parametros.Count > 0)
            ? System.Text.Json.JsonSerializer.Serialize(parametros)
            : null;
        var n = await conn.ExecuteAsync(
            @"UPDATE Config_Interfaces SET ProximaEjecucion = NULL, ParametrosEjecucion = @json
              WHERE InterfaceID = @id AND EsActivo = 1",
            new { id = interfaceID, json });
        return n > 0;
    }

    public async Task<string?> ConsumeParametrosEjecucionAsync(int interfaceID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        // Lectura + limpieza en una transacción: el scratch es efímero y sólo lo lee la instancia
        // dueña del claim, así que no hay carrera; el UPDATE a NULL evita que una corrida
        // programada posterior herede el valor.
        using var tx = conn.BeginTransaction();
        var json = await conn.ExecuteScalarAsync<string?>(
            "SELECT ParametrosEjecucion FROM Config_Interfaces WHERE InterfaceID = @id",
            new { id = interfaceID }, tx);
        if (!string.IsNullOrEmpty(json))
            await conn.ExecuteAsync(
                "UPDATE Config_Interfaces SET ParametrosEjecucion = NULL WHERE InterfaceID = @id",
                new { id = interfaceID }, tx);
        tx.Commit();
        return json;
    }

    public async Task<IReadOnlyList<string>> GetParametrosInterfazAsync(int interfaceID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        // Escanea las plantillas que esta interfaz efectivamente usaría en un disparo: URL/body del
        // endpoint de cada paso activo (inbound o outbound) y el BodyTemplate de override del paso.
        var rows = await conn.QueryAsync<dynamic>(
            @"SELECT e.RutaEndpoint AS Ruta, e.BodyTemplate AS BodyEndp, s.BodyTemplate AS BodyPaso
              FROM Config_InterfaceSteps s
              LEFT JOIN Config_Endpoints e
                     ON e.EndpointID = COALESCE(s.EndpointID_Inbound, s.EndpointID_Outbound)
              WHERE s.InterfaceID = @id AND s.EsActivo = 1",
            new { id = interfaceID });

        var rx = new System.Text.RegularExpressions.Regex(
            @"\{\{\s*param:\s*([A-Za-z_][A-Za-z0-9_]*)\s*\}\}");
        var claves = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in rows)
        {
            foreach (var t in new[] { (string?)r.Ruta, (string?)r.BodyEndp, (string?)r.BodyPaso })
            {
                if (string.IsNullOrEmpty(t)) continue;
                foreach (System.Text.RegularExpressions.Match m in rx.Matches(t))
                    claves.Add(m.Groups[1].Value);
            }
        }
        var parametrosVariables = await conn.QueryAsync<string>(new CommandDefinition(
            "SELECT ParametroCorrelacion FROM Config_InterfaceVariables WHERE InterfaceID=@interfaceID AND EsActivo=1",
            new { interfaceID }, cancellationToken: ct));
        claves.UnionWith(parametrosVariables);
        var orden = claves.ToList();
        orden.Sort(StringComparer.Ordinal);
        return orden;
    }

    // ── CRUD TransformMappings (Bloque B) ──────────────────────────────────────

    public async Task<Dictionary<int, int>> CopiarReconciliacionesAsync(int origenID, int destinoID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        using var tx = conn.BeginTransaction();
        if (origenID == destinoID || await conn.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM Config_Interfaces WHERE InterfaceID=@destinoID AND EsActivo=0", new { destinoID }, tx) != 1 ||
            await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Config_Reconciliaciones WHERE InterfaceID=@destinoID", new { destinoID }, tx) != 0)
            throw new InvalidOperationException("El destino de la copia debe ser una interfaz nueva, inactiva y sin reconciliaciones.");
        var ids = (await conn.QueryAsync<int>("SELECT ReconciliacionID FROM Config_Reconciliaciones WHERE InterfaceID=@origenID", new { origenID }, tx)).ToList();
        var equivalencias = new Dictionary<int, int>();
        foreach (var origen in ids)
        {
            var destino = await conn.ExecuteScalarAsync<int>(@"
                INSERT INTO Config_Reconciliaciones (InterfaceID, Nombre, EndpointID_Derecha, EndpointsIzquierda,
                    CampoClave_Izquierda, Normalizacion_Izquierda, CampoPreferencia_Izquierda, ValorPreferencia_Izquierda,
                    CampoClave_Derecha, Normalizacion_Derecha, PoliticaNullClave, EsActivo)
                SELECT @destinoID, Nombre, EndpointID_Derecha, EndpointsIzquierda,
                    CampoClave_Izquierda, Normalizacion_Izquierda, CampoPreferencia_Izquierda, ValorPreferencia_Izquierda,
                    CampoClave_Derecha, Normalizacion_Derecha, PoliticaNullClave, EsActivo
                FROM Config_Reconciliaciones WHERE ReconciliacionID=@origen;
                SELECT last_insert_rowid();", new { origen, destinoID }, tx);
            await conn.ExecuteAsync(@"
                INSERT INTO Config_ReconciliacionCampos (ReconciliacionID, CampoIzquierda, CampoDerecha, Normalizacion, EsActivo)
                SELECT @destino, CampoIzquierda, CampoDerecha, Normalizacion, EsActivo FROM Config_ReconciliacionCampos WHERE ReconciliacionID=@origen;
                INSERT INTO Config_ReconciliacionAcciones (ReconciliacionID, Codigo, Accion, EndpointID_Destino, EsActivo)
                SELECT @destino, Codigo, Accion, EndpointID_Destino, EsActivo FROM Config_ReconciliacionAcciones WHERE ReconciliacionID=@origen;",
                new { origen, destino }, tx);
            equivalencias.Add(origen, destino);
        }
        tx.Commit();
        return equivalencias;
    }

    public async Task SaveTransformMappingsAsync(int interfaceID, List<TransformMapping> mappings, CancellationToken ct = default)
    {
        foreach (var mapping in mappings) mapping.ValidarPoliticas();
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        using var tx = conn.BeginTransaction();
        try
        {
            await conn.ExecuteAsync("DELETE FROM Config_TransformMappings WHERE InterfaceID=@id", new { id = interfaceID }, tx);
            int orden = 1;
            foreach (var m in mappings.Where(m => !string.IsNullOrWhiteSpace(m.CampoDestino)))
                await conn.ExecuteAsync(
                    @"INSERT INTO Config_TransformMappings
                        (InterfaceID, CampoDestino, EndpointIDOrigen, NombreCampoOrigen, EsClaveConsolidacion, RutaDestino, Orden, EsActivo, ValorConstante, Transformacion, ReconciliacionID, EndpointID_Destino, EsObligatorio, ExigirEquivalencia, TratamientoVacio)
                      VALUES (@id, @Campo, @Ep, @Nombre, @Clave, @Ruta, @Orden, 1, @Constante, @Transformacion, @Recon, @Destino, @Obligatorio, @ExigirEquivalencia, @TratamientoVacio)",
                    new {
                        id = interfaceID, Campo = m.CampoDestino, Ep = m.EndpointIDOrigen,
                        Nombre = m.NombreCampoOrigen, Clave = m.EsClaveConsolidacion ? 1 : 0,
                        Ruta = m.RutaDestino, Orden = orden++,
                        // Se reescriben tal cual: si el guardado las omitiera, las constantes y
                        // transformaciones de una interfaz configurada se perderían silenciosamente.
                        Constante = (object?)m.ValorConstante ?? DBNull.Value,
                        Transformacion = (object?)m.Transformacion ?? DBNull.Value,
                        // El etiquetado por reconciliación y por destino también: sin esto, guardar
                        // desde /transforms borraba el payload por entidad de una interface con varias
                        // reconciliaciones (IF_LEGAJO) y el transform quedaba sin mappings que aplicar.
                        Recon = (object?)m.ReconciliacionID ?? DBNull.Value,
                        Destino = (object?)m.EndpointID_Destino ?? DBNull.Value,
                        Obligatorio = m.EsObligatorio ? 1 : 0,
                        ExigirEquivalencia = m.ExigirEquivalencia ? 1 : 0, m.TratamientoVacio
                    }, tx);
            tx.Commit();
        }
        catch { tx.Rollback(); throw; }
    }

    // ── Mantenimiento / purga histórica ──────────────────────────────────────

    public async Task<PurgaPreview> GetPurgaPreviewAsync(int dias, CancellationToken ct = default)
    {
        // dias == 0 significa "borrar TODO el histórico" (corte = ahora → todos los lotes
        // existentes quedan por debajo). Solo se rechazan valores negativos.
        if (dias < 0)
            throw new ArgumentOutOfRangeException(nameof(dias), "La retención no puede ser negativa.");

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);

        // @dias siempre bindeado por Dapper, nunca interpolado.
        var corte = await conn.ExecuteScalarAsync<string>(
            "SELECT datetime('now','-' || @dias || ' days')", new { dias });

        const string sqlCounts = @"
            SELECT
                (SELECT COUNT(*) FROM Log_ExecutionBatches
                   WHERE FechaInicio <= @corte)                                        AS LotesAEliminar,
                (SELECT COUNT(*) FROM Staging_GenericData
                   WHERE LoteID IN (SELECT LoteID FROM Log_ExecutionBatches
                                     WHERE FechaInicio <= @corte))                     AS StagingGenericData,
                (SELECT COUNT(*) FROM Log_ExecutionSteps
                   WHERE LoteID IN (SELECT LoteID FROM Log_ExecutionBatches
                                     WHERE FechaInicio <= @corte))                     AS LogExecutionSteps,
                (SELECT COUNT(*) FROM Log_PaginacionInbound
                   WHERE LoteID IN (SELECT LoteID FROM Log_ExecutionBatches
                                     WHERE FechaInicio <= @corte))                     AS LogPaginacionInbound,
                (SELECT COUNT(*) FROM Log_ReconciliacionDetalle
                   WHERE LoteID IN (SELECT LoteID FROM Log_ExecutionBatches
                                     WHERE FechaInicio <= @corte))                     AS LogReconciliacionDetalle,
                (SELECT COUNT(*) FROM Log_OutboundDespachos
                   WHERE LoteID_Ejecucion IN (SELECT LoteID FROM Log_ExecutionBatches
                                     WHERE FechaInicio <= @corte)) AS LogOutboundDespachos,
                (SELECT COUNT(*) FROM Outbound_PayloadQueue
                   WHERE Estado = 'ENVIADO'
                     AND LoteID IN (SELECT LoteID FROM Log_ExecutionBatches
                                     WHERE FechaInicio <= @corte))                     AS OutboundEnviado;";

        var p = await conn.QuerySingleAsync<PurgaPreview>(sqlCounts, new { corte });
        p.Dias = dias;
        p.FechaCorte = corte ?? string.Empty;
        return p;
    }

    public async Task<PurgaResultado> PurgarHistoricoAsync(int dias, bool vacuum = true, CancellationToken ct = default)
    {
        // dias == 0 → borra TODO el histórico. Solo se rechazan negativos.
        if (dias < 0)
            return new PurgaResultado
            {
                Ejecutada = false,
                Dias = dias,
                Mensaje = "La retención no puede ser negativa. No se eliminó nada.",
            };

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);

        var corte = await conn.ExecuteScalarAsync<string>(
            "SELECT datetime('now','-' || @dias || ' days')", new { dias });

        int del1, del2, del3, del4, del5, del6, del7;
        using var tx = conn.BeginTransaction();
        try
        {
            del7 = await conn.ExecuteAsync(
                @"DELETE FROM Log_OutboundDespachos WHERE LoteID_Ejecucion IN
                    (SELECT LoteID FROM Log_ExecutionBatches WHERE FechaInicio <= @corte)", new { corte }, tx);
            // Staging_GenericData SÍ se purga por lote vencido. Staging_Catalogo NO participa de esta purga:
            // es versión única por (endpoint, tenant), sin LoteID, y su único vaciado es la acción explícita
            // LimpiarCatalogoAsync ("Recargar/Limpiar catálogo"). No agregarlo aquí.
            del1 = await conn.ExecuteAsync(
                @"DELETE FROM Staging_GenericData
                   WHERE LoteID IN (SELECT LoteID FROM Log_ExecutionBatches
                                     WHERE FechaInicio <= @corte)",
                new { corte }, tx);
            del2 = await conn.ExecuteAsync(
                @"DELETE FROM Log_ExecutionSteps
                   WHERE LoteID IN (SELECT LoteID FROM Log_ExecutionBatches
                                     WHERE FechaInicio <= @corte)",
                new { corte }, tx);
            del3 = await conn.ExecuteAsync(
                @"DELETE FROM Log_PaginacionInbound
                   WHERE LoteID IN (SELECT LoteID FROM Log_ExecutionBatches
                                     WHERE FechaInicio <= @corte)",
                new { corte }, tx);
            del6 = await conn.ExecuteAsync(
                @"DELETE FROM Log_ReconciliacionDetalle
                   WHERE LoteID IN (SELECT LoteID FROM Log_ExecutionBatches
                                     WHERE FechaInicio <= @corte)",
                new { corte }, tx);
            del4 = await conn.ExecuteAsync(
                @"DELETE FROM Outbound_PayloadQueue
                   WHERE Estado = 'ENVIADO'
                     AND LoteID IN (SELECT LoteID FROM Log_ExecutionBatches
                                     WHERE FechaInicio <= @corte)",
                new { corte }, tx);
            del5 = await conn.ExecuteAsync(
                "DELETE FROM Log_ExecutionBatches WHERE FechaInicio <= @corte",
                new { corte }, tx);
            tx.Commit();
        }
        catch { tx.Rollback(); throw; }

        var resultado = new PurgaResultado
        {
            Ejecutada                = true,
            Dias                     = dias,
            FechaCorte               = corte ?? string.Empty,
            LotesEliminados          = del5,
            StagingGenericData       = del1,
            LogExecutionSteps        = del2,
            LogPaginacionInbound     = del3,
            LogReconciliacionDetalle = del6,
            LogOutboundDespachos     = del7,
            OutboundEnviado          = del4,
            Mensaje                  = "Purga completada.",
        };

        // Medir tamaño siempre (PRAGMA es barato, no reescribe el .db).
        try
        {
            var paginas = await conn.ExecuteScalarAsync<long>("PRAGMA page_count;");
            var tam = await conn.ExecuteScalarAsync<long>("PRAGMA page_size;");
            resultado.TamanoDbBytes = paginas * tam;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "La purga se completó pero no se pudo medir el tamaño de la BD.");
            resultado.TamanoDbBytes = 0;
        }

        // VACUUM solo si se pidió (manual). El worker de retención lo omite para no
        // bloquear al Engine que escribe. Va fuera de la transacción, ya confirmado el commit.
        if (vacuum)
        {
            try
            {
                await conn.ExecuteAsync("VACUUM;");
                var paginas = await conn.ExecuteScalarAsync<long>("PRAGMA page_count;");
                var tam = await conn.ExecuteScalarAsync<long>("PRAGMA page_size;");
                resultado.TamanoDbBytes = paginas * tam;
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "La purga se completó pero el VACUUM falló; el espacio no se recuperó.");
                resultado.Mensaje = "Purga completada, pero el VACUUM falló; el espacio no se recuperó.";
                resultado.TamanoDbBytes = 0;
            }
        }
        else
        {
            resultado.Mensaje = "Purga completada (sin VACUUM).";
        }

        return resultado;
    }

    public async Task<List<int>> GetAuthIdsOAuthActivasAsync(CancellationToken ct = default)
    {
        using var conn = CreateConnection();

        var ids = await conn.QueryAsync<long>(
            @"SELECT AuthID
              FROM Config_Authentication
              WHERE EsActivo = 1
                AND TipoAuth IN ('OAUTH_CLIENT_CRED', 'OAUTH_SAML_BEARER')
              ORDER BY AuthID");

        return ids.Select(id => (int)id).ToList();
    }

    // =========================================================================
    // TENANTS (multi-tenant: Visma)
    // =========================================================================

    public async Task<bool> UpsertTenantAsync(
        int authID, string tenantCode, string? nombreTenant, CancellationToken ct = default)
    {
        using var conn = CreateConnection();

        // SQLite UPSERT (ON CONFLICT) sobre la clave única (AuthID, TenantCode).
        // changes()=1 e inserción si no existía; actualización si ya existía.
        // Para distinguir inserción vs update devolvemos si existía previamente.
        var existia = await conn.ExecuteScalarAsync<long>(
            @"SELECT COUNT(*) FROM Config_Tenants
              WHERE AuthID = @authID AND TenantCode = @code",
            new { authID, code = tenantCode });

        await conn.ExecuteAsync(
            @"INSERT INTO Config_Tenants (AuthID, TenantCode, NombreTenant, EsActivo, FechaSincronizacion)
              VALUES (@authID, @code, @nombre, 1, datetime('now'))
              ON CONFLICT(AuthID, TenantCode) DO UPDATE SET
                  NombreTenant        = excluded.NombreTenant,
                  EsActivo            = 1,
                  FechaSincronizacion = datetime('now')",
            new { authID, code = tenantCode, nombre = nombreTenant });

        return existia == 0; // true = fue inserción (nuevo)
    }

    public async Task<int> DesactivarTenantsAusentesAsync(
        int authID, IEnumerable<string> codigosPresentes, CancellationToken ct = default)
    {
        using var conn = CreateConnection();

        // Materializar una sola vez (evita doble enumeración y normaliza a lista para Dapper).
        var codigos = codigosPresentes as ICollection<string> ?? codigosPresentes.ToList();

        // Dapper expande @codigos (IEnumerable) a (@codigos1, @codigos2, ...). Si la colección
        // está vacía genera "NOT IN (SELECT 1 WHERE 1=0)" => TRUE para toda fila => desactiva
        // TODOS los tenants activos del Auth (ver decisión "array vacío" en el diseño).
        return await conn.ExecuteAsync(
            @"UPDATE Config_Tenants
                 SET EsActivo = 0
               WHERE AuthID = @authID
                 AND EsActivo = 1
                 AND TenantCode NOT IN @codigos",
            new { authID, codigos });
    }

    public async Task<List<TenantRow>> GetTenantsAsync(int? authID = null, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var rows = await conn.QueryAsync<TenantRow>(
            @"SELECT t.TenantID        AS TenantID,
                     t.AuthID          AS AuthID,
                     a.SistemaOrigen   AS SistemaOrigen,
                     t.TenantCode      AS TenantCode,
                     t.NombreTenant    AS NombreTenant,
                     t.EsActivo        AS EsActivo,
                     t.FechaSincronizacion AS FechaSincronizacion
                FROM Config_Tenants t
                JOIN Config_Authentication a ON a.AuthID = t.AuthID
               WHERE (@authID IS NULL OR t.AuthID = @authID)
               ORDER BY a.SistemaOrigen ASC, t.TenantCode ASC",
            new { authID });
        return rows.ToList();
    }

    public async Task<List<TenantEnRiesgo>> GetTenantsInaccesiblesEnUsoAsync(CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var rows = await conn.QueryAsync<TenantEnRiesgo>(
            @"SELECT DISTINCT a.SistemaOrigen, t.TenantCode, t.NombreTenant, i.NombreInterface
                FROM Config_Tenants t
                JOIN Config_Authentication a ON a.AuthID = t.AuthID
                JOIN Config_Endpoints e ON e.AuthID = t.AuthID
                JOIN Config_InterfaceSteps s ON s.TenantId = t.TenantCode
                 AND (s.EndpointID_Inbound = e.EndpointID OR s.EndpointID_Outbound = e.EndpointID)
                JOIN Config_Interfaces i ON i.InterfaceID = s.InterfaceID
               WHERE t.EsActivo = 0 AND i.EsActivo = 1
               ORDER BY a.SistemaOrigen, t.TenantCode, i.NombreInterface");
        return rows.ToList();
    }

    public async Task<List<TenantHealthAuth>> GetTenantHealthPorAuthAsync(CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        // Agrupa Config_Tenants por AuthID. InactivosEnUso reutiliza el mismo cruce acotado por
        // Auth que GetTenantsInaccesiblesEnUsoAsync (vía Config_Endpoints.AuthID), de modo que el
        // rojo del semáforo coincide con la alerta proactiva del banner. Solo auths con ≥1 tenant.
        var rows = await conn.QueryAsync<TenantHealthAuth>(
            @"SELECT t.AuthID AS AuthID,
                     COUNT(*) AS TotalTenants,
                     SUM(CASE WHEN t.EsActivo = 1 THEN 1 ELSE 0 END) AS TenantsActivos,
                     SUM(CASE WHEN t.EsActivo = 0 THEN 1 ELSE 0 END) AS TenantsInactivos,
                     SUM(CASE WHEN t.EsActivo = 0 AND EXISTS (
                           SELECT 1
                             FROM Config_InterfaceSteps s
                             JOIN Config_Endpoints e
                               ON e.AuthID = t.AuthID
                              AND (s.EndpointID_Inbound = e.EndpointID OR s.EndpointID_Outbound = e.EndpointID)
                             JOIN Config_Interfaces i ON i.InterfaceID = s.InterfaceID
                            WHERE s.TenantId = t.TenantCode
                              AND i.EsActivo = 1
                         ) THEN 1 ELSE 0 END) AS InactivosEnUso
                FROM Config_Tenants t
               GROUP BY t.AuthID");
        return rows.ToList();
    }

    // =========================================================================
    // FIELD MAPPINGS (auto-configurador)
    // =========================================================================

    public async Task<int> CountFieldMappingsAsync(int endpointID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        return (int)await conn.ExecuteScalarAsync<long>(
            "SELECT COUNT(*) FROM Config_FieldMappings WHERE EndpointID = @id",
            new { id = endpointID });
    }

    public async Task<int> ReplaceFieldMappingsAsync(
        int endpointID,
        IEnumerable<(string JsonPath, string ColumnaStaging, string TipoDato, string NombreCampo)> mappings,
        CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        using var tx = conn.BeginTransaction();
        try
        {
            await conn.ExecuteAsync(
                "DELETE FROM Config_FieldMappings WHERE EndpointID = @id",
                new { id = endpointID }, tx);

            int n = 0;
            foreach (var m in mappings)
            {
                await conn.ExecuteAsync(
                    @"INSERT INTO Config_FieldMappings
                        (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo)
                      VALUES (@EndpointID, @JsonPath, @Col, @Tipo, @Nombre, 1)",
                    new
                    {
                        EndpointID = endpointID,
                        JsonPath   = m.JsonPath,
                        Col        = m.ColumnaStaging,
                        Tipo       = m.TipoDato,
                        Nombre     = m.NombreCampo
                    }, tx);
                n++;
            }

            tx.Commit();
            return n;
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }

    // =========================================================================
    // TRANSFORM: consolidación staging -> JSON
    // =========================================================================

    public async Task<List<TransformMapping>> GetTransformMappingsAsync(
        int interfaceID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var rows = await conn.QueryAsync<TransformMapping>(
            @"SELECT TransformMappingID, InterfaceID, CampoDestino, EndpointIDOrigen,
                     NombreCampoOrigen, EsClaveConsolidacion, RutaDestino, Orden,
                     ValorConstante, Transformacion, ReconciliacionID, EndpointID_Destino, EsObligatorio, ExigirEquivalencia, TratamientoVacio
              FROM Config_TransformMappings
              WHERE InterfaceID = @id AND EsActivo = 1
              ORDER BY Orden ASC, TransformMappingID ASC",
            new { id = interfaceID });
        return rows.ToList();
    }

    public async Task<List<TransformMapping>> GetTransformMappingsAsync(
        int interfaceID, int? reconciliacionID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        // Con id de reconciliación: los mapeos propios (etiquetados) más los compartidos (NULL).
        // Sin id: sólo los compartidos (equivale a todos en interfaces de una sola reconciliación
        // que nunca etiquetaron sus mapeos).
        var sql = reconciliacionID is null
            ? @"SELECT TransformMappingID, InterfaceID, CampoDestino, EndpointIDOrigen,
                       NombreCampoOrigen, EsClaveConsolidacion, RutaDestino, Orden,
                       ValorConstante, Transformacion, ReconciliacionID, EndpointID_Destino, EsObligatorio, ExigirEquivalencia, TratamientoVacio
                FROM Config_TransformMappings
                WHERE InterfaceID = @id AND EsActivo = 1 AND ReconciliacionID IS NULL
                ORDER BY Orden ASC, TransformMappingID ASC"
            : @"SELECT TransformMappingID, InterfaceID, CampoDestino, EndpointIDOrigen,
                       NombreCampoOrigen, EsClaveConsolidacion, RutaDestino, Orden,
                       ValorConstante, Transformacion, ReconciliacionID, EndpointID_Destino, EsObligatorio, ExigirEquivalencia, TratamientoVacio
                FROM Config_TransformMappings
                WHERE InterfaceID = @id AND EsActivo = 1
                  AND (ReconciliacionID = @rec OR ReconciliacionID IS NULL)
                ORDER BY Orden ASC, TransformMappingID ASC";
        var rows = await conn.QueryAsync<TransformMapping>(sql,
            new { id = interfaceID, rec = reconciliacionID });
        return rows.ToList();
    }

    // =========================================================================
    // RECONCILIACIÓN: primitiva de correlación origen/destino
    // =========================================================================

    public async Task<ReconciliacionConfig?> GetReconciliacionActivaAsync(
        int interfaceID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var row = await conn.QueryFirstOrDefaultAsync<ReconciliacionConfig>(
            @"SELECT ReconciliacionID, InterfaceID, Nombre, EndpointID_Derecha, EndpointsIzquierda,
                     CampoClave_Izquierda, Normalizacion_Izquierda,
                     CampoPreferencia_Izquierda, ValorPreferencia_Izquierda,
                     CampoClave_Derecha, Normalizacion_Derecha, PoliticaNullClave, EsActivo
              FROM Config_Reconciliaciones
              WHERE InterfaceID = @id AND EsActivo = 1
              ORDER BY ReconciliacionID ASC
              LIMIT 1",
            new { id = interfaceID });
        return row;
    }

    public async Task<ReconciliacionConfig?> GetReconciliacionPorIdAsync(
        int reconciliacionID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var row = await conn.QueryFirstOrDefaultAsync<ReconciliacionConfig>(
            @"SELECT ReconciliacionID, InterfaceID, Nombre, EndpointID_Derecha, EndpointsIzquierda,
                     CampoClave_Izquierda, Normalizacion_Izquierda,
                     CampoPreferencia_Izquierda, ValorPreferencia_Izquierda,
                     CampoClave_Derecha, Normalizacion_Derecha, PoliticaNullClave, EsActivo
              FROM Config_Reconciliaciones
              WHERE ReconciliacionID = @id",
            new { id = reconciliacionID });
        return row;
    }

    public async Task<List<ReconciliacionAccion>> GetReconciliacionAccionesAsync(
        int reconciliacionID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var rows = await conn.QueryAsync<ReconciliacionAccion>(
            @"SELECT AccionID, ReconciliacionID, Codigo, Accion, EndpointID_Destino, EsActivo
              FROM Config_ReconciliacionAcciones
              WHERE ReconciliacionID = @id
              ORDER BY AccionID ASC",
            new { id = reconciliacionID });
        return rows.ToList();
    }

    public async Task<List<ReconciliacionCampo>> GetReconciliacionCamposAsync(
        int reconciliacionID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var rows = await conn.QueryAsync<ReconciliacionCampo>(
            @"SELECT CampoID, ReconciliacionID, CampoIzquierda, CampoDerecha, EsActivo, Normalizacion
              FROM Config_ReconciliacionCampos
              WHERE ReconciliacionID = @id AND EsActivo = 1
              ORDER BY CampoID ASC",
            new { id = reconciliacionID });
        return rows.ToList();
    }

    public async Task<List<StagingRow>> GetStagingLoteAsync(long loteID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();

        // 1. Mapa (EndpointID, ColumnaStaging) -> NombreCampoDestino, para traducir
        //    las columnas Value0xx de cada fila a nombres de campo legibles.
        var mapRows = (await conn.QueryAsync<dynamic>(
            @"SELECT fm.EndpointID, fm.ColumnaStaging, fm.NombreCampoDestino
              FROM Config_FieldMappings fm
              WHERE fm.EsActivo = 1
                AND fm.EndpointID IN (SELECT DISTINCT EndpointID FROM Staging_GenericData WHERE LoteID = @lote)",
            new { lote = loteID })).ToList();

        // Diccionario: endpointID -> (columnaStaging -> nombreCampo)
        var mapaPorEndpoint = new Dictionary<int, Dictionary<string, string>>();
        foreach (var m in mapRows)
        {
            int ep = (int)(long)m.EndpointID;
            if (!mapaPorEndpoint.TryGetValue(ep, out var d))
                mapaPorEndpoint[ep] = d = new Dictionary<string, string>();
            d[(string)m.ColumnaStaging] = (string)m.NombreCampoDestino;
        }

        // 2. Traer las filas del lote, podando a las columnas realmente mapeadas.
        //    La tabla fisica puede llegar a StagingSchema.MaxColumnas ValueNNN; con SELECT *
        //    se arrastrarian todas (mayormente NULL) en cada lectura de consolidacion. Se
        //    selecciona solo la union DISTINCT de ColumnaStaging del lote, validada contra
        //    ^Value[0-9]{3}$ antes de interpolar (whitelist anti-inyección, igual que collect).
        var columnasMapeadas = mapRows
            .Select(m => (string?)m.ColumnaStaging)
            .Where(c => !string.IsNullOrEmpty(c) &&
                        System.Text.RegularExpressions.Regex.IsMatch(c, @"^Value[0-9]{3}$"))
            .Select(c => c!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToList();

        var selectCols = new List<string>
            { "StagingID", "EndpointID", "LoteID", "TenantId", "TipoNovedad" };
        selectCols.AddRange(columnasMapeadas.Select(c => $"[{c}]"));

        var stagingRows = (await conn.QueryAsync<dynamic>(
            $@"SELECT {string.Join(", ", selectCols)} FROM Staging_GenericData
              WHERE LoteID = @lote ORDER BY StagingID",
            new { lote = loteID })).ToList();

        var result = new List<StagingRow>();
        foreach (var r in stagingRows)
        {
            var dict = (IDictionary<string, object?>)r;
            int ep = Convert.ToInt32(dict["EndpointID"]);
            var row = new StagingRow
            {
                StagingID   = Convert.ToInt64(dict["StagingID"]),
                EndpointID  = ep,
                TenantId    = dict.TryGetValue("TenantId", out var tv) ? (string?)tv : null,
                TipoNovedad = dict.TryGetValue("TipoNovedad", out var nv) ? (string?)nv : null
            };

            if (mapaPorEndpoint.TryGetValue(ep, out var cols))
            {
                foreach (var (columna, nombreCampo) in cols)
                {
                    if (dict.TryGetValue(columna, out var val))
                        row.Campos[nombreCampo] = val?.ToString();
                }
            }
            result.Add(row);
        }
        return result;
    }

    /// <summary>
    /// Valores DISTINCT no vacíos de un campo mapeado en el último lote del endpoint.
    /// Si se informa loteActual, la lectura se acota a ESE lote (el de la corrida en curso)
    /// aunque no tenga filas: así un origen que devolvió 0 ahora no recicla un lote viejo.
    /// Los nombres de campo se traducen a columnas Value0xx vía Config_FieldMappings
    /// y se validan contra ^Value[0-9]{3}$ antes de armar el SQL (no hay inyección:
    /// los valores van siempre como parámetros Dapper y los operadores se validan
    /// contra un whitelist).
    /// </summary>
    public async Task<List<string>> GetStagingFieldValuesAsync(
        int endpointID, string nombreCampo,
        IReadOnlyList<(string Campo, string Op, string Valor)>? filtros = null,
        CancellationToken ct = default, long? loteActual = null)
    {
        using var conn = CreateConnection();

        // Columna Value0xx del campo pedido + de los campos de filtro
        async Task<string> ResolverColumnaAsync(string campo)
        {
            var col = await conn.QueryFirstOrDefaultAsync<string>(
                @"SELECT ColumnaStaging FROM Config_FieldMappings
                  WHERE EndpointID = @ep AND NombreCampoDestino = @campo AND EsActivo = 1",
                new { ep = endpointID, campo });

            if (col is null || !System.Text.RegularExpressions.Regex.IsMatch(col, @"^Value[0-9]{3}$"))
                throw new InvalidOperationException(
                    $"El campo '{campo}' no está mapeado (o el mapeo está inactivo) en el endpoint {endpointID}.");
            return col;
        }

        var columna = await ResolverColumnaAsync(nombreCampo);

        // Ruteo de la lectura de referencia por Config_Endpoints.TablaStagingDestino (la MISMA fuente
        // única que decide el writer). Un endpoint de CATÁLOGO se lee de Staging_Catalogo: versión única
        // por (endpoint, tenant), SIN lote y sólo filas vigentes — el "collect acotado al lote" + centinela
        // no aplica ahí (el catálogo no tiene lote). El resto (transaccional/snapshot) conserva la lectura
        // por lote. El collect histórico tampoco filtra por TenantId en Staging_GenericData, así que la
        // lectura de catálogo se mantiene endpoint-scoped (sin tenant) por consistencia.
        var tablaDestino = await conn.QueryFirstOrDefaultAsync<string>(
            "SELECT TablaStagingDestino FROM Config_Endpoints WHERE EndpointID = @ep",
            new { ep = endpointID });
        var esCatalogo = IntegraRH.Core.StagingSchema.EsTablaCatalogo(tablaDestino);

        var p = new DynamicParameters();
        p.Add("ep", endpointID);

        string where;
        if (esCatalogo)
        {
            where = @"EndpointID = @ep AND EsVigente = 1
                      AND {columna} IS NOT NULL AND TRIM({columna}) <> ''"
                      .Replace("{columna}", columna);
        }
        else
        {
            // Lote a leer: si la corrida en curso informa el suyo, se acota a ESE lote (aunque
            // tenga 0 filas: significa "el origen no trajo nada AHORA"). Sin loteActual, legacy:
            // último lote con datos del endpoint.
            var lote = loteActual;
            if (lote is null)
            {
                lote = await conn.QueryFirstOrDefaultAsync<long?>(
                    @"SELECT MAX(LoteID) FROM Staging_GenericData WHERE EndpointID = @ep",
                    new { ep = endpointID });
                if (!lote.HasValue) return new List<string>();
            }

            where = @"EndpointID = @ep AND LoteID = @lote
                      AND {columna} IS NOT NULL AND TRIM({columna}) <> ''"
                      .Replace("{columna}", columna);
            p.Add("lote", lote.Value);
        }

        if (filtros is not null)
        {
            int i = 0;
            foreach (var (campoF, opF, valorF) in filtros)
            {
                var colF = await ResolverColumnaAsync(campoF);
                var par  = $"f{i}";

                switch (opF)
                {
                    case "=":
                        where += $" AND {colF} = @{par}";
                        p.Add(par, valorF);
                        break;
                    case "!=":
                        // 'distinct' de SQL deja afuera los NULL; acá NULL también "distinto de"
                        where += $" AND ({colF} IS NULL OR {colF} <> @{par})";
                        p.Add(par, valorF);
                        break;
                    case "~=":
                        where += $" AND {colF} LIKE @{par} ESCAPE '\\'";
                        p.Add(par, "%" + EscapeLike(valorF) + "%");
                        break;
                    case ">" or ">=" or "<" or "<=":
                        // Comparación textual: válida para formatos yyyyMMdd(HHmmss) y numéricos cero-rellenos
                        where += $" AND {colF} {opF} @{par}";
                        p.Add(par, valorF);
                        break;
                    case "in":
                        var items = valorF.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                        if (items.Length == 0)
                            throw new InvalidOperationException(
                                $"Filtro 'in' sobre '{campoF}' sin valores.");
                        var nombres = items.Select((_, k) => $"@f{i}_{k}").ToList();
                        where += $" AND {colF} IN ({string.Join(",", nombres)})";
                        for (int k = 0; k < items.Length; k++) p.Add($"f{i}_{k}", items[k]);
                        break;
                    default:
                        throw new InvalidOperationException($"Operador de filtro no soportado: '{opF}'.");
                }
                i++;
            }
        }

        // Nombre de tabla hardcodeado por rama (nunca se interpola como variable: anti-inyección).
        // {columna} está validada contra ^Value[0-9]{3}$ y los valores de {where} van parametrizados.
        var sql = esCatalogo
            ? $@"SELECT DISTINCT {columna} FROM Staging_Catalogo
                 WHERE {where} ORDER BY {columna}"
            : $@"SELECT DISTINCT {columna} FROM Staging_GenericData
                 WHERE {where} ORDER BY {columna}";
        return (await conn.QueryAsync<string>(sql, p)).ToList();

        // Escapa los comodines de LIKE para que el valor se trate como texto literal.
        static string EscapeLike(string v) => v.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
    }

    /// <summary>
    /// Fallback de {{collect:...@alta:&lt;ep&gt;}}: id de la ultima alta exitosa del legajo. El
    /// nombre del campo de cuerpo se whitelistea (identificador JSON seguro) porque se interpola
    /// en la ruta de json_extract; el valor del legajo va parametrizado (anti-inyeccion).
    /// </summary>
    public async Task<string?> ObtenerIdDesdeAltaAsync(
        int endpointIDDestino, string campoLegajo, string valorLegajo,
        CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(campoLegajo) ||
            !System.Text.RegularExpressions.Regex.IsMatch(campoLegajo, @"^[A-Za-z_][A-Za-z0-9_]*$"))
            throw new InvalidOperationException(
                $"Nombre de campo de legajo invalido para la busqueda de alta: '{campoLegajo}'.");

        using var conn = CreateConnection();
        // Ruta JSON sin comillas: campoLegajo ya fue whitelisteado como identificador
        // (^[A-Za-z_][A-Za-z0-9_]*$), y SQLite solo tolera claves sin citar o entre comillas
        // DOBLES; citar con comillas simples ($.'campo') es legal sintácticamente pero NO
        // matchea (json_extract devuelve NULL), dejando el fallback silenciosamente muerto.
        var ruta = "$." + campoLegajo;
        return await conn.QueryFirstOrDefaultAsync<string>(
            @"SELECT TRIM(RespuestaDestino)
              FROM Outbound_PayloadQueue
              WHERE EndpointID_Destino = @ep AND Estado = 'ENVIADO'
                AND RespuestaDestino IS NOT NULL AND TRIM(RespuestaDestino) <> ''
                AND json_extract(PayloadJSON, @ruta) = @leg
              ORDER BY OutboundID DESC LIMIT 1",
            new { ep = endpointIDDestino, ruta, leg = valorLegajo });
    }

    // =========================================================================
    // CHECKPOINT INCREMENTAL: watermark tipado por (interfaz, endpoint)
    // =========================================================================

    public async Task<string?> GetCheckpointAsync(
        int interfaceID, int endpointID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var texto = await conn.QueryFirstOrDefaultAsync<string>(
            @"SELECT UltimoCheckpoint FROM Config_InterfaceCheckpoint
              WHERE InterfaceID = @iface AND EndpointID = @ep",
            new { iface = interfaceID, ep = endpointID });

        // Devolvemos el string canónico tal cual (puede ser una fecha 'yyyy-MM-dd HH:mm:ss',
        // un número, o texto). Null si no hay fila (cold-start → el motor NO aplica filtro).
        return string.IsNullOrWhiteSpace(texto) ? null : texto;
    }

    public async Task UpsertCheckpointAsync(
        int interfaceID, int endpointID, string valorCanonico,
        long? loteID = null, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.ExecuteAsync(
            @"INSERT INTO Config_InterfaceCheckpoint
                  (InterfaceID, EndpointID, UltimoCheckpoint, UltimoLoteID, FechaActualizacion)
              VALUES (@iface, @ep, @cp, @lote, datetime('now'))
              ON CONFLICT(InterfaceID, EndpointID)
              DO UPDATE SET UltimoCheckpoint   = excluded.UltimoCheckpoint,
                            UltimoLoteID       = excluded.UltimoLoteID,
                            FechaActualizacion = excluded.FechaActualizacion;",
            new { iface = interfaceID, ep = endpointID, cp = valorCanonico, lote = loteID });
    }

    public async Task<string?> GetMaxCheckpointAsync(
        long loteID, int endpointID, string columnaStaging, string tipo,
        CancellationToken ct = default)
    {
        // Validar columna staging (anti SQL-injection: solo ValueNNN).
        if (columnaStaging is null || !EsColumnaStagingValida(columnaStaging))
            throw new ArgumentException($"Nombre de columna staging inválida: '{columnaStaging}'.");

        using var conn = CreateConnection();
        // La tabla destino podria variar; para checkpoint usamos Staging_GenericData siempre.
        // SELECT para todas las filas del lote+endpoint con esa columna non-null.
        var crudos = await conn.QueryAsync<string?>(
            $@"SELECT [{columnaStaging}] FROM Staging_GenericData
               WHERE LoteID = @lote AND EndpointID = @ep
                 AND [{columnaStaging}] IS NOT NULL AND [{columnaStaging}] != ''",
            new { lote = loteID, ep = endpointID });

        return IntegraRH.Core.CheckpointValue.Max(tipo, crudos);
    }

    /// <summary>Valida el patron ValueNNN (001-{StagingSchema.MaxColumnas}) como nombre de columna staging.</summary>
    private static bool EsColumnaStagingValida(string col)
    {
        if (col.Length != IntegraRH.Core.StagingSchema.AnchoNombreColumna ||
            !col.StartsWith(IntegraRH.Core.StagingSchema.Prefijo, StringComparison.OrdinalIgnoreCase))
            return false;
        return int.TryParse(col.AsSpan(IntegraRH.Core.StagingSchema.Prefijo.Length), out var n)
            && n >= 1 && n <= IntegraRH.Core.StagingSchema.MaxColumnas;
    }

    // =========================================================================
    // STAGING: inserción dinámica basada en FieldMappings
    // =========================================================================

    public async Task<StagingResult> InsertStagingAsync(
        int endpointID, long loteID, string jsonArray,
        string? tenantId = null, bool modoIncremental = false, CancellationToken ct = default)
    {
        using var conn = CreateConnection();

        // Obtener mappings activos para este endpoint (incluye EsClaveNegocio)
        var mappings = (await conn.QueryAsync<ConfigFieldMapping>(
            @"SELECT JSON_Path, ColumnaStaging, NombreCampoDestino, EsClaveNegocio
              FROM Config_FieldMappings
              WHERE EndpointID = @id AND EsActivo = 1
              ORDER BY MappingID ASC",
            new { id = endpointID })).ToList();

        if (!mappings.Any())
            throw new InvalidOperationException(
                $"No hay field mappings activos para EndpointID {endpointID}.");

        // Para incremental: validar que haya al menos un campo clave de negocio
        var camposClave = mappings.Where(m => m.EsClaveNegocio).ToList();
        if (modoIncremental && camposClave.Count == 0)
            throw new InvalidOperationException(
                $"ModoIncremental activo para EndpointID {endpointID} pero no hay ningún " +
                $"Config_FieldMappings con EsClaveNegocio=1. Defina la clave de negocio.");

        // Parsear el JSON array — NO usar 'using' para que los JsonElement
        // sigan siendo válidos durante toda la inserción
        JsonDocument doc;
        JsonElement[] items;
        try
        {
            doc   = JsonDocument.Parse(jsonArray);
            items = doc.RootElement.EnumerateArray().ToArray();
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException(
                $"El JSON proporcionado no es un array válido: {ex.Message}");
        }

        if (items.Length == 0)
        {
            doc.Dispose();
            return StagingResult.Vacio;
        }

        // Construir INSERT dinámico
        // Columnas siempre presentes: EndpointID, LoteID, TenantId, TipoNovedad
        // + las columnas de staging según los mappings
        var cols   = new List<string> { "EndpointID", "LoteID", "TenantId", "TipoNovedad" };
        var pNames = new List<string> { "@EndpointID", "@LoteID", "@TenantId", "@TipoNovedad" };

        foreach (var m in mappings)
        {
            cols.Add(m.ColumnaStaging);
            pNames.Add($"@{m.ColumnaStaging}");
        }

        var insertSql = $@"
            INSERT INTO Staging_GenericData ({string.Join(", ", cols)})
            VALUES ({string.Join(", ", pNames)})";

        // TenantId normalizado a '' para la tabla de estado (SQLite UNIQUE no agrupa NULLs)
        var tenantKey = tenantId ?? string.Empty;

        await conn.OpenAsync(ct);
        using var tx = conn.BeginTransaction();
        int inserted = 0, nuevos = 0, modificados = 0, sinCambios = 0;

        try
        {
            foreach (var item in items)
            {
                // Resolver valores mapeados una sola vez
                var valores = mappings.ToDictionary(
                    m => m.ColumnaStaging,
                    m => GetJsonValue(item, m.JSON_Path));

                string? tipoNovedad = null;

                if (modoIncremental)
                {
                    // Clave de negocio = concatenación de los campos marcados (orden de mappings)
                    var clave = string.Join("||",
                        camposClave.Select(m => valores[m.ColumnaStaging] ?? ""));
                    // Hash de contenido = todos los campos mapeados (orden estable)
                    var hash = CalcularHash(mappings.Select(m => valores[m.ColumnaStaging] ?? ""));

                    var estado = await conn.QueryFirstOrDefaultAsync<RecordStateRow?>(
                        @"SELECT RecordStateID, HashContenido FROM Staging_RecordState
                          WHERE EndpointID = @ep AND TenantId = @tn AND ClaveNegocio = @cv",
                        new { ep = endpointID, tn = tenantKey, cv = clave }, tx);

                    if (estado is null)
                    {
                        tipoNovedad = "NUEVO";
                        nuevos++;
                        await conn.ExecuteAsync(
                            @"INSERT INTO Staging_RecordState
                                (EndpointID, TenantId, ClaveNegocio, HashContenido, UltimoLoteID)
                              VALUES (@ep, @tn, @cv, @hs, @lote)",
                            new { ep = endpointID, tn = tenantKey, cv = clave, hs = hash, lote = loteID }, tx);
                    }
                    else if (!string.Equals(estado.HashContenido, hash, StringComparison.Ordinal))
                    {
                        tipoNovedad = "MODIFICADO";
                        modificados++;
                        await conn.ExecuteAsync(
                            @"UPDATE Staging_RecordState
                              SET HashContenido = @hs, UltimoLoteID = @lote, FechaUltima = datetime('now')
                              WHERE RecordStateID = @rid",
                            new { hs = hash, lote = loteID, rid = estado.RecordStateID }, tx);
                    }
                    else
                    {
                        // Sin cambios → no se inserta en staging (se ignora, como se definió)
                        sinCambios++;
                        continue;
                    }
                }

                var p = new DynamicParameters();
                p.Add("@EndpointID",  endpointID);
                p.Add("@LoteID",      loteID);
                p.Add("@TenantId",    tenantId);
                p.Add("@TipoNovedad", tipoNovedad);
                foreach (var m in mappings)
                    p.Add($"@{m.ColumnaStaging}", valores[m.ColumnaStaging]);

                await conn.ExecuteAsync(insertSql, p, tx);
                inserted++;
            }

            tx.Commit();
        }
        catch
        {
            tx.Rollback();
            doc.Dispose();
            throw;
        }

        doc.Dispose();
        // En modo NO incremental no hay clasificación: todo lo recibido se inserta.
        // En incremental: Insertados = nuevos + modificados; SinCambios = ignorados.
        return new StagingResult(
            Recibidos:   items.Length,
            Nuevos:      modoIncremental ? nuevos : inserted,
            Modificados: modificados,
            SinCambios:  sinCambios,
            Insertados:  inserted);
    }

    private sealed class RecordStateRow
    {
        public long RecordStateID { get; set; }
        public string HashContenido { get; set; } = string.Empty;
    }

    /// <summary>SHA-256 (hex) de la concatenación de valores, para detectar cambios de contenido.</summary>
    private static string CalcularHash(IEnumerable<string> valores)
    {
        var texto = string.Join("\u001F", valores); // unit separator para evitar colisiones entre campos
        var bytes = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(texto));
        return Convert.ToHexString(bytes);
    }

    /// <summary>
    /// Extrae un valor de un JsonElement usando JsonPathNavigator (IntegraRH.Core).
    /// Soporta paths simples, anidados y con índices de array: results[0], results[*].
    /// </summary>
    private static string? GetJsonValue(JsonElement element, string jsonPath) =>
        IntegraRH.Core.Models.JsonPathNavigator.GetValue(element, jsonPath);

    // =========================================================================
    // CATÁLOGO PERSISTENTE (Staging_Catalogo): versión única por (endpoint, tenant)
    // =========================================================================

    public async Task<StagingResult> UpsertCatalogoAsync(
        int endpointID, string? tenantId, string jsonArray, long loteID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();

        // Mappings activos del endpoint de catálogo (mismo mecanismo que InsertStagingAsync).
        var mappings = (await conn.QueryAsync<ConfigFieldMapping>(
            @"SELECT JSON_Path, ColumnaStaging, NombreCampoDestino, EsClaveNegocio
              FROM Config_FieldMappings
              WHERE EndpointID = @id AND EsActivo = 1
              ORDER BY MappingID ASC",
            new { id = endpointID })).ToList();

        if (!mappings.Any())
            throw new InvalidOperationException(
                $"No hay field mappings activos para EndpointID {endpointID} (catálogo).");

        // El catálogo SIEMPRE opera por delta: la clave de negocio es la identidad de la fila.
        var camposClave = mappings.Where(m => m.EsClaveNegocio).ToList();
        if (camposClave.Count == 0)
            throw new InvalidOperationException(
                $"El endpoint de catálogo {endpointID} no tiene ningún Config_FieldMappings con " +
                $"EsClaveNegocio=1. La clave de negocio es obligatoria para el delta del catálogo.");

        JsonDocument doc;
        JsonElement[] items;
        try
        {
            doc   = JsonDocument.Parse(jsonArray);
            items = doc.RootElement.EnumerateArray().ToArray();
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException(
                $"El JSON proporcionado no es un array válido: {ex.Message}");
        }

        if (items.Length == 0)
        {
            doc.Dispose();
            return StagingResult.Vacio;
        }

        // TenantId normalizado a '' (SQLite UNIQUE no agrupa NULLs; la clave del catálogo lo exige).
        var tenantKey = tenantId ?? string.Empty;

        // INSERT (NUEVO) y UPDATE (MODIFICADO) dinámicos: columnas fijas + ValueNNN de los mappings.
        var colsIns = new List<string> { "EndpointID", "TenantId", "ClaveNegocio", "HashContenido", "Origen", "EsVigente", "UltimoLoteID" };
        var valsIns = new List<string> { "@EndpointID", "@TenantId", "@ClaveNegocio", "@HashContenido", "'AUTO'", "1", "@UltimoLoteID" };
        var setsUpd = new List<string> { "HashContenido=@HashContenido", "UltimoLoteID=@UltimoLoteID", "EsVigente=1", "FechaUltima=datetime('now')" };
        foreach (var m in mappings)
        {
            colsIns.Add(m.ColumnaStaging);
            valsIns.Add($"@{m.ColumnaStaging}");
            setsUpd.Add($"{m.ColumnaStaging}=@{m.ColumnaStaging}");
        }
        var insertSql = $"INSERT INTO Staging_Catalogo ({string.Join(", ", colsIns)}) VALUES ({string.Join(", ", valsIns)})";
        var updateSql = $"UPDATE Staging_Catalogo SET {string.Join(", ", setsUpd)} WHERE CatalogoID=@CatalogoID";
        const string touchSql =
            @"UPDATE Staging_Catalogo SET UltimoLoteID=@UltimoLoteID, EsVigente=1, FechaUltima=datetime('now')
              WHERE CatalogoID=@CatalogoID";

        await conn.OpenAsync(ct);
        using var tx = conn.BeginTransaction();
        int nuevos = 0, modificados = 0, sinCambios = 0, conflictos = 0, insertados = 0;

        try
        {
            foreach (var item in items)
            {
                var valores = mappings.ToDictionary(
                    m => m.ColumnaStaging,
                    m => GetJsonValue(item, m.JSON_Path));

                var clave = string.Join("||", camposClave.Select(m => valores[m.ColumnaStaging] ?? ""));
                var hash  = CalcularHash(mappings.Select(m => valores[m.ColumnaStaging] ?? ""));

                var existente = await conn.QueryFirstOrDefaultAsync<CatalogoRow?>(
                    @"SELECT CatalogoID, HashContenido, Origen, EsVigente FROM Staging_Catalogo
                      WHERE EndpointID = @ep AND TenantId = @tn AND ClaveNegocio = @cv",
                    new { ep = endpointID, tn = tenantKey, cv = clave }, tx);

                if (existente is null)
                {
                    var p = new DynamicParameters();
                    p.Add("@EndpointID",    endpointID);
                    p.Add("@TenantId",      tenantKey);
                    p.Add("@ClaveNegocio",  clave);
                    p.Add("@HashContenido", hash);
                    p.Add("@UltimoLoteID",  loteID);
                    foreach (var m in mappings)
                        p.Add($"@{m.ColumnaStaging}", valores[m.ColumnaStaging]);
                    await conn.ExecuteAsync(insertSql, p, tx);
                    nuevos++; insertados++;
                }
                else if (string.Equals(existente.Origen, "MANUAL", StringComparison.OrdinalIgnoreCase))
                {
                    // Fila MANUAL: el refresh AUTO NO la pisa (override deliberado gana).
                    if (string.Equals(existente.HashContenido, hash, StringComparison.Ordinal))
                        sinCambios++;   // acuerdo AUTO↔MANUAL
                    else
                        conflictos++;   // desacuerdo: se flaggea, sin pisar el valor MANUAL
                }
                else if (!string.Equals(existente.HashContenido, hash, StringComparison.Ordinal))
                {
                    var p = new DynamicParameters();
                    p.Add("@CatalogoID",    existente.CatalogoID);
                    p.Add("@HashContenido", hash);
                    p.Add("@UltimoLoteID",  loteID);
                    foreach (var m in mappings)
                        p.Add($"@{m.ColumnaStaging}", valores[m.ColumnaStaging]);
                    await conn.ExecuteAsync(updateSql, p, tx);
                    modificados++; insertados++;
                }
                else
                {
                    // Sin cambios: tocar UltimoLoteID/FechaUltima para que el retire no la retire.
                    await conn.ExecuteAsync(touchSql,
                        new { UltimoLoteID = loteID, existente.CatalogoID }, tx);
                    sinCambios++;
                }
            }

            tx.Commit();
        }
        catch
        {
            tx.Rollback();
            doc.Dispose();
            throw;
        }

        doc.Dispose();

        if (conflictos > 0)
            _logger?.LogWarning(
                "[Catálogo] EndpointID {Ep} (tenant '{Tn}'): {N} fila(s) MANUAL en desacuerdo con la " +
                "captura AUTO. No se pisaron (override MANUAL gana); requieren revisión.",
                endpointID, tenantKey, conflictos);

        return new StagingResult(
            Recibidos:   items.Length,
            Nuevos:      nuevos,
            Modificados: modificados,
            SinCambios:  sinCambios,
            Insertados:  insertados);
    }

    public async Task<int> RetirarCatalogoAusentesAsync(
        int endpointID, string? tenantId, long loteID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        var tenantKey = tenantId ?? string.Empty;

        // Baja lógica de las filas AUTO de este (endpoint,tenant) que la captura completa no tocó.
        // Nunca hard-delete; jamás toca filas MANUAL (Origen='MANUAL' queda fuera del WHERE).
        var retirados = await conn.ExecuteAsync(
            @"UPDATE Staging_Catalogo
              SET EsVigente = 0, FechaUltima = datetime('now')
              WHERE EndpointID = @ep AND TenantId = @tn AND Origen = 'AUTO'
                AND EsVigente = 1 AND (UltimoLoteID IS NULL OR UltimoLoteID <> @lote)",
            new { ep = endpointID, tn = tenantKey, lote = loteID });

        // La captura completa revalida las referencias del crosswalk de este tenant.
        // No deriva traducciones nuevas: sólo confirma códigos ya configurados contra filas AUTO.
        var referencias = (await GetCodigoEquivalenciasAsync(tenantKey, ct: ct))
            .Where(e => e.EndpointIDDestino == endpointID).ToList();
        if (referencias.Count > 0)
        {
            var confirmados = (await conn.QueryAsync<string>(
                @"SELECT ClaveNegocio FROM Staging_Catalogo WHERE EndpointID=@ep AND TenantId=@tn
                  AND Origen='AUTO' AND EsVigente=1 AND UltimoLoteID=@lote",
                new { ep = endpointID, tn = tenantKey, lote = loteID })).ToHashSet(StringComparer.Ordinal);
            var propuestas = referencias.Where(e => confirmados.Contains(e.ValorDestino)).ToList();
            await ReconciliarCrosswalkAsync(propuestas, $"catalogo-lote-{loteID}", ct);
            foreach (var pendiente in referencias.Where(e => !confirmados.Contains(e.ValorDestino)))
                _logger?.LogWarning(
                    "[Crosswalk] Equivalencia {Id}, catálogo {Ep}, tenant {Tenant}: referencia no confirmada por la captura AUTO; se conserva para revisión.",
                    pendiente.EquivalenciaID, endpointID, tenantKey);
        }
        return retirados;
    }

    /// <summary>
    /// Carga manual de filas de catálogo (Origen='MANUAL') contra Staging_Catalogo, para endpoints
    /// virtuales (SinApi) o para corregir/completar un catálogo capturado. A diferencia de
    /// <see cref="UpsertCatalogoAsync"/> (que parsea JSON de API vía JSON_Path), aquí cada fila es un
    /// diccionario NombreCampoDestino → valor; los Config_FieldMappings del endpoint definen las columnas
    /// (ColumnaStaging) y la clave de negocio (EsClaveNegocio). El override MANUAL gana: inserta si la clave
    /// no existe y pisa (valores + Origen='MANUAL') si existe, sea AUTO o MANUAL. Repone las filas
    /// retiradas aunque su contenido sea idéntico. UltimoLoteID es NULL al insertar; al editar se
    /// conserva como referencia a la captura anterior. <see cref="RetirarCatalogoAusentesAsync"/>
    /// nunca retira filas MANUAL.
    /// </summary>
    public async Task<StagingResult> CargarCatalogoManualAsync(
        int endpointID, string? tenantId,
        IReadOnlyList<IReadOnlyDictionary<string, string?>> filas,
        string? modificadoPor, CancellationToken ct = default)
    {
        if (filas is null || filas.Count == 0) return StagingResult.Vacio;

        using var conn = CreateConnection();

        var mappings = (await conn.QueryAsync<ConfigFieldMapping>(
            @"SELECT JSON_Path, ColumnaStaging, NombreCampoDestino, EsClaveNegocio
              FROM Config_FieldMappings
              WHERE EndpointID = @id AND EsActivo = 1
              ORDER BY MappingID ASC",
            new { id = endpointID })).ToList();

        if (mappings.Count == 0)
            throw new InvalidOperationException(
                $"No hay field mappings activos para EndpointID {endpointID} (catálogo manual).");

        var camposClave = mappings.Where(m => m.EsClaveNegocio).ToList();
        if (camposClave.Count == 0)
            throw new InvalidOperationException(
                $"El endpoint de catálogo {endpointID} no tiene ningún Config_FieldMappings con " +
                $"EsClaveNegocio=1. La clave de negocio es obligatoria para el catálogo.");

        var tenantKey = tenantId ?? string.Empty;

        // NombreCampoDestino (clave lógica de entrada, insensible a mayúsculas) → ColumnaStaging.
        var colPorNombre = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in mappings) colPorNombre[m.NombreCampoDestino] = m.ColumnaStaging;

        var colsIns = new List<string> { "EndpointID", "TenantId", "ClaveNegocio", "HashContenido", "Origen", "EsVigente", "ModificadoPor" };
        var valsIns = new List<string> { "@EndpointID", "@TenantId", "@ClaveNegocio", "@HashContenido", "'MANUAL'", "1", "@ModificadoPor" };
        var setsUpd = new List<string> { "HashContenido=@HashContenido", "Origen='MANUAL'", "EsVigente=1", "ModificadoPor=@ModificadoPor", "FechaUltima=datetime('now')" };
        foreach (var m in mappings)
        {
            colsIns.Add(m.ColumnaStaging);
            valsIns.Add($"@{m.ColumnaStaging}");
            setsUpd.Add($"{m.ColumnaStaging}=@{m.ColumnaStaging}");
        }
        var insertSql = $"INSERT INTO Staging_Catalogo ({string.Join(", ", colsIns)}) VALUES ({string.Join(", ", valsIns)})";
        var updateSql = $"UPDATE Staging_Catalogo SET {string.Join(", ", setsUpd)} WHERE CatalogoID=@CatalogoID";

        await conn.OpenAsync(ct);
        using var tx = conn.BeginTransaction();
        int nuevos = 0, modificados = 0, sinCambios = 0, insertados = 0;

        try
        {
            foreach (var fila in filas)
            {
                // Resolver ColumnaStaging → valor a partir de la clave lógica (NombreCampoDestino).
                var valores = mappings.ToDictionary(m => m.ColumnaStaging, _ => (string?)null);
                foreach (var kv in fila)
                    if (colPorNombre.TryGetValue(kv.Key, out var col))
                        valores[col] = kv.Value;

                var clave = string.Join("||", camposClave.Select(m => valores[m.ColumnaStaging] ?? ""));
                var hash  = CalcularHash(mappings.Select(m => valores[m.ColumnaStaging] ?? ""));

                var existente = await conn.QueryFirstOrDefaultAsync<CatalogoRow?>(
                    @"SELECT CatalogoID, HashContenido, Origen, EsVigente FROM Staging_Catalogo
                      WHERE EndpointID = @ep AND TenantId = @tn AND ClaveNegocio = @cv",
                    new { ep = endpointID, tn = tenantKey, cv = clave }, tx);

                if (existente is null)
                {
                    var p = new DynamicParameters();
                    p.Add("@EndpointID",    endpointID);
                    p.Add("@TenantId",      tenantKey);
                    p.Add("@ClaveNegocio",  clave);
                    p.Add("@HashContenido", hash);
                    p.Add("@ModificadoPor", modificadoPor);
                    foreach (var m in mappings)
                        p.Add($"@{m.ColumnaStaging}", valores[m.ColumnaStaging]);
                    await conn.ExecuteAsync(insertSql, p, tx);
                    nuevos++; insertados++;
                }
                else if (!string.Equals(existente.HashContenido, hash, StringComparison.Ordinal)
                         || !string.Equals(existente.Origen, "MANUAL", StringComparison.OrdinalIgnoreCase)
                         || !existente.EsVigente)
                {
                    // Override manual deliberado: MANUAL gana (pisa AUTO, o actualiza MANUAL previo).
                    var p = new DynamicParameters();
                    p.Add("@CatalogoID",    existente.CatalogoID);
                    p.Add("@HashContenido", hash);
                    p.Add("@ModificadoPor", modificadoPor);
                    foreach (var m in mappings)
                        p.Add($"@{m.ColumnaStaging}", valores[m.ColumnaStaging]);
                    await conn.ExecuteAsync(updateSql, p, tx);
                    modificados++; insertados++;
                }
                else
                {
                    sinCambios++; // ya MANUAL y con idéntico contenido
                }
            }

            tx.Commit();
        }
        catch
        {
            tx.Rollback();
            throw;
        }

        return new StagingResult(
            Recibidos:   filas.Count,
            Nuevos:      nuevos,
            Modificados: modificados,
            SinCambios:  sinCambios,
            Insertados:  insertados);
    }

    /// <summary>
    /// Acción EXPLÍCITA de limpieza del catálogo de un (endpoint, tenant) — el "Recargar/Limpiar catálogo"
    /// del diseño. A diferencia del refresh automático (<see cref="UpsertCatalogoAsync"/> +
    /// <see cref="RetirarCatalogoAusentesAsync"/>, que sólo retira AUTO ausentes y jamás toca MANUAL), esta
    /// orden humana limpia TODAS las filas del (endpoint, tenant): por defecto baja lógica (<c>EsVigente=0</c>);
    /// con <paramref name="hardDelete"/>=true las borra físicamente. Staging_Catalogo NO participa de
    /// <see cref="PurgarHistoricoAsync"/> (no está keyed por lote); su único vaciado es esta acción.
    /// "Recargar" = limpiar (opcional) + volver a correr la interfaz CATALOGO (el delta la reconstruye).
    /// Devuelve la cantidad de filas afectadas.
    /// </summary>
    public async Task<int> LimpiarCatalogoAsync(
        int endpointID, string? tenantId, bool hardDelete = false, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        var tenantKey = tenantId ?? string.Empty;

        return hardDelete
            ? await conn.ExecuteAsync(
                "DELETE FROM Staging_Catalogo WHERE EndpointID = @ep AND TenantId = @tn",
                new { ep = endpointID, tn = tenantKey })
            : await conn.ExecuteAsync(
                @"UPDATE Staging_Catalogo SET EsVigente = 0, FechaUltima = datetime('now')
                  WHERE EndpointID = @ep AND TenantId = @tn AND EsVigente = 1",
                new { ep = endpointID, tn = tenantKey });
    }

    public async Task<List<CatalogoFila>> GetCatalogoAsync(
        int endpointID, string? tenantId, bool soloVigentes = true, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var tenantKey = tenantId ?? string.Empty;

        // Mapa ColumnaStaging(Value0xx) -> NombreCampoDestino del endpoint (igual que GetStagingLoteAsync):
        // traduce las columnas físicas del catálogo a nombres de campo legibles para la UI.
        var mapRows = (await conn.QueryAsync<dynamic>(
            @"SELECT ColumnaStaging, NombreCampoDestino
              FROM Config_FieldMappings
              WHERE EsActivo = 1 AND EndpointID = @ep",
            new { ep = endpointID })).ToList();

        var colANombre = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in mapRows)
            colANombre[(string)m.ColumnaStaging] = (string)m.NombreCampoDestino;

        // Sólo las Value0xx realmente mapeadas, validadas contra ^Value[0-9]{3}$ antes de interpolar
        // (whitelist anti-inyección, igual que GetStagingLoteAsync); los filtros van parametrizados.
        var columnas = colANombre.Keys
            .Where(c => System.Text.RegularExpressions.Regex.IsMatch(c, @"^Value[0-9]{3}$"))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToList();

        var selectCols = new List<string>
            { "CatalogoID", "EndpointID", "TenantId", "ClaveNegocio", "Origen", "EsVigente",
              "UltimoLoteID", "FechaPrimera", "FechaUltima", "ModificadoPor" };
        selectCols.AddRange(columnas.Select(c => $"[{c}]"));

        var rows = (await conn.QueryAsync<dynamic>(
            $@"SELECT {string.Join(", ", selectCols)} FROM Staging_Catalogo
               WHERE EndpointID = @ep AND TenantId = @tn AND (@vig = 0 OR EsVigente = 1)
               ORDER BY ClaveNegocio",
            new { ep = endpointID, tn = tenantKey, vig = soloVigentes ? 1 : 0 })).ToList();

        var result = new List<CatalogoFila>();
        foreach (var r in rows)
        {
            var dict = (IDictionary<string, object?>)r;
            object? Get(string k) => dict.TryGetValue(k, out var v) ? v : null;
            var fila = new CatalogoFila
            {
                CatalogoID    = Convert.ToInt32(Get("CatalogoID")),
                EndpointID    = Convert.ToInt32(Get("EndpointID")),
                TenantId      = (Get("TenantId") as string) ?? tenantKey,
                ClaveNegocio  = (Get("ClaveNegocio") as string) ?? string.Empty,
                Origen        = (Get("Origen") as string) ?? "AUTO",
                EsVigente     = Get("EsVigente") is { } ev && ev is not DBNull && Convert.ToInt64(ev) == 1,
                UltimoLoteID  = Get("UltimoLoteID") is { } ul && ul is not DBNull ? Convert.ToInt32(ul) : null,
                FechaPrimera  = ParseDateTime(Get("FechaPrimera")),
                FechaUltima   = ParseDateTime(Get("FechaUltima")),
                ModificadoPor = Get("ModificadoPor") as string,
            };
            foreach (var (col, nombre) in colANombre)
            {
                var val = Get(col);
                if (val is not null && val is not DBNull)
                    fila.Campos[nombre] = val.ToString();
            }
            result.Add(fila);
        }
        return result;
    }

    private sealed class CatalogoRow
    {
        public long CatalogoID { get; set; }
        public string? HashContenido { get; set; }
        public string Origen { get; set; } = string.Empty;
        public bool EsVigente { get; set; }
    }

    // =========================================================================
    // CROSSWALK DE TRADUCCIÓN DE CÓDIGOS
    //   Config_CatalogoDominios (diccionario) + Config_CodigoEquivalencias (filas).
    //   El motor resuelve por DATOS (tenant, dominio, campoLogico, codigoOrigen);
    //   nunca por el literal del Codigo. Provenance AUTO/MANUAL con baja lógica.
    // =========================================================================

    public async Task<List<ConfigCatalogoDominio>> GetCatalogoDominiosAsync(CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var rows = await conn.QueryAsync<dynamic>(
            @"SELECT DominioID, Codigo, Nombre, Descripcion
              FROM Config_CatalogoDominios ORDER BY DominioID");
        var result = new List<ConfigCatalogoDominio>();
        foreach (var row in rows) result.Add(MapDominio(row));
        return result;
    }

    public async Task<int> SaveCatalogoDominioAsync(ConfigCatalogoDominio dominio, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(dominio.Codigo))
            throw new InvalidOperationException("El Codigo del dominio de traducción es obligatorio.");
        if (string.IsNullOrWhiteSpace(dominio.Nombre))
            throw new InvalidOperationException("El Nombre del dominio de traducción es obligatorio.");

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);

        // Upsert por Codigo (UNIQUE): conserva el DominioID si el dominio ya existe.
        await conn.ExecuteAsync(
            @"INSERT INTO Config_CatalogoDominios (Codigo, Nombre, Descripcion)
              VALUES (@Codigo, @Nombre, @Descripcion)
              ON CONFLICT(Codigo) DO UPDATE SET
                  Nombre      = excluded.Nombre,
                  Descripcion = excluded.Descripcion",
            new { dominio.Codigo, dominio.Nombre, dominio.Descripcion });

        return (int)await conn.ExecuteScalarAsync<long>(
            "SELECT DominioID FROM Config_CatalogoDominios WHERE Codigo = @Codigo",
            new { dominio.Codigo });
    }

    public async Task<List<ConfigCodigoEquivalencia>> GetCodigoEquivalenciasAsync(
        string? tenantId = null, int? dominioID = null, bool soloVigentes = true,
        CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var rows = await conn.QueryAsync<dynamic>(
            @"SELECT EquivalenciaID, TenantId, DominioID, CampoLogico, CodigoOrigen, ValorDestino,
                     EndpointIDDestino, Origen, EsVigente, ModificadoPor, FechaCreacion, FechaModificacion
              FROM Config_CodigoEquivalencias
              WHERE (@tn  IS NULL OR TenantId  = @tn)
                AND (@dom IS NULL OR DominioID = @dom)
                AND (@vig = 0     OR EsVigente = 1)
              ORDER BY DominioID, CampoLogico, CodigoOrigen",
            new { tn = tenantId, dom = dominioID, vig = soloVigentes ? 1 : 0 });
        var result = new List<ConfigCodigoEquivalencia>();
        foreach (var row in rows) result.Add(MapEquivalencia(row));
        return result;
    }

    public async Task<int> SaveCodigoEquivalenciaAsync(
        ConfigCodigoEquivalencia equivalencia, CancellationToken ct = default)
    {
        if (equivalencia.DominioID <= 0)
            throw new InvalidOperationException("El DominioID de la equivalencia es obligatorio.");
        if (string.IsNullOrWhiteSpace(equivalencia.CampoLogico))
            throw new InvalidOperationException("El CampoLogico de la equivalencia es obligatorio.");
        if (equivalencia.ValorDestino is null)
            throw new InvalidOperationException("El ValorDestino de la equivalencia es obligatorio.");

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);

        if (await conn.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM Config_CatalogoDominios WHERE DominioID=@id",
                new { id = equivalencia.DominioID }) == 0)
            throw new InvalidOperationException("El dominio de traducción no existe.");
        await ValidarReferenciaCrosswalkAsync(conn, equivalencia);

        if (equivalencia.EquivalenciaID > 0 && await conn.ExecuteScalarAsync<int>(
                @"SELECT COUNT(*) FROM Config_CodigoEquivalencias
                  WHERE EquivalenciaID=@EquivalenciaID AND TenantId=@TenantId AND DominioID=@DominioID
                    AND CampoLogico=@CampoLogico AND CodigoOrigen=@CodigoOrigen", equivalencia) == 0)
            throw new InvalidOperationException("La clave de una equivalencia guardada no se puede cambiar; déla de baja y cree otra.");

        // Clave de resolución normalizada: TenantId/CodigoOrigen '' (no NULL) para que el UNIQUE agrupe.
        var tenantKey    = equivalencia.TenantId ?? string.Empty;
        var codigoOrigen = equivalencia.CodigoOrigen ?? string.Empty;
        var origen       = string.IsNullOrWhiteSpace(equivalencia.Origen) ? "MANUAL" : equivalencia.Origen;

        // Upsert por la clave (UNIQUE TenantId, DominioID, CampoLogico, CodigoOrigen). FechaCreacion
        // sólo se estampa en el INSERT (DEFAULT); el UPDATE preserva la creación y toca FechaModificacion.
        await conn.ExecuteAsync(
            @"INSERT INTO Config_CodigoEquivalencias
                  (TenantId, DominioID, CampoLogico, CodigoOrigen, ValorDestino, EndpointIDDestino,
                   Origen, EsVigente, ModificadoPor, FechaModificacion)
              VALUES
                  (@TenantId, @DominioID, @CampoLogico, @CodigoOrigen, @ValorDestino, @EndpointIDDestino,
                   @Origen, @EsVigente, @ModificadoPor, datetime('now'))
              ON CONFLICT(TenantId, DominioID, CampoLogico, CodigoOrigen) DO UPDATE SET
                  ValorDestino      = excluded.ValorDestino,
                  EndpointIDDestino = excluded.EndpointIDDestino,
                  Origen            = excluded.Origen,
                  EsVigente         = excluded.EsVigente,
                  ModificadoPor     = excluded.ModificadoPor,
                  FechaModificacion = datetime('now')",
            new
            {
                TenantId     = tenantKey,
                equivalencia.DominioID,
                CampoLogico  = equivalencia.CampoLogico,
                CodigoOrigen = codigoOrigen,
                equivalencia.ValorDestino,
                equivalencia.EndpointIDDestino,
                Origen       = origen,
                EsVigente    = equivalencia.EsVigente ? 1 : 0,
                equivalencia.ModificadoPor,
            });

        return (int)await conn.ExecuteScalarAsync<long>(
            @"SELECT EquivalenciaID FROM Config_CodigoEquivalencias
              WHERE TenantId = @tn AND DominioID = @dom AND CampoLogico = @cl AND CodigoOrigen = @co",
            new { tn = tenantKey, dom = equivalencia.DominioID, cl = equivalencia.CampoLogico, co = codigoOrigen });
    }

    private static async Task ValidarReferenciaCrosswalkAsync(
        SqliteConnection conn, ConfigCodigoEquivalencia equivalencia)
    {
        if (equivalencia.EndpointIDDestino is not int ep || !equivalencia.EsVigente) return;
        var tabla = await conn.ExecuteScalarAsync<string>(
            "SELECT TablaStagingDestino FROM Config_Endpoints WHERE EndpointID=@ep", new { ep });
        if (tabla is null || !IntegraRH.Core.StagingSchema.EsTablaCatalogo(tabla))
            throw new InvalidOperationException("El endpoint de referencia no es un catálogo.");
        var existe = await conn.ExecuteScalarAsync<int>(
            @"SELECT COUNT(*) FROM Staging_Catalogo
              WHERE EndpointID=@ep AND TenantId=@tn AND EsVigente=1 AND ClaveNegocio=@valor",
            new { ep, tn = equivalencia.TenantId ?? string.Empty, valor = equivalencia.ValorDestino });
        if (existe == 0)
            throw new InvalidOperationException(
                $"El valor destino no existe o está retirado en el catálogo #{ep} del tenant seleccionado.");
    }

    public async Task<int> SetCodigoEquivalenciaVigenciaAsync(
        int equivalenciaID, bool vigente, string? modificadoPor = null, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        if (vigente)
        {
            var fila = await conn.QuerySingleOrDefaultAsync<ConfigCodigoEquivalencia>(
                "SELECT * FROM Config_CodigoEquivalencias WHERE EquivalenciaID=@id", new { id = equivalenciaID });
            if (fila is null) return 0;
            fila.EsVigente = true;
            await ValidarReferenciaCrosswalkAsync(conn, fila);
        }
        // Baja lógica / reposición: nunca borrado físico (una equivalencia retirada puede reactivarse).
        return await conn.ExecuteAsync(
            @"UPDATE Config_CodigoEquivalencias
              SET EsVigente = @vig, ModificadoPor = @mp, FechaModificacion = datetime('now')
              WHERE EquivalenciaID = @id",
            new { id = equivalenciaID, vig = vigente ? 1 : 0, mp = modificadoPor });
    }

    public async Task<CrosswalkFlipResult> ReconciliarCrosswalkAsync(
        IReadOnlyList<ConfigCodigoEquivalencia> propuestasAuto,
        string? modificadoPor = null, CancellationToken ct = default)
    {
        if (propuestasAuto is null || propuestasAuto.Count == 0)
            return CrosswalkFlipResult.Vacio;

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        using var tx = conn.BeginTransaction();
        int insertados = 0, promovidos = 0, modificados = 0, sinCambios = 0, conflictos = 0;

        try
        {
            foreach (var p in propuestasAuto)
            {
                ct.ThrowIfCancellationRequested();
                // Propuesta inválida: se ignora (no rompe la reconciliación del resto).
                if (p.DominioID <= 0 || string.IsNullOrWhiteSpace(p.CampoLogico) || p.ValorDestino is null)
                    continue;

                var tenantKey    = p.TenantId ?? string.Empty;
                var codigoOrigen = p.CodigoOrigen ?? string.Empty;
                var valorAuto    = p.ValorDestino;

                var existente = await conn.QueryFirstOrDefaultAsync<dynamic>(
                    @"SELECT EquivalenciaID, ValorDestino, Origen FROM Config_CodigoEquivalencias
                      WHERE TenantId = @tn AND DominioID = @dom AND CampoLogico = @cl AND CodigoOrigen = @co",
                    new { tn = tenantKey, dom = p.DominioID, cl = p.CampoLogico, co = codigoOrigen }, tx);

                if (existente is null)
                {
                    await conn.ExecuteAsync(
                        @"INSERT INTO Config_CodigoEquivalencias
                              (TenantId, DominioID, CampoLogico, CodigoOrigen, ValorDestino, EndpointIDDestino,
                               Origen, EsVigente, ModificadoPor, FechaModificacion)
                          VALUES (@tn, @dom, @cl, @co, @vd, @ep, 'AUTO', 1, @mp, datetime('now'))",
                        new { tn = tenantKey, dom = p.DominioID, cl = p.CampoLogico, co = codigoOrigen,
                              vd = valorAuto, ep = p.EndpointIDDestino, mp = modificadoPor }, tx);
                    insertados++;
                    continue;
                }

                var id             = (long)existente.EquivalenciaID;
                var valorExistente = (string?)existente.ValorDestino ?? string.Empty;
                var origenExistente = (string?)existente.Origen ?? string.Empty;
                var acuerdo = string.Equals(valorExistente.Trim(), valorAuto.Trim(),
                    StringComparison.OrdinalIgnoreCase);

                if (string.Equals(origenExistente, "MANUAL", StringComparison.OrdinalIgnoreCase))
                {
                    if (acuerdo)
                    {
                        // Acuerdo AUTO↔MANUAL: promover a AUTO/validada (la auditoría lo refleja).
                        await conn.ExecuteAsync(
                            @"UPDATE Config_CodigoEquivalencias
                              SET Origen = 'AUTO', ValorDestino = @vd, EndpointIDDestino = @ep,
                                  ModificadoPor = @mp, FechaModificacion = datetime('now')
                              WHERE EquivalenciaID = @id",
                            new { id, vd = valorAuto, ep = p.EndpointIDDestino, mp = modificadoPor }, tx);
                        promovidos++;
                    }
                    else
                    {
                        // Desacuerdo: el override MANUAL gana (no se pisa); se flaggea para revisión.
                        conflictos++;
                    }
                }
                else if (!acuerdo)
                {
                    // Fila AUTO con valor distinto: refresh AUTO (última derivación gana).
                    await conn.ExecuteAsync(
                        @"UPDATE Config_CodigoEquivalencias
                          SET ValorDestino = @vd, EndpointIDDestino = @ep, Origen = 'AUTO', EsVigente = 1,
                              ModificadoPor = @mp, FechaModificacion = datetime('now')
                          WHERE EquivalenciaID = @id",
                        new { id, vd = valorAuto, ep = p.EndpointIDDestino, mp = modificadoPor }, tx);
                    modificados++;
                }
                else
                {
                    sinCambios++;
                }
            }

            tx.Commit();
        }
        catch
        {
            tx.Rollback();
            throw;
        }

        if (conflictos > 0)
            _logger?.LogWarning(
                "[Crosswalk] {N} fila(s) MANUAL en desacuerdo con la derivación AUTO. No se pisaron " +
                "(override MANUAL gana); requieren revisión.", conflictos);

        return new CrosswalkFlipResult(insertados, promovidos, modificados, sinCambios, conflictos);
    }

    private static ConfigCatalogoDominio MapDominio(dynamic row) => new()
    {
        DominioID   = (int)(long)row.DominioID,
        Codigo      = (string)row.Codigo,
        Nombre      = (string)row.Nombre,
        Descripcion = (string?)row.Descripcion,
    };

    private static ConfigCodigoEquivalencia MapEquivalencia(dynamic row) => new()
    {
        EquivalenciaID    = (int)(long)row.EquivalenciaID,
        TenantId          = (string)row.TenantId,
        DominioID         = (int)(long)row.DominioID,
        CampoLogico       = (string)row.CampoLogico,
        CodigoOrigen      = (string)row.CodigoOrigen,
        ValorDestino      = (string)row.ValorDestino,
        EndpointIDDestino = row.EndpointIDDestino is null ? null : (int?)(long)row.EndpointIDDestino,
        Origen            = (string)row.Origen,
        EsVigente         = (long)row.EsVigente == 1,
        ModificadoPor     = (string?)row.ModificadoPor,
        FechaCreacion     = ParseDateTime(row.FechaCreacion),
        FechaModificacion = ParseDateTime(row.FechaModificacion),
    };

    // =========================================================================
    // OUTBOUND QUEUE
    // =========================================================================

    public async Task EnqueueOutboundAsync(
        long loteID, int interfaceID, int endpointIDDestino,
        string payloadJson, string? pathVariables = null, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.ExecuteAsync(
            @"INSERT INTO Outbound_PayloadQueue
                (LoteID, InterfaceID, EndpointID_Destino, PayloadJSON, PathVariables, Estado)
              VALUES (@LoteID, @InterfaceID, @EndpointID, @Payload, @PathVariables, 'PENDIENTE')",
            new { LoteID = loteID, InterfaceID = interfaceID,
                  EndpointID = endpointIDDestino, Payload = payloadJson,
                  PathVariables = pathVariables });
    }

    /// <summary>
    /// Cola outbound por ENDPOINT DESTINO: incluye 'PENDIENTE' y 'REINTENTO'
    /// (los 'REINTENTO' de lotes anteriores se reintentan en la próxima corrida
    /// del paso OUTBOUND hacia ese destino). 'ERROR' = dead-letter, excluido.
    /// </summary>
    public async Task<List<OutboundPayload>> GetPendingOutboundAsync(
        int endpointIDDestino, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        return (await conn.QueryAsync<OutboundPayload>(
            @"SELECT OutboundID, LoteID, InterfaceID, EndpointID_Destino,
                     PayloadJSON, Estado, Intentos, PathVariables
              FROM Outbound_PayloadQueue
              WHERE EndpointID_Destino = @EndpointID
                AND Estado IN ('PENDIENTE', 'REINTENTO')
              ORDER BY OutboundID ASC",
            new { EndpointID = endpointIDDestino })).ToList();
    }

    public async Task UpdateOutboundEstadoAsync(
        long outboundID, string estado, int? httpStatus = null,
        string? respuesta = null, string? error = null, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.ExecuteAsync(
            @"UPDATE Outbound_PayloadQueue SET
                Estado           = @Estado,
                HTTP_StatusCode  = @Status,
                RespuestaDestino = @Respuesta,
                DetalleError     = @Error,
                FechaEnvio       = CASE WHEN @Estado = 'ENVIADO' THEN datetime('now') ELSE FechaEnvio END,
                Intentos         = Intentos + 1
              WHERE OutboundID = @ID",
            new { ID = outboundID, Estado = estado,
                  Status = httpStatus, Respuesta = respuesta, Error = error });
    }

    /// <summary>
    /// Destinos outbound "archivo" (URL_Base file://). Sin filtro por EsActivo a
    /// propósito: el worker de retención debe seguir purgando los directorios de
    /// endpoints desactivados (archivos huérfanos).
    /// </summary>
    public async Task<List<string>> GetFileOutputDirsAsync(CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        return (await conn.QueryAsync<string>(
            @"SELECT DISTINCT URL_Base FROM Config_Endpoints
              WHERE URL_Base LIKE 'file://%'")).ToList();
    }

    public async Task<long> IniciarDespachoAsync(OutboundDespacho despacho, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
            INSERT INTO Log_OutboundDespachos
                (LoteID_Ejecucion, StepID, OutboundID, LoteID_Origen, EndpointID_Destino, FechaInicio)
            SELECT @LoteID_Ejecucion, @StepID, OutboundID, LoteID, EndpointID_Destino, @ahora
            FROM Outbound_PayloadQueue WHERE OutboundID=@OutboundID AND Estado IN ('PENDIENTE','REINTENTO');
            SELECT CASE WHEN changes()=1 THEN last_insert_rowid() ELSE 0 END;",
            new { despacho.LoteID_Ejecucion, despacho.StepID, despacho.OutboundID, ahora = DateTime.UtcNow }, cancellationToken: ct));
        if (id == 0) throw new InvalidOperationException("El payload ya no está disponible para despacho.");
        return id;
    }

    public async Task FinalizarDespachoAsync(long despachoID, string resultado, string? estadoCola = null,
        int? httpStatus = null, string? respuesta = null, string? detalle = null, CancellationToken ct = default)
    {
        if (resultado is not ("ENVIADO" or "FALLO" or "SIMULADO" or "APLAZADO"))
            throw new ArgumentException("Resultado de despacho inválido.", nameof(resultado));
        if (estadoCola is not (null or "ENVIADO" or "REINTENTO" or "ERROR" or "SIMULADO"))
            throw new ArgumentException("Estado de cola inválido.", nameof(estadoCola));
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        using var tx = conn.BeginTransaction();
        var payloadID = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(
            "SELECT OutboundID FROM Log_OutboundDespachos WHERE DespachoID=@despachoID AND Resultado='INICIADO'",
            new { despachoID }, tx, cancellationToken: ct));
        if (payloadID is null) throw new InvalidOperationException("Despacho inexistente o ya finalizado.");
        var ahora = DateTime.UtcNow;
        if (estadoCola is not null)
        {
            var filas = await conn.ExecuteAsync(new CommandDefinition(@"
                UPDATE Outbound_PayloadQueue SET Estado=@estadoCola, HTTP_StatusCode=@httpStatus,
                    RespuestaDestino=@respuesta, DetalleError=@detalle, Intentos=Intentos+1,
                    FechaEnvio=CASE WHEN @estadoCola='ENVIADO' THEN @ahora ELSE FechaEnvio END
                WHERE OutboundID=@payloadID AND Estado IN ('PENDIENTE','REINTENTO')",
                new { payloadID, estadoCola, httpStatus, respuesta, detalle, ahora }, tx, cancellationToken: ct));
            if (filas != 1) throw new InvalidOperationException("El estado del payload cambió durante la entrega.");
        }
        await conn.ExecuteAsync(new CommandDefinition(@"
            UPDATE Log_OutboundDespachos SET Resultado=@resultado, HTTP_StatusCode=@httpStatus,
                Detalle=@detalle, FechaFin=@ahora WHERE DespachoID=@despachoID",
            new { despachoID, resultado, httpStatus, detalle = detalle is null ? null : detalle[..Math.Min(500, detalle.Length)], ahora },
            tx, cancellationToken: ct));
        tx.Commit();
    }

    public async Task<bool> BloquearOutboundAsync(long outboundID, string motivo, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(motivo)) throw new ArgumentException("El bloqueo requiere motivo.", nameof(motivo));
        using var conn = CreateConnection();
        return await conn.ExecuteAsync(new CommandDefinition(@"
            UPDATE Outbound_PayloadQueue SET Estado='BLOQUEADO', MotivoBloqueo=@motivo, FechaBloqueo=@ahora
            WHERE OutboundID=@outboundID AND Estado IN ('PENDIENTE','REINTENTO','ERROR')",
            new { outboundID, motivo, ahora = DateTime.UtcNow }, cancellationToken: ct)) == 1;
    }

    public async Task<List<OutboundDespacho>> GetDespachosLoteAsync(long loteID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        return await CargarDespachosAsync(conn, new[] { loteID }, ct);
    }

    private static async Task<List<OutboundDespacho>> CargarDespachosAsync(
        SqliteConnection conn, long[] ids, CancellationToken ct)
    {
        var despachos = (await conn.QueryAsync<OutboundDespacho>(new CommandDefinition(
            "SELECT * FROM Log_OutboundDespachos WHERE LoteID_Ejecucion IN @ids ORDER BY DespachoID",
            new { ids }, cancellationToken: ct))).ToList();
        var pasos = await conn.QueryAsync<LogStep>(new CommandDefinition(@"
            SELECT StepID, LoteID, DetalleError FROM Log_ExecutionSteps s
            WHERE LoteID IN @ids AND NombrePaso='OUTBOUND_DISPATCH' AND DetalleError IS NOT NULL
              AND NOT EXISTS (SELECT 1 FROM Log_OutboundDespachos d WHERE d.StepID=s.StepID)",
            new { ids }, cancellationToken: ct));
        var referencias = new List<(LogStep Paso, long Payload, string Detalle)>();
        foreach (var paso in pasos)
            foreach (Match m in Regex.Matches(paso.DetalleError!,
                         @"\bpayload (?<id>\d+)\s*(?:→|->)\s*(?<detalle>.*?)(?=\s*\|\s*payload \d+\s*(?:→|->)|$)",
                         RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
                if (long.TryParse(m.Groups["id"].Value, out var id))
                    referencias.Add((paso, id, m.Groups["detalle"].Value.Trim()));
        if (referencias.Count > 0)
        {
            var origenes = (await conn.QueryAsync<OutboundPayload>(new CommandDefinition(
                "SELECT OutboundID,LoteID,EndpointID_Destino FROM Outbound_PayloadQueue WHERE OutboundID IN @payloads",
                new { payloads = referencias.Select(r => r.Payload).Distinct().ToArray() }, cancellationToken: ct)))
                .ToDictionary(p => p.OutboundID);
            foreach (var r in referencias.DistinctBy(r => (r.Paso.StepID, r.Payload)))
                if (origenes.TryGetValue(r.Payload, out var origen))
                    despachos.Add(new OutboundDespacho
                    {
                        LoteID_Ejecucion = r.Paso.LoteID, StepID = r.Paso.StepID,
                        OutboundID = r.Payload, LoteID_Origen = origen.LoteID,
                        EndpointID_Destino = origen.EndpointID_Destino, Resultado = "FALLO",
                        Detalle = r.Detalle[..Math.Min(500, r.Detalle.Length)], Reconstruido = true
                    });
        }
        return despachos;
    }

    // =========================================================================
    // LOG: batches, steps, paginación
    // =========================================================================

    public async Task<long> InsertBatchLogAsync(LogBatch batch, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        return await conn.ExecuteScalarAsync<long>(
            @"INSERT INTO Log_ExecutionBatches
                (InterfaceID, EndpointID, SistemaOrigen, NombreInterface,
                 Estado, FechaInicio, HostEjecucion)
              VALUES
                (@InterfaceID, @EndpointID, @SistemaOrigen, @NombreInterface,
                 @Estado, @FechaInicio, @HostEjecucion);
              SELECT last_insert_rowid();",
            batch);
    }

    /// <summary>
    /// Estampa el modo de ejecución del lote (p. ej. "SIMULACIÓN" en dry-run). Se invoca tras
    /// abrir el lote y consumir los parámetros de corrida, cuando el Engine ya sabe si el disparo
    /// pidió no enviar. Es el único marcador persistente de la simulación a nivel de lote.
    /// </summary>
    public async Task SetLoteModoEjecucionAsync(
        long loteID, string modo, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.ExecuteAsync(
            "UPDATE Log_ExecutionBatches SET ModoEjecucion = @modo WHERE LoteID = @id",
            new { id = loteID, modo });
    }

    /// <summary>
    /// Hora de cierre de un registro de log. SQLite resuelve <c>'now'</c> con resolución de
    /// UN segundo, mientras el `FechaInicio` que escribe el Engine llega con milisegundos de .NET;
    /// restarlos produce duraciones negativas en pasos instantáneos. Se usa la hora que trae el
    /// objeto (<c>@FechaFin</c>, con ms) y solo se cae a <c>datetime('now')</c> si no vino ninguna.
    /// </summary>
    private const string SqlFechaFin = "COALESCE(@FechaFin, datetime('now'))";

    /// <summary>Duración en ms entre el cierre (<see cref="SqlFechaFin"/>) y <c>FechaInicio</c>.
    /// El <c>MAX(0, …)</c> es una red de seguridad: una tarea jamás puede durar tiempo negativo.</summary>
    private const string SqlDuracionMs =
        "MAX(0, CAST((julianday(" + SqlFechaFin + ") - julianday(FechaInicio)) * 86400000 AS INTEGER))";

    public async Task UpdateBatchLogAsync(LogBatch batch, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.ExecuteAsync(
            $@"UPDATE Log_ExecutionBatches SET
                Estado                   = @Estado,
                FechaFin                 = {SqlFechaFin},
                TiempoTotal_Ms           = {SqlDuracionMs},
                TotalRegistrosProcesados = @TotalRegistrosProcesados,
                RegistrosRecibidos       = @RegistrosRecibidos,
                RegistrosNuevos          = @RegistrosNuevos,
                RegistrosModificados     = @RegistrosModificados,
                RegistrosSinCambios      = @RegistrosSinCambios,
                RegistrosError           = @RegistrosError,
                UsuarioEjecucion         = @UsuarioEjecucion,
                MensajeErrorGeneral      = @MensajeErrorGeneral
              WHERE LoteID = @LoteID",
            batch);
    }

    public async Task<long> InsertStepLogAsync(LogStep step, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        return await conn.ExecuteScalarAsync<long>(
            @"INSERT INTO Log_ExecutionSteps
                (LoteID, PasoNumero, NombrePaso, EstadoPaso, FechaInicio, ContextoPayload)
              VALUES
                (@LoteID, @PasoNumero, @NombrePaso, @EstadoPaso, @FechaInicio, @ContextoPayload);
              SELECT last_insert_rowid();",
            step);
    }

    public async Task UpdateStepLogAsync(LogStep step, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.ExecuteAsync(
            $@"UPDATE Log_ExecutionSteps SET
                EstadoPaso        = @EstadoPaso,
                FechaFin          = {SqlFechaFin},
                Duracion_Ms       = {SqlDuracionMs},
                RegistrosAfectados = @RegistrosAfectados,
                RegistrosRecibidos   = @RegistrosRecibidos,
                RegistrosNuevos      = @RegistrosNuevos,
                RegistrosModificados = @RegistrosModificados,
                RegistrosSinCambios  = @RegistrosSinCambios,
                RegistrosEntrada     = @RegistrosEntrada,
                RegistrosSalida      = @RegistrosSalida,
                RegistrosDescartados = @RegistrosDescartados,
                BloqueosValidacion   = @BloqueosValidacion,
                HTTP_StatusCode   = @HTTP_StatusCode,
                DetalleError      = @DetalleError,
                -- El cierre puede anexar un resumen (p. ej. el conteo por clase del Reconcile)
                -- sin pisar el contexto que se escribió al abrir el paso.
                ContextoPayload   = CASE
                    WHEN @ContextoPayload IS NULL OR @ContextoPayload = '' THEN ContextoPayload
                    WHEN ContextoPayload IS NULL OR ContextoPayload = ''  THEN @ContextoPayload
                    ELSE ContextoPayload || ' | ' || @ContextoPayload
                  END
              WHERE StepID = @StepID",
            step);
    }

    public async Task<long> InsertPaginaLogAsync(LogPagina pagina, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        return await conn.ExecuteScalarAsync<long>(
            @"INSERT INTO Log_PaginacionInbound
                (LoteID, EndpointID, NumeroPagina, TotalPaginas, Estado, FechaInicio)
              VALUES
                (@LoteID, @EndpointID, @NumeroPagina, @TotalPaginas, @Estado, @FechaInicio);
              SELECT last_insert_rowid();",
            pagina);
    }

    public async Task UpdatePaginaLogAsync(LogPagina pagina, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.ExecuteAsync(
            $@"UPDATE Log_PaginacionInbound SET
                Estado          = @Estado,
                RegistrosPagina = @RegistrosPagina,
                TotalPaginas    = COALESCE(@TotalPaginas,   TotalPaginas),
                TotalRegistros  = COALESCE(@TotalRegistros, TotalRegistros),
                RegistrosRecibidos   = @RegistrosRecibidos,
                RegistrosNuevos      = @RegistrosNuevos,
                RegistrosModificados = @RegistrosModificados,
                RegistrosSinCambios  = @RegistrosSinCambios,
                HTTP_StatusCode = @HTTP_StatusCode,
                DetalleError    = @DetalleError,
                FechaFin        = {SqlFechaFin},
                Duracion_Ms     = {SqlDuracionMs}
              WHERE PaginacionID = @PaginacionID",
            pagina);
    }

    /// <summary>
    /// Inserta el ledger de reconciliación por entidad en una sola transacción.
    /// Se usa desde <see cref="IntegraRH.Engine.Orchestration.ReconcileTransform"/> al
    /// cierre del paso; el llamador maneja el fallo como warning (observabilidad, no
    /// lógica de negocio), así que aquí solo se propaga la excepción si la BD la lanza.
    /// </summary>
    public async Task RegistrarReconciliacionDetalleAsync(
        long loteID, int interfaceID, int reconciliacionID,
        IReadOnlyList<ReconciliacionDetalle> filas, CancellationToken ct = default)
    {
        if (filas is null || filas.Count == 0) return;

        const string sql = @"
            INSERT INTO Log_ReconciliacionDetalle
                (LoteID, InterfaceID, ReconciliacionID, ClaveNegocio, ClaveNormalizada,
                 Codigo, Accion, EndpointID_Destino, Motivo)
            VALUES
                (@LoteID, @InterfaceID, @ReconciliacionID, @ClaveNegocio, @ClaveNormalizada,
                 @Codigo, @Accion, @EndpointID_Destino, @Motivo);";

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        using var tx = conn.BeginTransaction();
        foreach (var f in filas)
        {
            // Se fuerzan los IDs de contexto en cada fila para que el llamador pueda
            // construir objetos con sólo los campos específicos de la entidad.
            f.LoteID            = loteID;
            f.InterfaceID       = interfaceID;
            f.ReconciliacionID  = reconciliacionID;
            await conn.ExecuteAsync(sql, f, tx);
        }
        tx.Commit();
    }

    /// <summary>
    /// Lee el ledger por entidad de un lote para el drill-down del Monitor. Orden estable:
    /// primero por Codigo (agrupa las C1, C2, ...) y luego por DetalleID (orden de clasificación).
    /// </summary>
    public async Task<List<ReconciliacionDetalle>> GetReconciliacionDetalleAsync(
        long loteID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var rows = await conn.QueryAsync<ReconciliacionDetalle>(
            @"SELECT DetalleID, LoteID, InterfaceID, ReconciliacionID, ClaveNegocio,
                    ClaveNormalizada, Codigo, Accion, EndpointID_Destino, Motivo, FechaCreacion
               FROM Log_ReconciliacionDetalle
              WHERE LoteID = @loteID
              ORDER BY Codigo, DetalleID;",
            new { loteID });
        return rows.ToList();
    }

    /// <summary>
    /// Cierra lotes <c>EN_PROCESO</c> huérfanos y sus steps/páginas abiertos (§9). Un lote es
    /// huérfano si su interfaz no está bajo un lease vigente: así, con varias instancias del
    /// Engine, solo se interrumpe lo que de verdad quedó abandonado por una muerte a mitad.
    /// Steps/páginas se cierran primero leyendo el mismo conjunto (el lote aún está EN_PROCESO
    /// hasta el último UPDATE), todo en una transacción. Devuelve cuántos lotes se cerraron.
    /// </summary>
    public async Task<int> BarrerLotesHuerfanosAsync(
        string estado, string mensaje, CancellationToken ct = default)
    {
        // Lotes EN_PROCESO cuya interfaz NO tiene un claim con lease vigente.
        const string huerfanos = @"
            SELECT b.LoteID FROM Log_ExecutionBatches b
            WHERE b.Estado = 'EN_PROCESO'
              AND NOT EXISTS (
                  SELECT 1 FROM Config_Interfaces ci
                  WHERE ci.InterfaceID = b.InterfaceID
                    AND ci.EjecutandoPor IS NOT NULL
                    AND ci.LeaseHasta > datetime('now'))";

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        using var tx = conn.BeginTransaction();

        // 1. Steps aún abiertos (INICIADO) de los lotes huérfanos.
        await conn.ExecuteAsync(
            $@"UPDATE Log_ExecutionSteps SET
                   EstadoPaso  = @estado,
                   FechaFin    = {SqlFechaFin},
                   Duracion_Ms = {SqlDuracionMs},
                   DetalleError = @mensaje
               WHERE EstadoPaso IN ('INICIADO','EN_PROCESO')
                 AND LoteID IN ({huerfanos})",
            new { estado, mensaje, FechaFin = DateTime.UtcNow }, tx);

        // 2. Páginas aún abiertas (EN_PROCESO) de los lotes huérfanos.
        await conn.ExecuteAsync(
            $@"UPDATE Log_PaginacionInbound SET
                   Estado      = @estado,
                   FechaFin    = {SqlFechaFin},
                   Duracion_Ms = {SqlDuracionMs},
                   DetalleError = @mensaje
               WHERE Estado = 'EN_PROCESO'
                 AND LoteID IN ({huerfanos})",
            new { estado, mensaje, FechaFin = DateTime.UtcNow }, tx);

        // 3. El lote mismo, al estado terminal.
        var cerrados = await conn.ExecuteAsync(
            $@"UPDATE Log_ExecutionBatches SET
                   Estado            = @estado,
                   FechaFin          = {SqlFechaFin},
                   TiempoTotal_Ms    = {SqlDuracionMs},
                   MensajeErrorGeneral = @mensaje
               WHERE Estado = 'EN_PROCESO'
                 AND NOT EXISTS (
                     SELECT 1 FROM Config_Interfaces ci
                     WHERE ci.InterfaceID = Log_ExecutionBatches.InterfaceID
                       AND ci.EjecutandoPor IS NOT NULL
                       AND ci.LeaseHasta > datetime('now'))",
            new { estado, mensaje, FechaFin = DateTime.UtcNow }, tx);

        tx.Commit();
        return cerrados;
    }

    // =========================================================================
    // HELPERS DE FECHA
    // =========================================================================
    // LECTURA PARA UI (dashboard, logs, estadísticas)
    // =========================================================================

    public async Task<DashboardCounts> GetDashboardCountsAsync(CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var c = new DashboardCounts();
        c.InterfacesActivas = (int)await conn.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM Config_Interfaces WHERE EsActivo=1");
        c.EndpointsActivos  = (int)await conn.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM Config_Endpoints WHERE EsActivo=1");
        c.AuthsActivas      = (int)await conn.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM Config_Authentication WHERE EsActivo=1");
        c.TenantsActivos    = (int)await conn.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM Config_Tenants WHERE EsActivo=1");
        c.LotesHoy          = (int)await conn.ExecuteScalarAsync<long>(
            @"SELECT COUNT(*) FROM Log_ExecutionBatches b
              LEFT JOIN Config_Interfaces i ON i.InterfaceID=b.InterfaceID
              LEFT JOIN Config_InterfaceTipos t ON t.TipoInterfaceID=i.TipoInterfaceID
              WHERE date(b.FechaInicio)=date('now') AND COALESCE(t.EsSistema,0)=0");
        // Cola de salida: el dispatcher deja de reclamar los 'ERROR' (cartas muertas) y los
        // 'REINTENTO' solo salen en la próxima corrida hacia su destino. Ambos hay que verlos
        // desde el dashboard, porque ningún lote los muestra como error propio.
        c.ColaEnError       = (int)await conn.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM Outbound_PayloadQueue WHERE Estado='ERROR'");
        c.ColaReintento     = (int)await conn.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM Outbound_PayloadQueue WHERE Estado='REINTENTO'");
        return c;
    }

    public async Task<List<ConfigInterface>> GetAllInterfacesAsync(CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var rows = await conn.QueryAsync<dynamic>(
            @"SELECT InterfaceID, NombreInterface, Descripcion, TipoUnidadTiempo, IntervaloTiempo,
                     HoraInicio, HoraFinPermitida, UltimaEjecucion, ProximaEjecucion,
                     EjecutandoPor, LeaseHasta, EsActivo, FechaCreacion, TipoInterfaceID
              FROM Config_Interfaces ORDER BY NombreInterface");
        var result = new List<ConfigInterface>();
        foreach (var row in rows)
        {
            var iface = MapInterface(row);
            iface.Steps = await GetStepsAsync(conn, iface.InterfaceID);
            result.Add(iface);
        }
        return result;
    }

    /// <summary>
    /// Diccionario completo de tipos de interfaz (con flags). Lo consume la UI para el
    /// selector/filtro y para resolver en memoria el tipo de cada interfaz listada
    /// (<see cref="GetAllInterfacesAsync"/> sólo trae TipoInterfaceID, sin JOIN).
    /// </summary>
    public async Task<List<ConfigInterfaceTipo>> GetInterfaceTiposAsync(CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var rows = await conn.QueryAsync<dynamic>(
            @"SELECT TipoInterfaceID, Codigo, Nombre, Descripcion,
                     SoloLectura, EsSistema, RequiereResguardoReal, ModoCatalogo
              FROM Config_InterfaceTipos ORDER BY TipoInterfaceID");
        var result = new List<ConfigInterfaceTipo>();
        foreach (var row in rows) result.Add(MapTipo(row));
        return result;
    }

    public async Task<List<LogBatch>> GetBatchesAsync(
        string? estado = null, int? interfaceID = null, int limit = 100,
        bool excluirSyncTenants = false, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        // La exclusión de lotes SYNC_TENANTS se aplica dentro del MISMO statement (antes del
        // LIMIT) para que el límite aplique al conjunto ya filtrado. Cuando @excluirSync=0 la
        // cláusula es inerte (el primer término la neutraliza). El término "InterfaceID IS NULL"
        // es necesario para NO excluir lotes huérfanos: en SQLite "NULL NOT IN (...)" evalúa a
        // NULL (no verdadero) y el WHERE descartaría esas filas; un lote sin interfaz no
        // pertenece a una interfaz SYNC_TENANTS, así que debe conservarse.
        var sql = @"SELECT LoteID, InterfaceID, EndpointID, SistemaOrigen, NombreInterface, Estado,
                           FechaInicio, FechaFin, TiempoTotal_Ms, TotalRegistrosProcesados,
                           RegistrosRecibidos, RegistrosNuevos, RegistrosModificados, RegistrosSinCambios, RegistrosError,
                           HostEjecucion, UsuarioEjecucion, MensajeErrorGeneral, ModoEjecucion
                    FROM Log_ExecutionBatches
                    WHERE (@estado IS NULL OR Estado = @estado)
                      AND (@iface IS NULL OR InterfaceID = @iface)
                      AND (@excluirSync = 0 OR InterfaceID IS NULL OR InterfaceID NOT IN (
                            SELECT InterfaceID FROM Config_InterfaceSteps WHERE TipoPaso = @tipoSync
                            UNION
                            SELECT i.InterfaceID FROM Config_Interfaces i
                            JOIN Config_InterfaceTipos t ON t.TipoInterfaceID=i.TipoInterfaceID
                            WHERE t.EsSistema=1))
                    ORDER BY LoteID DESC LIMIT @limit";
        var rows = await conn.QueryAsync<LogBatch>(sql,
            new { estado, iface = interfaceID, limit,
                  excluirSync = excluirSyncTenants ? 1 : 0, tipoSync = "SYNC_TENANTS" });
        var lotes = rows.ToList();
        await CargarResultadosLotesAsync(conn, lotes, ct);
        return lotes;
    }

    public async Task<LogBatch?> GetBatchAsync(long loteID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var lote = await conn.QueryFirstOrDefaultAsync<LogBatch>(
            @"SELECT LoteID, InterfaceID, EndpointID, SistemaOrigen, NombreInterface, Estado,
                     FechaInicio, FechaFin, TiempoTotal_Ms, TotalRegistrosProcesados,
                     RegistrosRecibidos, RegistrosNuevos, RegistrosModificados, RegistrosSinCambios, RegistrosError,
                     HostEjecucion, UsuarioEjecucion, MensajeErrorGeneral, ModoEjecucion
              FROM Log_ExecutionBatches WHERE LoteID = @id", new { id = loteID });
        if (lote is not null) await CargarResultadosLotesAsync(conn, new[] { lote }, ct);
        return lote;
    }

    // Una consulta para todos los lotes seleccionados, sin JSON, claves personales ni
    // dependencia de la configuración actual. Las agregaciones separadas evitan
    // multiplicar entregas al unirlas con el ledger de reconciliación.
    private static async Task CargarResultadosLotesAsync(
        SqliteConnection conn, IReadOnlyList<LogBatch> lotes, CancellationToken ct)
    {
        if (lotes.Count == 0) return;
        const string sql = @"
            SELECT b.LoteID,
                   COALESCE(q.TotalPayloads,0) AS TotalPayloads,
                   COALESCE(q.Enviados,0) AS Enviados,
                   COALESCE(q.Simulados,0) AS Simulados,
                   COALESCE(q.Errores,0) AS Errores,
                   COALESCE(q.Bloqueados,0) AS Bloqueados,
                   COALESCE(q.Pendientes,0) AS Pendientes,
                   COALESCE(v.BloqueosValidacion,r.BloqueosValidacion,0) AS BloqueosValidacion,
                   (SELECT COUNT(*) FROM Log_ExecutionSteps s WHERE s.LoteID=b.LoteID
                       AND s.NombrePaso='DEPENDENCIA_OMITIDA') AS DependenciasOmitidas,
                   COALESCE(r.Comparaciones,0) AS Comparaciones,
                   COALESCE(r.AltasPreparadas,0) AS AltasPreparadas,
                   COALESCE(r.ModificacionesPreparadas,0) AS ModificacionesPreparadas,
                   COALESCE(r.SinDiferencias,0) AS SinDiferencias,
                   COALESCE(r.Cuarentena,0) AS Cuarentena,
                   COALESCE(r.Omitidas,0) AS Omitidas,
                   COALESCE(r.Descartadas,0) AS Descartadas
            FROM Log_ExecutionBatches b
            LEFT JOIN (
                SELECT LoteID, COUNT(*) AS TotalPayloads,
                       SUM(CASE WHEN Estado='ENVIADO' THEN 1 ELSE 0 END) AS Enviados,
                       SUM(CASE WHEN Estado='SIMULADO' THEN 1 ELSE 0 END) AS Simulados,
                       SUM(CASE WHEN Estado='ERROR' THEN 1 ELSE 0 END) AS Errores,
                       SUM(CASE WHEN Estado='BLOQUEADO' THEN 1 ELSE 0 END) AS Bloqueados,
                       SUM(CASE WHEN Estado IN ('PENDIENTE','REINTENTO') THEN 1 ELSE 0 END) AS Pendientes
                FROM Outbound_PayloadQueue WHERE LoteID IN @ids GROUP BY LoteID
            ) q ON q.LoteID=b.LoteID
            LEFT JOIN (
                SELECT LoteID, COUNT(*) AS Comparaciones,
                       SUM(CASE WHEN Codigo IN ('C1','C6') AND Accion='ENQUEUE' THEN 1 ELSE 0 END) AS AltasPreparadas,
                       SUM(CASE WHEN Codigo='C3' AND Accion='ENQUEUE' THEN 1 ELSE 0 END) AS ModificacionesPreparadas,
                       SUM(CASE WHEN Codigo='C2' THEN 1 ELSE 0 END) AS SinDiferencias,
                       SUM(CASE WHEN Accion='CUARENTENA' THEN 1 ELSE 0 END) AS Cuarentena,
                       SUM(CASE WHEN Accion='BLOQUEADA' THEN 1 ELSE 0 END) AS BloqueosValidacion,
                       SUM(CASE WHEN Codigo NOT IN ('C2','C4','FILTRO') AND Accion NOT IN ('ENQUEUE','CUARENTENA','BLOQUEADA') THEN 1 ELSE 0 END) AS Omitidas,
                       SUM(CASE WHEN Codigo='FILTRO' THEN 1 ELSE 0 END) AS Descartadas
                FROM Log_ReconciliacionDetalle WHERE LoteID IN @ids GROUP BY LoteID
            ) r ON r.LoteID=b.LoteID
            LEFT JOIN (
                SELECT LoteID, SUM(BloqueosValidacion) AS BloqueosValidacion
                FROM Log_ExecutionSteps WHERE LoteID IN @ids GROUP BY LoteID
            ) v ON v.LoteID=b.LoteID
            WHERE b.LoteID IN @ids;";
        var resumenes = (await conn.QueryAsync<ResultadoLote>(new CommandDefinition(
            sql, new { ids = lotes.Select(b => b.LoteID).ToArray() }, cancellationToken: ct)))
            .ToDictionary(r => r.LoteID);
        var porLote = (await CargarDespachosAsync(conn, lotes.Select(b => b.LoteID).ToArray(), ct))
            .ToLookup(d => d.LoteID_Ejecucion);
        foreach (var lote in lotes)
            if (resumenes.TryGetValue(lote.LoteID, out var resultado))
            {
                var incidencias = porLote[lote.LoteID].Where(d => d.EsIncidencia).ToList();
                resultado.ErroresHeredados = incidencias.Count(d => d.EsHeredado);
                resultado.PayloadsHeredadosConError = incidencias.Where(d => d.EsHeredado).Select(d => d.OutboundID).Distinct().Count();
                resultado.ErroresPropiosDespacho = incidencias.Count(d => !d.EsHeredado);
                resultado.DespachosReconstruidos = incidencias.Any(d => d.Reconstruido);
                lote.Resultado = resultado;
            }
    }

    public async Task<List<LogStep>> GetBatchStepsAsync(long loteID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var rows = await conn.QueryAsync<LogStep>(
            @"SELECT StepID, LoteID, PasoNumero, NombrePaso, EstadoPaso, FechaInicio, FechaFin,
                     Duracion_Ms, RegistrosAfectados,
                     RegistrosRecibidos, RegistrosNuevos, RegistrosModificados, RegistrosSinCambios,
                     RegistrosEntrada, RegistrosSalida, RegistrosDescartados, BloqueosValidacion,
                     HTTP_StatusCode, ContextoPayload, DetalleError
              FROM Log_ExecutionSteps WHERE LoteID = @id ORDER BY PasoNumero", new { id = loteID });
        return rows.ToList();
    }

    public async Task<List<LogPagina>> GetBatchPaginasAsync(long loteID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var rows = await conn.QueryAsync<LogPagina>(
            @"SELECT PaginacionID, LoteID, EndpointID, NumeroPagina, TotalPaginas, TotalRegistros,
                     RegistrosPagina, RegistrosRecibidos, RegistrosNuevos, RegistrosModificados, RegistrosSinCambios,
                     Estado, HTTP_StatusCode, DetalleError, FechaInicio, FechaFin, Duracion_Ms
              FROM Log_PaginacionInbound WHERE LoteID = @id ORDER BY NumeroPagina", new { id = loteID });
        return rows.ToList();
    }

    public async Task<List<LotePayload>> GetLotePayloadsAsync(
        long loteID, bool includePayload = true, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        // includePayload=false no selecciona PayloadJSON: el contenido personal
        // ni siquiera llega a memoria en modo Cliente.
        var rows = await conn.QueryAsync<LotePayload>(
            $@"SELECT OutboundID, EndpointID_Destino, Estado, Intentos, HTTP_StatusCode,
                      RespuestaDestino, DetalleError, FechaEnvio, MotivoBloqueo, FechaBloqueo,
                      {(includePayload ? "PayloadJSON" : "'' AS PayloadJSON")}
               FROM Outbound_PayloadQueue WHERE LoteID = @id ORDER BY OutboundID",
            new { id = loteID });
        return rows.ToList();
    }

    public async Task<List<ColaPayload>> GetColaOutboundAsync(
        string? estado = null, int? endpointID = null, long? loteID = null, int limit = 200,
        bool includePayload = false, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        // JOIN a nombre de interfaz y destino: sin ellos la pantalla no es operable (un ID suelto
        // no dice qué integración ni contra qué API se murió el payload). LEFT JOIN porque el
        // destino puede haberse borrado después del envío y la carta muerta debe seguir viéndose.
        var rows = await conn.QueryAsync<ColaPayload>(
            $@"SELECT q.OutboundID, q.LoteID, q.InterfaceID, q.EndpointID_Destino,
                      q.Estado, q.Intentos, q.HTTP_StatusCode, q.RespuestaDestino, q.DetalleError,
                      q.FechaCreacion, q.FechaEnvio, q.MotivoBloqueo, q.FechaBloqueo,
                      COALESCE(i.NombreInterface, '') AS NombreInterface,
                      COALESCE(e.NombreEndpoint, '')  AS NombreDestino,
                      COALESCE(e.SistemaOrigen, '')   AS SistemaOrigen,
                      {(includePayload ? "q.PayloadJSON" : "'' AS PayloadJSON")}
               FROM Outbound_PayloadQueue q
               LEFT JOIN Config_Interfaces i ON i.InterfaceID = q.InterfaceID
               LEFT JOIN Config_Endpoints  e ON e.EndpointID = q.EndpointID_Destino
               WHERE (@estado IS NULL OR q.Estado = @estado)
                 AND (@endpointID IS NULL OR q.EndpointID_Destino = @endpointID)
                 AND (@loteID IS NULL OR q.LoteID = @loteID)
               ORDER BY q.OutboundID DESC
               LIMIT @limit",
            new
            {
                estado     = string.IsNullOrWhiteSpace(estado) ? null : estado.Trim(),
                endpointID,
                loteID,
                limit,
            });
        return rows.ToList();
    }

    public async Task<Dictionary<string, int>> GetColaOutboundEstadosAsync(CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var rows = await conn.QueryAsync<dynamic>(
            @"SELECT Estado, COUNT(*) AS Cant FROM Outbound_PayloadQueue GROUP BY Estado");
        var d = new Dictionary<string, int>();
        foreach (var r in rows) d[(string)r.Estado] = (int)(long)r.Cant;
        return d;
    }

    public async Task<Dictionary<string, int>> GetNovedadesLoteAsync(long loteID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var rows = await conn.QueryAsync<dynamic>(
            @"SELECT COALESCE(TipoNovedad, 'FULL') AS Tipo, COUNT(*) AS Cant
              FROM Staging_GenericData WHERE LoteID = @id GROUP BY TipoNovedad", new { id = loteID });
        var d = new Dictionary<string, int>();
        foreach (var r in rows) d[(string)r.Tipo] = (int)(long)r.Cant;
        return d;
    }

    public async Task<List<TokenEstado>> GetEstadoTokensAsync(CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var rows = await conn.QueryAsync<dynamic>(
            @"SELECT AuthID, SistemaOrigen, TipoAuth, TokenActual, FechaExpiracionToken
              FROM Config_Authentication WHERE EsActivo = 1 ORDER BY AuthID");
        var result = new List<TokenEstado>();
        foreach (var r in rows)
        {
            DateTime? exp = ParseDateTime((object?)r.FechaExpiracionToken);
            bool tiene = !string.IsNullOrEmpty((string?)r.TokenActual);
            string estado = !tiene ? "SIN_TOKEN"
                : exp is null ? "SIN_TOKEN"
                : exp.Value <= DateTime.UtcNow ? "VENCIDO"
                : exp.Value <= DateTime.UtcNow.AddMinutes(15) ? "POR_VENCER"
                : "VIGENTE";
            result.Add(new TokenEstado
            {
                AuthID          = (int)(long)r.AuthID,
                SistemaOrigen   = (string)r.SistemaOrigen,
                TipoAuth        = (string)r.TipoAuth,
                TieneToken      = tiene,
                FechaExpiracion = exp,
                Estado          = estado
            });
        }
        return result;
    }

    public async Task<List<EstadisticaInterfaz>> GetEstadisticasAsync(CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var rows = await conn.QueryAsync<dynamic>(
            @"SELECT i.InterfaceID, i.NombreInterface,
                     COUNT(b.LoteID) AS TotalLotes,
                     SUM(CASE WHEN b.Estado='COMPLETADO'   THEN 1 ELSE 0 END) AS Completados,
                     SUM(CASE WHEN b.Estado='CON_ERRORES'  THEN 1 ELSE 0 END) AS ConError,
                     SUM(CASE WHEN b.Estado='FALLIDO'      THEN 1 ELSE 0 END) AS Fallidos,
                     SUM(COALESCE(b.TotalRegistrosProcesados,0)) AS TotalRegs,
                     AVG(COALESCE(b.TiempoTotal_Ms,0)) AS DurProm,
                     MAX(b.FechaInicio) AS UltimaEj
              FROM Config_Interfaces i
              LEFT JOIN Log_ExecutionBatches b ON b.InterfaceID = i.InterfaceID
              LEFT JOIN Config_InterfaceTipos t ON t.TipoInterfaceID = i.TipoInterfaceID
              WHERE COALESCE(t.EsSistema,0)=0
              GROUP BY i.InterfaceID, i.NombreInterface
              ORDER BY i.NombreInterface");
        var result = new List<EstadisticaInterfaz>();
        foreach (var r in rows)
        {
            result.Add(new EstadisticaInterfaz
            {
                InterfaceID         = (int)(long)r.InterfaceID,
                NombreInterface     = (string)r.NombreInterface,
                TotalLotes          = (int)(long)r.TotalLotes,
                LotesCompletados    = (int)(long)(r.Completados ?? 0L),
                LotesConError       = (int)(long)(r.ConError ?? 0L),
                LotesFallidos       = (int)(long)(r.Fallidos ?? 0L),
                TotalRegistros      = (long)(r.TotalRegs ?? 0L),
                DuracionPromedioSeg = r.DurProm is null ? 0 : Convert.ToDouble(r.DurProm) / 1000.0,
                UltimaEjecucion     = ParseDateTime((object?)r.UltimaEj)
            });
        }
        return result;
    }

    public async Task<StagingDetalleLote> GetStagingDetalleLoteAsync(
        long loteID, int limit = 100, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var detalle = new StagingDetalleLote();

        // Endpoints presentes en el lote + total de filas por endpoint
        var conteos = (await conn.QueryAsync<dynamic>(
            @"SELECT EndpointID, COUNT(*) AS Cant FROM Staging_GenericData
              WHERE LoteID = @lote GROUP BY EndpointID", new { lote = loteID })).ToList();

        if (conteos.Count == 0) return detalle;

        // Mapa de columnas por endpoint (ColumnaStaging -> NombreCampoDestino), en orden de mapping
        var endpointIds = conteos.Select(c => (int)(long)c.EndpointID).ToList();
        var mapRows = (await conn.QueryAsync<dynamic>(
            @"SELECT EndpointID, ColumnaStaging, NombreCampoDestino, MappingID
              FROM Config_FieldMappings
              WHERE EsActivo = 1 AND EndpointID IN @eps
              ORDER BY EndpointID, MappingID", new { eps = endpointIds })).ToList();

        foreach (var cnt in conteos)
        {
            int ep = (int)(long)cnt.EndpointID;
            int total = (int)(long)cnt.Cant;
            detalle.TotalFilas += total;

            var cols = mapRows.Where(m => (int)(long)m.EndpointID == ep)
                .Select(m => (Columna: (string)m.ColumnaStaging, Nombre: (string)m.NombreCampoDestino))
                .ToList();

            var nombreEp = (string?)await conn.ExecuteScalarAsync<string>(
                "SELECT NombreEndpoint FROM Config_Endpoints WHERE EndpointID = @id", new { id = ep })
                ?? $"Endpoint {ep}";

            var grupo = new StagingGrupoEndpoint
            {
                EndpointID     = ep,
                NombreEndpoint = nombreEp,
                TotalEndpoint  = total,
                Columnas       = cols.Select(c => c.Nombre).ToList()
            };

            // Poda de columnas: leer solo las mapeadas por este endpoint (validadas
            // contra ^Value[0-9]{3}$) + las fijas, en lugar de SELECT * sobre una tabla
            // que puede llegar a StagingSchema.MaxColumnas columnas.
            var columnasEp = cols
                .Select(c => c.Columna)
                .Where(c => !string.IsNullOrEmpty(c) &&
                            System.Text.RegularExpressions.Regex.IsMatch(c, @"^Value[0-9]{3}$"))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var selectCols = new List<string> { "StagingID", "TenantId", "TipoNovedad" };
            selectCols.AddRange(columnasEp.Select(c => $"[{c}]"));

            var filas = (await conn.QueryAsync<dynamic>(
                $@"SELECT {string.Join(", ", selectCols)} FROM Staging_GenericData
                  WHERE LoteID = @lote AND EndpointID = @ep
                  ORDER BY StagingID LIMIT @limit",
                new { lote = loteID, ep, limit })).ToList();

            foreach (var f in filas)
            {
                var dict = (IDictionary<string, object?>)f;
                var row = new StagingRow
                {
                    StagingID   = Convert.ToInt64(dict["StagingID"]),
                    EndpointID  = ep,
                    TenantId    = dict.TryGetValue("TenantId", out var tv) ? (string?)tv : null,
                    TipoNovedad = dict.TryGetValue("TipoNovedad", out var nv) ? (string?)nv : null
                };
                foreach (var (columna, nombre) in cols)
                    if (dict.TryGetValue(columna, out var val))
                        row.Campos[nombre] = val?.ToString();
                grupo.Filas.Add(row);
            }
            detalle.Grupos.Add(grupo);
        }
        return detalle;
    }

    // =========================================================================

    private static DateTime? ParseDateTime(object? val)
    {
        if (val is null || val is DBNull) return null;
        return DateTime.TryParse(val.ToString(), out var dt) ? dt : null;
    }

    private static TimeOnly? ParseTime(object? val)
    {
        if (val is null || val is DBNull) return null;
        return TimeOnly.TryParse(val.ToString(), out var t) ? t : null;
    }

    // =========================================================================
    // HISTORIAL Y MONITOREO (Fase 5: Monitor Historial)
    // =========================================================================

    /// <inheritdoc/>
    public async Task<List<ExecutionBatchDTO>> GetExecutionHistoryAsync(
        int? interfaceId = null, string? estado = null, DateTime? fechaDesde = null,
        DateTime? fechaHasta = null, int limit = 50, CancellationToken ct = default)
    {
        using var conn = CreateConnection();

        var sql = @"
            SELECT 
                b.LoteID,
                b.InterfaceID,
                i.NombreInterface,
                b.Estado,
                b.FechaInicio,
                b.FechaFin,
                b.TiempoTotal_Ms,
                COALESCE(b.RegistrosRecibidos, 0) AS TotalRegistrosProcesados,
                COALESCE(b.RegistrosNuevos, 0) AS RegistrosNuevos,
                COALESCE(b.RegistrosModificados, 0) AS RegistrosModificados,
                COALESCE(b.RegistrosSinCambios, 0) AS RegistrosSinCambios
            FROM Log_ExecutionBatches b
            INNER JOIN Config_Interfaces i ON b.InterfaceID = i.InterfaceID
            WHERE 1=1
        ";

        // Filtros opcionales
        var filtros = new List<string>();
        var parametros = new DynamicParameters();

        if (interfaceId.HasValue)
        {
            filtros.Add("b.InterfaceID = @interfaceId");
            parametros.Add("@interfaceId", interfaceId.Value);
        }

        if (!string.IsNullOrEmpty(estado))
        {
            filtros.Add("b.Estado = @estado");
            parametros.Add("@estado", estado);
        }

        if (fechaDesde.HasValue)
        {
            filtros.Add("b.FechaInicio >= @fechaDesde");
            parametros.Add("@fechaDesde", fechaDesde.Value);
        }

        if (fechaHasta.HasValue)
        {
            filtros.Add("b.FechaInicio <= @fechaHasta");
            parametros.Add("@fechaHasta", fechaHasta.Value);
        }

        if (filtros.Count > 0)
            sql += " AND " + string.Join(" AND ", filtros);

        sql += @"
            ORDER BY b.FechaInicio DESC
            LIMIT @limit
        ";

        parametros.Add("@limit", limit);

        var rows = (await conn.QueryAsync<dynamic>(sql, parametros)).ToList();

        var result = new List<ExecutionBatchDTO>();
        foreach (var row in rows)
        {
            result.Add(new ExecutionBatchDTO
            {
                LoteID = (int)(long)row.LoteID,
                InterfaceID = (int)(long)row.InterfaceID,
                NombreInterface = (string)row.NombreInterface,
                Estado = (string)row.Estado,
                FechaInicio = DateTime.Parse((string)row.FechaInicio),
                FechaFin = row.FechaFin != null ? DateTime.Parse((string)row.FechaFin) : null,
                Duracion_Ms = row.TiempoTotal_Ms != null ? (int)(long)row.TiempoTotal_Ms : null,
                TotalRegistrosProcesados = (int)(long)row.TotalRegistrosProcesados,
                RegistrosNuevos = (int)(long)row.RegistrosNuevos,
                RegistrosModificados = (int)(long)row.RegistrosModificados,
                RegistrosSinCambios = (int)(long)row.RegistrosSinCambios
            });
        }

        return result;
    }

    /// <inheritdoc/>
    public async Task<List<ExecutionStepDTO>> GetExecutionStepsAsync(
        long loteID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();

        var sql = @"
            SELECT 
                StepID,
                LoteID,
                PasoNumero,
                NombrePaso,
                EstadoPaso,
                Duracion_Ms,
                COALESCE(RegistrosAfectados, 0) AS RegistrosAfectados,
                HTTP_StatusCode,
                DetalleError
            FROM Log_ExecutionSteps
            WHERE LoteID = @loteID
            ORDER BY PasoNumero ASC
        ";

        var rows = (await conn.QueryAsync<dynamic>(sql, new { loteID })).ToList();

        var result = new List<ExecutionStepDTO>();
        foreach (var row in rows)
        {
            result.Add(new ExecutionStepDTO
            {
                StepID = (int)(long)row.StepID,
                LoteID = (int)(long)row.LoteID,
                PasoNumero = (int)(long)row.PasoNumero,
                NombrePaso = (string)row.NombrePaso,
                EstadoPaso = (string)row.EstadoPaso,
                Duracion_Ms = row.Duracion_Ms != null ? (int)(long)row.Duracion_Ms : null,
                RegistrosAfectados = (int)(long)row.RegistrosAfectados,
                HTTP_StatusCode = row.HTTP_StatusCode != null ? (int)(long)row.HTTP_StatusCode : null,
                DetalleError = row.DetalleError != null ? (string)row.DetalleError : null
            });
        }

        return result;
    }

    /// <inheritdoc/>
    public async Task<List<string>> GetMotorLogAsync(long loteID, int maxLines = 50, CancellationToken ct = default)
    {
        var result = new List<string>();

        try
        {
            // Ruta del archivo engine.log
            string basePath = AppContext.BaseDirectory;
            
            string engineLogPath = Path.Combine(basePath, "..\\..\\..\\engine-alta\\logs\\engine.log");
            engineLogPath = Path.GetFullPath(engineLogPath);

            // Si no existe, intentar con otra ruta conocida
            if (!File.Exists(engineLogPath))
            {
                engineLogPath = Path.Combine(AppContext.BaseDirectory, "engine.log");
            }

            // Si aún no existe, retornar mensaje informativo
            if (!File.Exists(engineLogPath))
            {
                result.Add("[INFORMACION] Los logs del motor no están disponibles en archivo.");
                result.Add("[INFORMACION] El motor está escribiendo solo a consola/debug.");
                result.Add("[INFORMACION] Este lote falló en inicialización (Paso 0 / INICIO_LOTE).");
                result.Add("[RECOMENDACION] Causas posibles:");
                result.Add("  - Problemas de conectividad");
                result.Add("  - Error de tenant o autenticación");
                result.Add("  - Validación inicial fallida");
                result.Add("  - Revisar configuración de la interfaz");
                return result;
            }

            // Leer el archivo completo (últimas líneas)
            using (var fileStream = new FileStream(engineLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(fileStream, Encoding.UTF8))
            {
                string? line;
                var allLines = new List<string>();
                
                // Leer todas las líneas
                while ((line = await reader.ReadLineAsync()) != null)
                {
                    // Filtrar líneas que contienen el LoteID
                    if (line.Contains($"[Lote #{loteID}]", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains($"LoteID={loteID}", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains($"LoteID: {loteID}", StringComparison.OrdinalIgnoreCase))
                    {
                        allLines.Add(line);
                    }
                }

                // Retornar las últimas N líneas (maxLines)
                if (allLines.Count > maxLines)
                {
                    result = allLines.Skip(allLines.Count - maxLines).ToList();
                }
                else
                {
                    result = allLines;
                }

                // Si no encontró líneas, avisar
                if (result.Count == 0)
                {
                    result.Add("[INFO] No hay registros específicos para este lote en el log del motor.");
                    result.Add("[INFO] Esto es normal para errores que ocurren antes de iniciar la ejecución.");
                }
            }
        }
        catch (Exception ex)
        {
            _logger?.LogError($"Error leyendo motor log para lote {loteID}: {ex.Message}");
            result.Add($"[ERROR] No se pudo leer el log del motor: {ex.Message}");
        }

        return result;
    }

    /// <inheritdoc/>
    public async Task<SourceDataSnapshot?> GetSourceDataSnapshotAsync(
        long loteID, string? legajo, int endpointID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();

        // Buscar la fila staging que coincida con loteID + endpointID
        // Usar SELECT * es más simple que listar 200 columnas
        var stagingData = await conn.QueryFirstOrDefaultAsync<dynamic>(
            @"SELECT * FROM Staging_GenericData
              WHERE LoteID = @LoteID 
                AND EndpointID = @EndpointID
              ORDER BY StagingID DESC
              LIMIT 1",
            new { LoteID = loteID, EndpointID = endpointID });

        if (stagingData == null)
            return null;

        var dict = (IDictionary<string, object?>)stagingData;
        int stagingID = Convert.ToInt32(dict["StagingID"] ?? 0);
        string? fechaCreacionStr = dict["FechaProcesamiento"]?.ToString();

        DateTime? fechaCaptura = null;
        if (!string.IsNullOrWhiteSpace(fechaCreacionStr) && DateTime.TryParse(fechaCreacionStr, out var fc))
            fechaCaptura = fc;

        // Extraer todos los campos ValueXXX en un diccionario
        var camposRaw = new Dictionary<string, string?>();
        for (int i = 1; i <= 200; i++)
        {
            string colName = $"Value{i:D3}";
            if (dict.TryGetValue(colName, out var val) && val != null)
            {
                camposRaw[colName] = val.ToString();
            }
        }

        // Si no hay valores directos, retornar null (staging vacío)
        if (camposRaw.Count == 0)
            return null;

        // Cargar field mappings para normalizar nombres
        var fieldMappings = await conn.QueryAsync<dynamic>(
            @"SELECT Nombre, NombreOrigen, Tipo, EsIdentificador, EsActivo
              FROM Config_FieldMappings
              WHERE EndpointID = @EndpointID AND EsActivo = 1",
            new { EndpointID = endpointID });

        var traduccionesDisponibles = new Dictionary<string, string?>();
        var camposNormalizados = new Dictionary<string, string?>();

        foreach (var fm in fieldMappings)
        {
            var fmDict = (IDictionary<string, object?>)fm;
            string? nombre = fmDict["Nombre"]?.ToString();
            string? nombreOrigen = fmDict["NombreOrigen"]?.ToString();
            
            if (string.IsNullOrWhiteSpace(nombre))
                continue;

            traduccionesDisponibles[nombre] = nombreOrigen;

            // Intentar encontrar el valor en ValueXXX usando el NombreOrigen
            string? valor = null;
            if (!string.IsNullOrWhiteSpace(nombreOrigen) && camposRaw.TryGetValue(nombreOrigen, out var v))
            {
                valor = v;
            }
            
            camposNormalizados[nombre] = valor;
        }

        // Si no hay mappings o no encontramos valores, retornar null
        if (camposNormalizados.Count == 0)
            return null;

        // Identificar campos faltantes
        var camposFaltantes = camposNormalizados
            .Where(kvp => string.IsNullOrWhiteSpace(kvp.Value))
            .Select(kvp => kvp.Key)
            .OrderBy(x => x)
            .ToList();

        // Extraer legajo del campo normalizado
        string? legajoExtraido = null;
        if (camposNormalizados.TryGetValue("Legajo", out var leg))
            legajoExtraido = leg;
        else if (camposNormalizados.TryGetValue("ID_EMPLEADO", out var id))
            legajoExtraido = id;
        // Buscar cualquier campo que contenga "Legajo"
        else
        {
            var legajoField = camposNormalizados.FirstOrDefault(x => 
                x.Key.Contains("Legajo", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(x.Value));
            if (!string.IsNullOrEmpty(legajoField.Key))
                legajoExtraido = legajoField.Value;
        }

        // Cargar endpoint
        var endpoint = await GetEndpointAsync(endpointID, ct);
        string endpointNombre = "?";
        if (endpoint != null)
        {
            var epDict = endpoint as dynamic;
            if (epDict != null && epDict.Nombre != null)
                endpointNombre = (string)epDict.Nombre;
            else
            {
                var prop = endpoint.GetType().GetProperty("Nombre");
                if (prop != null)
                    endpointNombre = (string?)prop.GetValue(endpoint) ?? "?";
            }
        }

        var contexto = new Dictionary<string, string?>
        {
            ["EndpointID"] = endpointID.ToString(),
            ["EndpointNombre"] = endpointNombre,
            ["LoteID"] = loteID.ToString(),
            ["Legajo"] = legajo ?? legajoExtraido ?? "N/A"
        };

        var snapshot = new SourceDataSnapshot
        {
            StagingID = stagingID,
            Legajo = legajo ?? legajoExtraido,
            EndpointID = endpointID,
            EndpointNombre = endpointNombre,
            Campos = camposNormalizados,
            CamposFaltantes = camposFaltantes,
            TraduccionesDisponibles = traduccionesDisponibles,
            FechaCaptura = fechaCaptura,
            Contexto = contexto
        };

        return snapshot;
    }

    /// <summary>
    /// Helper: extrae todos los campos de un JsonElement (flattened).
    // =========================================================================
    // OPERACIONES ADICIONALES (llamadas desde ExecutionLogger)
    // =========================================================================

    /// <summary>Actualiza el token OAuth cacheado en Config_Authentication.</summary>
    public async Task UpdateTokenAsync(
        int authID, string token, DateTime expira, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.ExecuteAsync(
            @"UPDATE Config_Authentication SET
                TokenActual          = @Token,
                FechaExpiracionToken = @Expira,
                FechaActualizacion   = datetime('now')
              WHERE AuthID = @AuthID",
            new { AuthID = authID, Token = token,
                  Expira = expira.ToString("yyyy-MM-dd HH:mm:ss") });
    }

    /// <summary>
    /// Actualiza UltimaEjecucion y calcula ProximaEjecucion
    /// según el TipoUnidadTiempo e IntervaloTiempo de la interfaz.
    /// </summary>
    public async Task ActualizarProximaEjecucionAsync(
        int interfaceID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();

        var row = await conn.QueryFirstOrDefaultAsync<dynamic>(
            "SELECT TipoUnidadTiempo, IntervaloTiempo FROM Config_Interfaces WHERE InterfaceID = @id",
            new { id = interfaceID });

        if (row is null) return;

        string unidad    = ((string)row.TipoUnidadTiempo).ToUpperInvariant();
        int    intervalo = (int)(long)row.IntervaloTiempo;

        // Mismo cálculo que al guardar: MINUTOS alineado a grilla, HORAS/DIAS base+intervalo.
        var proxima = CalcularProximaEjecucion(unidad, intervalo, DateTime.UtcNow);

        await conn.ExecuteAsync(
            @"UPDATE Config_Interfaces SET
                UltimaEjecucion  = datetime('now'),
                ProximaEjecucion = @Proxima,
                EjecutandoPor    = NULL,
                LeaseHasta       = NULL
              WHERE InterfaceID = @id",
            new { id = interfaceID,
                  Proxima = proxima.ToString("yyyy-MM-dd HH:mm:ss") });
    }

    // =========================================================================
    // MÉTRICAS Y OBSERVABILIDAD (Fase 1: Captura Integral)
    // =========================================================================

    /// <summary>
    /// Inserta métricas agregadas de inbound (HTTP calls).
    /// </summary>
    public async Task InsertInboundMetricsAsync(LogInboundMetrics metricas, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.ExecuteAsync(
            @"INSERT INTO Log_InboundMetrics
              (LoteID, SistemaOrigen, TotalLlamadas, TiempoTotal_Ms, TiempoPromedio_Ms,
               StatusCode_200, StatusCode_201, StatusCode_400, StatusCode_401, StatusCode_403,
               StatusCode_404, StatusCode_500, StatusCode_Otros, EstadoLote, FechaCreacion)
              VALUES (@LoteID, @SistemaOrigen, @TotalLlamadas, @TiempoTotal_Ms, @TiempoPromedio_Ms,
                      @StatusCode_200, @StatusCode_201, @StatusCode_400, @StatusCode_401, @StatusCode_403,
                      @StatusCode_404, @StatusCode_500, @StatusCode_Otros, @EstadoLote, datetime('now'))",
            metricas);
    }

    /// <summary>
    /// Inserta métricas agregadas de outbound (payloads despachados).
    /// </summary>
    public async Task InsertOutboundMetricsAsync(LogOutboundMetrics metricas, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.ExecuteAsync(
            @"INSERT INTO Log_OutboundMetrics
              (LoteID, SistemaDestino, PayloadsPendientes, PayloadsEnviados, PayloadsError,
               StatusCode_200, StatusCode_201, StatusCode_400, StatusCode_401, StatusCode_403,
               StatusCode_404, StatusCode_500, StatusCode_Otros, TiempoPromedio_Ms, FechaCreacion)
              VALUES (@LoteID, @SistemaDestino, @PayloadsPendientes, @PayloadsEnviados, @PayloadsError,
                      @StatusCode_200, @StatusCode_201, @StatusCode_400, @StatusCode_401, @StatusCode_403,
                      @StatusCode_404, @StatusCode_500, @StatusCode_Otros, @TiempoPromedio_Ms, datetime('now'))",
            metricas);
    }

    /// <summary>
    /// Inserta resumen agregado de códigos de reconciliación (C1-C7).
    /// </summary>
    public async Task InsertReconciliacionResumenAsync(LogReconciliacionResumen resumen, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.ExecuteAsync(
            @"INSERT INTO Log_ReconciliacionResumen
              (LoteID, InterfaceID, ReconciliacionID, C1_Duplicado, C2_Missing, C3_Reconciliado,
               C4_Deuda, C5_Desacuerdo, C6_Excepto_A, C7_Excepto_B, FechaCreacion)
              VALUES (@LoteID, @InterfaceID, @ReconciliacionID, @C1_Duplicado, @C2_Missing, @C3_Reconciliado,
                      @C4_Deuda, @C5_Desacuerdo, @C6_Excepto_A, @C7_Excepto_B, datetime('now'))",
            resumen);
    }

    /// <summary>
    /// Inserta parámetros dinámicos consumidos en el lote.
    /// </summary>
    public async Task InsertParametrosConsumidosAsync(List<LogParametrosConsumidos> parametros, CancellationToken ct = default)
    {
        if (parametros == null || parametros.Count == 0)
            return;

        using var conn = CreateConnection();
        foreach (var p in parametros)
        {
            await conn.ExecuteAsync(
                @"INSERT INTO Log_ParametrosConsumidos
                  (LoteID, NombreParametro, ValorParametro, TipoParametro, FechaCreacion)
                  VALUES (@LoteID, @NombreParametro, @ValorParametro, @TipoParametro, datetime('now'))",
                p);
        }
    }

    /// <summary>
    /// Inserta el valor de un checkpoint (watermark) aplicado.
    /// </summary>
    public async Task InsertCheckpointAplicadoAsync(LogCheckpointAplicado checkpoint, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.ExecuteAsync(
            @"INSERT INTO Log_CheckpointAplicado
              (LoteID, InterfaceID, NombreCheckpoint, ValorAnterior, ValorNuevo, FechaAplicacion)
              VALUES (@LoteID, @InterfaceID, @NombreCheckpoint, @ValorAnterior, @ValorNuevo, datetime('now'))",
            checkpoint);
    }

    /// <summary>
    /// Inserta detalles granulares de rechazos de validación.
    /// </summary>
    public async Task InsertRechazoDetalleAsync(List<LogRechazoDetalle> rechazos, CancellationToken ct = default)
    {
        if (rechazos == null || rechazos.Count == 0)
            return;

        using var conn = CreateConnection();
        foreach (var r in rechazos)
        {
            await conn.ExecuteAsync(
                @"INSERT INTO Log_RechazoDetalle
                  (LoteID, InterfaceID, ClaveNegocio, CampoRechazado, ReglaValidacion,
                   ValorRecibido, ValorEsperado, Motivo, FechaCreacion)
                  VALUES (@LoteID, @InterfaceID, @ClaveNegocio, @CampoRechazado, @ReglaValidacion,
                          @ValorRecibido, @ValorEsperado, @Motivo, datetime('now'))",
                r);
        }
    }

    /// <summary>
    /// Inserta error con contexto integral (tabla central de diagnóstico).
    /// </summary>
    public async Task<int> InsertErrorDiagnosticoAsync(LogErrorDiagnostico error, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        
        // DEBUG: Log del valor antes de insertar
        _logger?.LogWarning(
            "[InsertErrorDiagnosticoAsync] ErrorID={ErrorID}, TipoError={TipoError}, ContextoAtajo_JSON={ContextoLen} chars, TipoAtajo={TipoAtajo}",
            error.ErrorDiagnosticoID, error.TipoError, error.ContextoAtajo_JSON?.Length ?? 0, error.TipoAtajo);
        
        // Insert sin especificar ErrorDiagnosticoID para que SQLite lo asigne automáticamente
        await conn.ExecuteAsync(
            @"INSERT INTO Log_ErrorDiagnostico
              (LoteID, InterfaceID, EndpointID_Origen, ClaveNegocio, TipoError, EstadoError,
               StagingData_JSON, CamposFaltantes_JSON, AccionRecomendada,
               RutaAtajo, TipoAtajo, ContextoAtajo_JSON, EstadoAtajo,
               NombrePaso, Paso_OrdenEjecucion, HTTP_StatusCode, DetalleError, StackTrace, FechaError)
              VALUES (@LoteID, @InterfaceID, @EndpointID_Origen, @ClaveNegocio, @TipoError, @EstadoError,
                      @StagingDataJson, @CamposFaltantesJson, @AccionRecomendada,
                      @RutaAtajo, @TipoAtajo, @ContextoAtajo_JSON, @EstadoAtajo,
                      @NombrePaso, @Paso_OrdenEjecucion, @HTTP_StatusCode, @DetalleError, @StackTrace, datetime('now'))",
            error);
        
        // Obtener el ID que acaba de asignarse
        var nextId = await conn.QuerySingleAsync<int>(
            "SELECT last_insert_rowid() as ID");
        
        error.ErrorDiagnosticoID = nextId;
        return nextId;
    }

    /// <summary>
    /// Actualiza la RutaAtajo de un error ya insertado.
    /// </summary>
    public async Task UpdateErrorRutaAtaljoAsync(long errorDiagnosticoID, string? rutaAtajo, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.ExecuteAsync(
            @"UPDATE Log_ErrorDiagnostico
              SET RutaAtajo = @RutaAtajo
              WHERE ErrorDiagnosticoID = @ID",
            new { ID = errorDiagnosticoID, RutaAtajo = rutaAtajo });
    }

    /// <summary>
    /// Inserta cambios en la configuración del sistema (auditoría).
    /// </summary>
    public async Task InsertAuditoriaConfiguracionAsync(
        string tablaAfectada, string operacionTipo, string registroID,
        string? camposAnterior, string? camposNuevo, string? motivo = null,
        CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.ExecuteAsync(
            @"INSERT INTO Config_AuditoriaConfiguracion
              (TablaAfectada, OperacionTipo, RegistroID, CamposAnterior, CamposNuevo,
               UsuarioMigracion, HostMigracion, FechaAuditoria, Motivo)
              VALUES (@Tabla, @Operacion, @Registro, @Anterior, @Nuevo,
                      @Usuario, @Host, datetime('now'), @Motivo)",
            new
            {
                Tabla = tablaAfectada,
                Operacion = operacionTipo,
                Registro = registroID,
                Anterior = camposAnterior,
                Nuevo = camposNuevo,
                Usuario = ObtenerUsuario(),
                Host = Environment.MachineName,
                Motivo = motivo
            });
    }

    /// <summary>
    /// DEBUG: Obtiene info de las columnas de Log_ErrorDiagnostico
    /// </summary>
    public async Task<List<string>> GetLogErrorDiagnosticoColumnsAsync(CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var columns = (await conn.QueryAsync<string>(
            "SELECT name FROM pragma_table_info('Log_ErrorDiagnostico') ORDER BY cid"))
            .ToList();
        return columns;
    }

    /// <summary>
    /// Obtiene un error específico por ID.
    /// </summary>
    public async Task<LogErrorDiagnostico?> GetErrorDiagnosticoByIdAsync(
        int errorId, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var query = @"
            SELECT 
                ErrorDiagnosticoID,
                LoteID,
                InterfaceID,
                EndpointID_Origen,
                ClaveNegocio,
                TipoError,
                EstadoError,
                StagingData_JSON,
                CamposFaltantes_JSON,
                AccionRecomendada,
                RutaAtajo,
                TipoAtajo,
                ContextoAtajo_JSON as ContextoAtajo_JSON,
                EstadoAtajo,
                NombrePaso,
                Paso_OrdenEjecucion,
                HTTP_StatusCode,
                DetalleError,
                StackTrace,
                FechaError,
                FechaResolucion,
                ResueltoPor,
                NotasResolucion,
                DuracionMinutos
            FROM Log_ErrorDiagnostico 
            WHERE ErrorDiagnosticoID = @id 
            LIMIT 1";
        var row = await conn.QueryFirstOrDefaultAsync<LogErrorDiagnostico>(query, new { id = errorId });
        return row;
    }

    /// <summary>
    /// Obtiene lista de errores de diagnóstico por lote.
    /// </summary>
    public async Task<List<LogErrorDiagnostico>> GetErroresDiagnosticoAsync(
        int loteID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var query = @"
            SELECT 
                ErrorDiagnosticoID,
                LoteID,
                InterfaceID,
                EndpointID_Origen,
                ClaveNegocio,
                TipoError,
                EstadoError,
                StagingData_JSON,
                CamposFaltantes_JSON,
                AccionRecomendada,
                RutaAtajo,
                TipoAtajo,
                ContextoAtajo_JSON as ContextoAtajo_JSON,
                EstadoAtajo,
                NombrePaso,
                Paso_OrdenEjecucion,
                HTTP_StatusCode,
                DetalleError,
                StackTrace,
                FechaError,
                FechaResolucion,
                ResueltoPor,
                NotasResolucion,
                DuracionMinutos
            FROM Log_ErrorDiagnostico 
            WHERE LoteID = @lote 
            ORDER BY FechaError DESC";
        var rows = (await conn.QueryAsync<LogErrorDiagnostico>(query, new { lote = loteID })).ToList();
        return rows;
    }

    /// <summary>
    /// Obtiene todos los errores de diagnóstico registrados.
    /// </summary>
    public async Task<List<LogErrorDiagnostico>> GetTodosLosErroresDiagnosticoAsync(CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var query = @"
            -- Errores registrados en Log_ErrorDiagnostico
            SELECT 
                e.ErrorDiagnosticoID,
                e.LoteID,
                e.InterfaceID,
                e.EndpointID_Origen,
                e.ClaveNegocio,
                e.TipoError,
                e.EstadoError,
                e.StagingData_JSON,
                e.CamposFaltantes_JSON,
                e.AccionRecomendada,
                e.RutaAtajo,
                e.TipoAtajo,
                e.ContextoAtajo_JSON as ContextoAtajo_JSON,
                e.EstadoAtajo,
                COALESCE(s.NombrePaso, 'N/A') as NombrePaso,
                COALESCE(s.PasoNumero, 0) as Paso_OrdenEjecucion,
                e.HTTP_StatusCode,
                e.DetalleError,
                e.StackTrace,
                e.FechaError,
                e.FechaResolucion,
                e.ResueltoPor,
                e.NotasResolucion,
                e.DuracionMinutos
            FROM Log_ErrorDiagnostico e
            LEFT JOIN Log_ExecutionSteps s ON e.LoteID = s.LoteID 
                AND e.Paso_OrdenEjecucion = s.PasoNumero
            
            UNION ALL
            
            -- Errores detectados en Log_ExecutionSteps sin registro en Log_ErrorDiagnostico
            SELECT 
                0 as ErrorDiagnosticoID,
                s.LoteID,
                b.InterfaceID,
                NULL as EndpointID_Origen,
                NULL as ClaveNegocio,
                'ERROR_STEP' as TipoError,
                'EN_VIVO' as EstadoError,
                NULL as StagingData_JSON,
                NULL as CamposFaltantes_JSON,
                'Revisar paso fallido' as AccionRecomendada,
                NULL as RutaAtajo,
                NULL as TipoAtajo,
                NULL as ContextoAtajo_JSON,
                NULL as EstadoAtajo,
                s.NombrePaso,
                s.PasoNumero as Paso_OrdenEjecucion,
                NULL as HTTP_StatusCode,
                s.DetalleError,
                NULL as StackTrace,
                s.FechaInicio as FechaError,
                NULL as FechaResolucion,
                NULL as ResueltoPor,
                NULL as NotasResolucion,
                NULL as DuracionMinutos
            FROM Log_ExecutionSteps s
            INNER JOIN Log_ExecutionBatches b ON s.LoteID = b.LoteID
            WHERE s.EstadoPaso IN ('CON_ERRORES', 'FALLIDO')
                AND NOT EXISTS (
                    SELECT 1 FROM Log_ErrorDiagnostico e 
                    WHERE e.LoteID = s.LoteID 
                    AND e.Paso_OrdenEjecucion = s.PasoNumero
                )
            
            UNION ALL
            
            -- Lotes con estado FALLIDO a nivel batch, sin ErrorDiagnostico registrado
            SELECT 
                0 as ErrorDiagnosticoID,
                b.LoteID,
                b.InterfaceID,
                NULL as EndpointID_Origen,
                NULL as ClaveNegocio,
                'ERROR_BATCH' as TipoError,
                'EN_VIVO' as EstadoError,
                NULL as StagingData_JSON,
                NULL as CamposFaltantes_JSON,
                'Revisar lote fallido' as AccionRecomendada,
                NULL as RutaAtajo,
                NULL as TipoAtajo,
                NULL as ContextoAtajo_JSON,
                NULL as EstadoAtajo,
                'N/A' as NombrePaso,
                0 as Paso_OrdenEjecucion,
                NULL as HTTP_StatusCode,
                'Lote marcado como FALLIDO sin registro de error en pasos' as DetalleError,
                NULL as StackTrace,
                b.FechaInicio as FechaError,
                NULL as FechaResolucion,
                NULL as ResueltoPor,
                NULL as NotasResolucion,
                NULL as DuracionMinutos
            FROM Log_ExecutionBatches b
            WHERE b.Estado = 'FALLIDO'
                AND NOT EXISTS (
                    SELECT 1 FROM Log_ErrorDiagnostico e 
                    WHERE e.LoteID = b.LoteID
                )
                AND NOT EXISTS (
                    SELECT 1 FROM Log_ExecutionSteps s 
                    WHERE s.LoteID = b.LoteID 
                    AND s.EstadoPaso IN ('CON_ERRORES', 'FALLIDO')
                )
            
            ORDER BY FechaError DESC";
        
        var rows = (await conn.QueryAsync<LogErrorDiagnostico>(query)).ToList();
        
        // Agrupar por LoteID: preferir registros con ErrorDiagnosticoID > 0
        return rows.GroupBy(r => r.LoteID)
                   .Select(g => g.OrderBy(x => x.ErrorDiagnosticoID == 0 ? 1 : 0).First())
                   .OrderByDescending(x => x.FechaError)
                   .ToList();
    }

    // ── Resolución de Errores (Fase 2.1) ─────────────────────────────────────

    /// <summary>
    /// Marca un error como resuelto con auditor, notas y duración.
    /// </summary>
    public async Task<bool> UpdateErrorResueltoAsync(
        long errorDiagnosticoID, 
        string auditor, 
        string? notas, 
        CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var query = @"
UPDATE Log_ErrorDiagnostico 
SET FechaResolucion = datetime('now'),
    ResueltoPor = @auditor,
    NotasResolucion = @notas,
    DuracionMinutos = CAST((julianday(datetime('now')) - julianday(FechaError)) * 24 * 60 AS INTEGER)
WHERE ErrorDiagnosticoID = @id";
        var result = await conn.ExecuteAsync(query, new { id = errorDiagnosticoID, auditor, notas });
        return result > 0;
    }

    /// <summary>
    /// Obtiene errores no resueltos (FechaResolucion IS NULL).
    /// </summary>
    public async Task<List<LogErrorDiagnostico>> GetErroresNoResueltosAsync(CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var query = @"
            SELECT 
                ErrorDiagnosticoID,
                LoteID,
                InterfaceID,
                EndpointID_Origen,
                ClaveNegocio,
                TipoError,
                EstadoError,
                StagingData_JSON,
                CamposFaltantes_JSON,
                AccionRecomendada,
                RutaAtajo,
                TipoAtajo,
                ContextoAtajo_JSON as ContextoAtajo_JSON,
                EstadoAtajo,
                NombrePaso,
                Paso_OrdenEjecucion,
                HTTP_StatusCode,
                DetalleError,
                StackTrace,
                FechaError,
                FechaResolucion,
                ResueltoPor,
                NotasResolucion,
                DuracionMinutos
            FROM Log_ErrorDiagnostico 
            WHERE FechaResolucion IS NULL 
            ORDER BY FechaError DESC";
        var rows = (await conn.QueryAsync<LogErrorDiagnostico>(query)).ToList();
        return rows;
    }

    /// <summary>
    /// Obtiene errores resueltos (FechaResolucion IS NOT NULL).
    /// </summary>
    public async Task<List<LogErrorDiagnostico>> GetErroresResueltosAsync(CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var query = @"
            SELECT 
                ErrorDiagnosticoID,
                LoteID,
                InterfaceID,
                EndpointID_Origen,
                ClaveNegocio,
                TipoError,
                EstadoError,
                StagingData_JSON,
                CamposFaltantes_JSON,
                AccionRecomendada,
                RutaAtajo,
                TipoAtajo,
                ContextoAtajo_JSON as ContextoAtajo_JSON,
                EstadoAtajo,
                NombrePaso,
                Paso_OrdenEjecucion,
                HTTP_StatusCode,
                DetalleError,
                StackTrace,
                FechaError,
                FechaResolucion,
                ResueltoPor,
                NotasResolucion,
                DuracionMinutos
            FROM Log_ErrorDiagnostico 
            WHERE FechaResolucion IS NOT NULL 
            ORDER BY FechaResolucion DESC";
        var rows = (await conn.QueryAsync<LogErrorDiagnostico>(query)).ToList();
        return rows;
    }

    /// <summary>
    /// Calcula duración promedia entre FechaError y FechaResolucion para errores resueltos.
    /// </summary>
    public async Task<double?> GetDuracionPromediaAsync(CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        var query = @"
SELECT AVG(CAST((julianday(FechaResolucion) - julianday(FechaError)) * 24 * 60 AS REAL)) AS PromeidoMinutos
FROM Log_ErrorDiagnostico 
WHERE FechaResolucion IS NOT NULL";
        var result = await conn.QueryFirstOrDefaultAsync<double?>(query);
        return result;
    }

    /// <summary>
    /// Obtiene métricas inbound por lote.
    /// </summary>
    public async Task<LogInboundMetrics?> GetMetricasInboundAsync(
        int loteID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        return await conn.QueryFirstOrDefaultAsync<LogInboundMetrics>(
            "SELECT * FROM Log_InboundMetrics WHERE LoteID = @lote",
            new { lote = loteID });
    }

    /// <summary>
    /// Obtiene métricas outbound por lote.
    /// </summary>
    public async Task<LogOutboundMetrics?> GetMetricasOutboundAsync(
        int loteID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        return await conn.QueryFirstOrDefaultAsync<LogOutboundMetrics>(
            "SELECT * FROM Log_OutboundMetrics WHERE LoteID = @lote",
            new { lote = loteID });
    }

    /// <summary>
    /// Obtiene resumen de reconciliación (códigos C1-C7) para un lote.
    /// </summary>
    public async Task<List<LogReconciliacionResumen>> GetReconciliacionResumenAsync(
        int loteID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        return (await conn.QueryAsync<LogReconciliacionResumen>(
            "SELECT * FROM Log_ReconciliacionResumen WHERE LoteID = @lote",
            new { lote = loteID })).ToList();
    }

    /// <summary>
    /// Obtiene parámetros consumidos en un lote.
    /// </summary>
    public async Task<List<LogParametrosConsumidos>> GetParametrosConsumidosAsync(
        int loteID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        return (await conn.QueryAsync<LogParametrosConsumidos>(
            "SELECT * FROM Log_ParametrosConsumidos WHERE LoteID = @lote ORDER BY FechaCreacion",
            new { lote = loteID })).ToList();
    }

    /// <summary>
    /// Obtiene checkpoints aplicados en un lote.
    /// </summary>
    public async Task<List<LogCheckpointAplicado>> GetCheckpointsAplicadosAsync(
        int loteID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        return (await conn.QueryAsync<LogCheckpointAplicado>(
            "SELECT * FROM Log_CheckpointAplicado WHERE LoteID = @lote ORDER BY FechaAplicacion",
            new { lote = loteID })).ToList();
    }

    /// <summary>
    /// Obtiene detalles de rechazos de validación para un lote.
    /// </summary>
    public async Task<List<LogRechazoDetalle>> GetRechazosDetalleAsync(
        int loteID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        return (await conn.QueryAsync<LogRechazoDetalle>(
            "SELECT * FROM Log_RechazoDetalle WHERE LoteID = @lote ORDER BY CampoRechazado, ReglaValidacion",
            new { lote = loteID })).ToList();
    }

    private static string ObtenerUsuario()
    {
        var dom = Environment.UserDomainName;
        var usr = Environment.UserName;
        return string.IsNullOrEmpty(dom) ? usr : $"{dom}\\{usr}";
    }

    // ════════════════════════════════════════════════════════════════════════════
    // ░ ACCIONES CORRECTIVAS (Corrective Actions) ░
    // ════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Actualiza el valor de un campo en staging para un lote.
    /// </summary>
    public async Task UpdateStagingFieldAsync(long loteID, string campo, string nuevoValor, CancellationToken ct = default)
    {
        const string sql = @"
            UPDATE Staging_AtributosLote
            SET ValorAtributo = @nuevoValor
            WHERE LoteID = @loteID
              AND NombreCampo = @campo";

        using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);
        await conn.ExecuteAsync(sql, new { loteID, campo, nuevoValor });
    }

    /// <summary>
    /// Crea un nuevo mapeo de transformación en Config_TransformMappings.
    /// </summary>
    public async Task CrearTransformMappingAsync(
        int interfaceID,
        string campoOrigen,
        string campoDestino,
        string? transformacion = null,
        CancellationToken ct = default)
    {
        const string sql = @"
            INSERT INTO Config_TransformMappings
            (InterfaceID, NombreCampoOrigen, NombreCampoDestino, Transformacion, Orden, EsClaveConsolidacion, Obligatorio)
            VALUES (@interfaceID, @campoOrigen, @campoDestino, @transformacion, 
                    (SELECT COALESCE(MAX(Orden), 0) + 1 FROM Config_TransformMappings WHERE InterfaceID = @interfaceID),
                    0, 1)";

        using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);
        await conn.ExecuteAsync(sql, new { interfaceID, campoOrigen, campoDestino, transformacion });
    }

    /// <summary>
    /// Agrega una equivalencia de código a Config_CodigoEquivalencias.
    /// </summary>
    public async Task AgregarCodigoEquivalenciaAsync(
        string dominio,
        string codigoOrigen,
        string codigoDestino,
        string tenant = "DEFAULT",
        CancellationToken ct = default)
    {
        const string sql = @"
            INSERT OR IGNORE INTO Config_CodigoEquivalencias
            (Dominio, Tenant, CodigoOrigen, CodigoDestino, Activo, FechaCreacion)
            VALUES (@dominio, @tenant, @codigoOrigen, @codigoDestino, 1, datetime('now'))";

        using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);
        await conn.ExecuteAsync(sql, new { dominio, tenant, codigoOrigen, codigoDestino });
    }

    /// <summary>
    /// Marca un step para reintento (reseteando su estado a PENDIENTE).
    /// </summary>
    public async Task MarcarStepParaReintento(long loteID, long stepID, CancellationToken ct = default)
    {
        const string sql = @"
            UPDATE Log_ExecutionSteps
            SET EstadoPaso = 'PENDIENTE', 
                FechaInicio = NULL,
                FechaFin = NULL,
                DetalleError = NULL
            WHERE LoteID = @loteID AND StepID = @stepID";

        using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);
        await conn.ExecuteAsync(sql, new { loteID, stepID });
    }
}
