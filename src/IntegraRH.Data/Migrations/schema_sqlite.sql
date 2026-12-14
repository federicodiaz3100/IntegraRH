/*
================================================================================
  IntegraRH - Schema SQLite (Distribuible al cliente)
  Versión schema: 1.0
  Fecha: 2026-09-21

  Propósito:
    Este archivo genera la base de datos SQLite que acompaña al ejecutable
    IntegraRH.exe en cada instalación cliente.

  Diferencias respecto al schema SQL Server:
    - IDENTITY → INTEGER PRIMARY KEY AUTOINCREMENT
    - DATETIME → TEXT (ISO8601: 'YYYY-MM-DD HH:MM:SS')
    - BIT      → INTEGER (0/1)
    - VARCHAR/NVARCHAR → TEXT
    - No soporta FK enforcement por default (PRAGMA foreign_keys = ON para activar)
    - No soporta procedimientos almacenados (la lógica vive en C#)
    - No soporta vistas complejas con funciones de fecha (se simplifican)

  Uso:
    sqlite3 integrarh.db < schema_sqlite.sql

  También se puede ejecutar desde C# en el startup del servicio usando
  el método DatabaseRepository.EnsureSchemaAsync() que lee este archivo.
================================================================================
*/

PRAGMA journal_mode = WAL;
PRAGMA foreign_keys = ON;
PRAGMA encoding = 'UTF-8';

-- ============================================================================
-- Schema versioning (siempre primero para migraciones)
-- ============================================================================
CREATE TABLE IF NOT EXISTS Schema_Version (
    VersionID       INTEGER PRIMARY KEY AUTOINCREMENT,
    Version         TEXT    NOT NULL,
    Descripcion     TEXT    NULL,
    FechaAplicacion TEXT    NOT NULL DEFAULT (datetime('now'))
);

-- Solo insertar la versión si la tabla estaba vacía (primera inicialización)
INSERT INTO Schema_Version (Version, Descripcion)
SELECT '1.0.0', 'Schema inicial IntegraRH'
WHERE NOT EXISTS (SELECT 1 FROM Schema_Version WHERE Version = '1.0.0');

-- ============================================================================
-- Config_Authentication
-- ============================================================================
CREATE TABLE IF NOT EXISTS Config_Authentication (
    AuthID                  INTEGER PRIMARY KEY AUTOINCREMENT,
    SistemaOrigen           TEXT    NOT NULL UNIQUE,
    TipoAuth                TEXT    NOT NULL,
    AuthURL                 TEXT    NULL,
    MetodoHTTP              TEXT    NOT NULL DEFAULT 'POST',
    ApiKey                  TEXT    NULL,
    ApiSecret               TEXT    NULL,
    Username                TEXT    NULL,
    Password                TEXT    NULL,
    CompanyId               TEXT    NULL,
    ClientId                TEXT    NULL,
    OAuthGrantType          TEXT    NULL,
    JSON_Path_Token         TEXT    NULL,
    TokenActual             TEXT    NULL,
    FechaExpiracionToken    TEXT    NULL,
    EsActivo                INTEGER NOT NULL DEFAULT 1,
    FechaCreacion           TEXT    NOT NULL DEFAULT (datetime('now')),
    FechaActualizacion      TEXT    NULL
);

-- ============================================================================
-- Config_AuthParams
-- ============================================================================
CREATE TABLE IF NOT EXISTS Config_AuthParams (
    AuthParamID         INTEGER PRIMARY KEY AUTOINCREMENT,
    AuthID              INTEGER NOT NULL,
    ParamNombre         TEXT    NOT NULL,
    ParamValor          TEXT    NULL,
    EsSensible          INTEGER NOT NULL DEFAULT 0,
    EsActivo            INTEGER NOT NULL DEFAULT 1,
    FechaCreacion       TEXT    NOT NULL DEFAULT (datetime('now')),
    FechaActualizacion  TEXT    NULL,
    UNIQUE (AuthID, ParamNombre),
    FOREIGN KEY (AuthID) REFERENCES Config_Authentication(AuthID) ON DELETE CASCADE
);

-- ============================================================================
-- Config_Endpoints
-- ============================================================================
CREATE TABLE IF NOT EXISTS Config_Endpoints (
    EndpointID              INTEGER PRIMARY KEY AUTOINCREMENT,
    SistemaOrigen           TEXT    NOT NULL,
    AuthID                  INTEGER NULL,
    NombreEndpoint          TEXT    NOT NULL,
    URL_Base                TEXT    NOT NULL,
    RutaEndpoint            TEXT    NOT NULL,
    MetodoHTTP              TEXT    NOT NULL DEFAULT 'GET',
    TablaStagingDestino     TEXT    NOT NULL DEFAULT 'Staging_GenericData',
    -- Endpoint virtual/sin API: ancla de schema para dominios de referencia que aún no
    -- tienen API. Con SinApi=1 el endpoint NO se captura (ningún paso INBOUND lo llama);
    -- sus Config_FieldMappings definen las columnas del catálogo y la carga es manual.
    -- Flip MANUAL→AUTO sin migración: completar URL_Base/RutaEndpoint/AuthID y poner SinApi=0.
    SinApi                  INTEGER NOT NULL DEFAULT 0,
    -- Guardia M1: con 1, un 404 en la primera página de un GET cuenta como lectura fallida
    -- (el lado derecho de una reconciliación queda no concluyente). Con 0, es colección vacía.
    Tratar404ComoFallida    INTEGER NOT NULL DEFAULT 0,
    TipoBody                TEXT    NOT NULL DEFAULT 'NONE',
    BodyTemplate            TEXT    NULL,
    PreRequestScript        TEXT    NULL,
    PostRequestScript       TEXT    NULL,
    TenantCode              TEXT    NULL,
    -- Paginación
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
    JSONPath_NodosDatos     TEXT    NULL DEFAULT '$.data',
    PaginaInicial           INTEGER NOT NULL DEFAULT 1,
    -- Descubrimiento incremental (checkpoint): watermark tipado por (interfaz, endpoint).
    -- La definicion vive aqui; el valor observado se guarda en Config_InterfaceCheckpoint.
    CheckpointHabilitado    INTEGER NOT NULL DEFAULT 0,
    CheckpointCampo         TEXT    NULL,   -- NombreCampoDestino del mapping usado como checkpoint
    CheckpointTipo          TEXT    NULL,   -- datetime | number | text
    CheckpointOperador      TEXT    NULL,   -- ge | gt (default ge)
    EsActivo                INTEGER NOT NULL DEFAULT 1,
    FechaCreacion           TEXT    NOT NULL DEFAULT (datetime('now')),
    FOREIGN KEY (AuthID) REFERENCES Config_Authentication(AuthID)
);

-- ============================================================================
-- Config_EndpointHeaders
-- ============================================================================
CREATE TABLE IF NOT EXISTS Config_EndpointHeaders (
    HeaderID        INTEGER PRIMARY KEY AUTOINCREMENT,
    EndpointID      INTEGER NOT NULL,
    HeaderNombre    TEXT    NOT NULL,
    HeaderValor     TEXT    NOT NULL,
    EsDinamico      INTEGER NOT NULL DEFAULT 0,
    EsActivo        INTEGER NOT NULL DEFAULT 1,
    UNIQUE (EndpointID, HeaderNombre),
    FOREIGN KEY (EndpointID) REFERENCES Config_Endpoints(EndpointID) ON DELETE CASCADE
);

-- ============================================================================
-- Config_EndpointParams
-- ============================================================================
CREATE TABLE IF NOT EXISTS Config_EndpointParams (
    ParamID             INTEGER PRIMARY KEY AUTOINCREMENT,
    EndpointID          INTEGER NOT NULL,
    NombreParametro     TEXT    NOT NULL,
    ValorParametro      TEXT    NOT NULL,
    EsDinamico          INTEGER NOT NULL DEFAULT 0,
    EsActivo            INTEGER NOT NULL DEFAULT 1,
    FOREIGN KEY (EndpointID) REFERENCES Config_Endpoints(EndpointID)
);

-- ============================================================================
-- Config_FieldMappings
-- ============================================================================
CREATE TABLE IF NOT EXISTS Config_FieldMappings (
    MappingID           INTEGER PRIMARY KEY AUTOINCREMENT,
    EndpointID          INTEGER NOT NULL,
    JSON_Path           TEXT    NOT NULL,
    ColumnaStaging      TEXT    NOT NULL,
    TipoDato            TEXT    NOT NULL DEFAULT 'TEXT',
    NombreCampoDestino  TEXT    NOT NULL,
    EsClaveNegocio      INTEGER NOT NULL DEFAULT 0,  -- 1 = parte de la clave de negocio para deteccion incremental
    EsActivo            INTEGER NOT NULL DEFAULT 1,
    FOREIGN KEY (EndpointID) REFERENCES Config_Endpoints(EndpointID)
);

-- ============================================================================
-- Config_EndpointColumnMappings
--   Análogo de salida de Config_FieldMappings, para endpoints sqlserver://:
--   cada fila mapea una ruta del payload JSON consolidado a una columna de la
--   tabla destino. Las filas con EsClave=1 forman la clave del MERGE (upsert).
--   La tabla destino vive en Config_EndpointParams (parametro TargetTable).
-- ============================================================================
CREATE TABLE IF NOT EXISTS Config_EndpointColumnMappings (
    MappingID           INTEGER PRIMARY KEY AUTOINCREMENT,
    EndpointID          INTEGER NOT NULL,
    RutaJSON            TEXT    NOT NULL,   -- ruta en el payload: 'employeeId' / 'person.name'
    NombreColumna       TEXT    NOT NULL,   -- columna destino (validada como identificador)
    TipoDato            TEXT    NOT NULL DEFAULT 'TEXT',  -- TEXT | INT | DECIMAL | DATETIME | BIT
    EsClave             INTEGER NOT NULL DEFAULT 0,       -- 1 = participa del ON del MERGE
    Orden               INTEGER NOT NULL DEFAULT 0,
    EsActivo            INTEGER NOT NULL DEFAULT 1,
    FOREIGN KEY (EndpointID) REFERENCES Config_Endpoints(EndpointID)
);

-- ============================================================================
-- Config_InterfaceTipos
--   Diccionario configurable de tipos de interfaz + flags de capacidad que el
--   motor lee (NUNCA por el string del nombre). Cada interfaz referencia un tipo
--   vía Config_Interfaces.TipoInterfaceID (FK lógica, nullable).
--   Flags (fuente única de comportamiento):
--     SoloLectura           la interfaz no escribe en destino (el motor no despacha OUTBOUND).
--     EsSistema             probe/test/diagnóstico: excluida de KPIs productivos.
--     RequiereResguardoReal productiva: resguardo extra antes de una corrida REAL.
--     ModoCatalogo          intención de captura de catálogo (refuerza SoloLectura).
-- ============================================================================
CREATE TABLE IF NOT EXISTS Config_InterfaceTipos (
    TipoInterfaceID         INTEGER PRIMARY KEY AUTOINCREMENT,
    Codigo                  TEXT    NOT NULL UNIQUE,
    Nombre                  TEXT    NOT NULL,
    Descripcion             TEXT    NULL,
    SoloLectura             INTEGER NOT NULL DEFAULT 0,
    EsSistema               INTEGER NOT NULL DEFAULT 0,
    RequiereResguardoReal   INTEGER NOT NULL DEFAULT 0,
    ModoCatalogo            INTEGER NOT NULL DEFAULT 0
);

-- Semilla del diccionario (idempotente por Codigo). Agregar un tipo nuevo es una
-- fila aquí (o en la UI), no código; el motor sólo consume los flags.
INSERT OR IGNORE INTO Config_InterfaceTipos
    (TipoInterfaceID, Codigo, Nombre, Descripcion, SoloLectura, EsSistema, RequiereResguardoReal, ModoCatalogo) VALUES
    (1, 'PRODUCTIVA', 'Productiva', 'Integración de cliente real que escribe en destino.', 0, 0, 1, 0),
    (2, 'TENANT',     'Tenant',     'Mantenimiento de tenants del proveedor (Visma).',     0, 1, 0, 0),
    (3, 'TEST',       'Test',       'Prueba aislada de alta/diagnóstico.',                 0, 1, 0, 0),
    (4, 'SONDA',      'Sonda',      'Sonda de sólo lectura para capturar ids/catálogos.',  1, 1, 0, 0),
    (5, 'CATALOGO',   'Catálogo',   'Captura de datos de referencia (catálogo).',          1, 0, 0, 1);

-- ============================================================================
-- Config_Interfaces
-- ============================================================================
CREATE TABLE IF NOT EXISTS Config_Interfaces (
    InterfaceID             INTEGER PRIMARY KEY AUTOINCREMENT,
    NombreInterface         TEXT    NOT NULL UNIQUE,
    Descripcion             TEXT    NULL,
    -- Tipo de interfaz (FK lógica a Config_InterfaceTipos). NULL = sin clasificar.
    -- El motor lee los flags del tipo, nunca el Codigo/Nombre.
    TipoInterfaceID         INTEGER NULL,
    TipoUnidadTiempo        TEXT    NOT NULL DEFAULT 'MINUTOS',
    IntervaloTiempo         INTEGER NOT NULL DEFAULT 60,
    -- Ventana horaria de ejecución. El nombre de esta columna es HoraInicio (literal, sin
    -- caracteres invisibles): así se llama en las bases existentes y en las queries del
    -- repositorio. SchemaCanonicalTests prohíbe nombres no-ASCII en el schema canónico.
    HoraInicio              TEXT    NULL DEFAULT '00:00:00',
    HoraFinPermitida        TEXT    NULL DEFAULT '23:59:59',
    UltimaEjecucion         TEXT    NULL,
    ProximaEjecucion        TEXT    NULL,
    -- Reserva de trabajo del scheduler: instancia del Engine que tomó la interfaz y hasta
    -- cuándo vale su lease (UTC). NULL = no en ejecución. Ver documentacion-tecnica.md §10.6.
    EjecutandoPor           TEXT    NULL,
    LeaseHasta              TEXT    NULL,
    -- Parámetros de corrida a demanda (JSON {"clave":"valor"}); scratch efímero que el
    -- disparo manual escribe y el Engine consume/limpia al abrir el lote. NULL = sin parámetros.
    ParametrosEjecucion     TEXT    NULL,
    EsActivo                INTEGER NOT NULL DEFAULT 1,
    FechaCreacion           TEXT    NOT NULL DEFAULT (datetime('now'))
);

-- ============================================================================
-- Config_InterfaceSteps
-- ============================================================================
CREATE TABLE IF NOT EXISTS Config_InterfaceSteps (
    StepID                  INTEGER PRIMARY KEY AUTOINCREMENT,
    InterfaceID             INTEGER NOT NULL,
    OrdenPaso               INTEGER NOT NULL,
    TipoPaso                TEXT    NOT NULL,
    EndpointID_Inbound      INTEGER NULL,
    EndpointID_Outbound     INTEGER NULL,
    TransformHandler        TEXT    NULL,
    TenantId                TEXT    NULL,  -- tenant para sistemas multi-tenant (ej: Visma). Valor que viaja en el header TenantHeaderNombre
    TenantHeaderNombre      TEXT    NULL,  -- nombre del header del tenant en este paso; NULL = TenantHeader de la autenticacion, o 'X-Tenant-Id'
    ModoIncremental         INTEGER NOT NULL DEFAULT 0,  -- 1 = solo registra novedades (nuevo+modificado) vs ultima ejecucion
    BodyTemplate            TEXT    NULL,  -- override del BodyTemplate del endpoint para este paso (reemplazo total; soporta {{collect:...}})
    Filtro                  TEXT NULL,
    RequiereReconciliacionID INTEGER NULL,
    ReconciliacionID        INTEGER NULL,  -- reconciliación que ejecuta este paso CONSOLIDATE_TRANSFORM 'Reconcile' (permite varias por interfaz); NULL = la activa única
    EsActivo                INTEGER NOT NULL DEFAULT 1,
    UNIQUE (InterfaceID, OrdenPaso),
    FOREIGN KEY (InterfaceID)         REFERENCES Config_Interfaces(InterfaceID),
    FOREIGN KEY (EndpointID_Inbound)  REFERENCES Config_Endpoints(EndpointID),
    FOREIGN KEY (EndpointID_Outbound) REFERENCES Config_Endpoints(EndpointID)
);

-- ============================================================================
-- Config_Tenants
--   Catálogo de tenants (empresas) por sistema de autenticación. Usado por
--   proveedores multi-tenant como Visma. Se sincroniza desde la API del proveedor
--   (ej: GET /account/tenants) mediante el paso SYNC_TENANTS, y sirve para saber
--   qué TenantId asignar a cada paso de interfaz (Config_InterfaceSteps.TenantId).
-- ============================================================================
CREATE TABLE IF NOT EXISTS Config_Tenants (
    TenantID            INTEGER PRIMARY KEY AUTOINCREMENT,
    AuthID              INTEGER NOT NULL,
    TenantCode          TEXT    NOT NULL,
    NombreTenant        TEXT    NULL,
    EsActivo            INTEGER NOT NULL DEFAULT 1,
    FechaSincronizacion TEXT    NULL,
    FechaCreacion       TEXT    NOT NULL DEFAULT (datetime('now')),
    UNIQUE (AuthID, TenantCode),
    FOREIGN KEY (AuthID) REFERENCES Config_Authentication(AuthID) ON DELETE CASCADE
);

-- ============================================================================
-- Staging_GenericData
-- ============================================================================
CREATE TABLE IF NOT EXISTS Staging_GenericData (
    StagingID           INTEGER PRIMARY KEY AUTOINCREMENT,
    EndpointID          INTEGER NOT NULL,
    LoteID              INTEGER NOT NULL,
    TenantId            TEXT    NULL,
    TipoNovedad         TEXT    NULL,  -- NUEVO / MODIFICADO (en modo incremental); NULL en modo full
    FechaProcesamiento  TEXT    NOT NULL DEFAULT (datetime('now')),
    Value001 TEXT NULL, Value002 TEXT NULL, Value003 TEXT NULL, Value004 TEXT NULL,
    Value005 TEXT NULL, Value006 TEXT NULL, Value007 TEXT NULL, Value008 TEXT NULL,
    Value009 TEXT NULL, Value010 TEXT NULL, Value011 TEXT NULL, Value012 TEXT NULL,
    Value013 TEXT NULL, Value014 TEXT NULL, Value015 TEXT NULL, Value016 TEXT NULL,
    Value017 TEXT NULL, Value018 TEXT NULL, Value019 TEXT NULL, Value020 TEXT NULL,
    Value021 TEXT NULL, Value022 TEXT NULL, Value023 TEXT NULL, Value024 TEXT NULL,
    Value025 TEXT NULL, Value026 TEXT NULL, Value027 TEXT NULL, Value028 TEXT NULL,
    Value029 TEXT NULL, Value030 TEXT NULL, Value031 TEXT NULL, Value032 TEXT NULL,
    Value033 TEXT NULL, Value034 TEXT NULL, Value035 TEXT NULL, Value036 TEXT NULL,
    Value037 TEXT NULL, Value038 TEXT NULL, Value039 TEXT NULL, Value040 TEXT NULL,
    Value041 TEXT NULL, Value042 TEXT NULL, Value043 TEXT NULL, Value044 TEXT NULL,
    Value045 TEXT NULL, Value046 TEXT NULL, Value047 TEXT NULL, Value048 TEXT NULL,
    Value049 TEXT NULL, Value050 TEXT NULL,
    Value051 TEXT NULL, Value052 TEXT NULL, Value053 TEXT NULL, Value054 TEXT NULL,
    Value055 TEXT NULL, Value056 TEXT NULL, Value057 TEXT NULL, Value058 TEXT NULL,
    Value059 TEXT NULL, Value060 TEXT NULL, Value061 TEXT NULL, Value062 TEXT NULL,
    Value063 TEXT NULL, Value064 TEXT NULL, Value065 TEXT NULL, Value066 TEXT NULL,
    Value067 TEXT NULL, Value068 TEXT NULL, Value069 TEXT NULL, Value070 TEXT NULL,
    Value071 TEXT NULL, Value072 TEXT NULL, Value073 TEXT NULL, Value074 TEXT NULL,
    Value075 TEXT NULL, Value076 TEXT NULL, Value077 TEXT NULL, Value078 TEXT NULL,
    Value079 TEXT NULL, Value080 TEXT NULL, Value081 TEXT NULL, Value082 TEXT NULL,
    Value083 TEXT NULL, Value084 TEXT NULL, Value085 TEXT NULL, Value086 TEXT NULL,
    Value087 TEXT NULL, Value088 TEXT NULL, Value089 TEXT NULL, Value090 TEXT NULL,
    Value091 TEXT NULL, Value092 TEXT NULL, Value093 TEXT NULL, Value094 TEXT NULL,
    Value095 TEXT NULL, Value096 TEXT NULL, Value097 TEXT NULL, Value098 TEXT NULL,
    Value099 TEXT NULL, Value100 TEXT NULL, Value101 TEXT NULL, Value102 TEXT NULL,
    Value103 TEXT NULL, Value104 TEXT NULL, Value105 TEXT NULL, Value106 TEXT NULL,
    Value107 TEXT NULL, Value108 TEXT NULL, Value109 TEXT NULL, Value110 TEXT NULL,
    Value111 TEXT NULL, Value112 TEXT NULL, Value113 TEXT NULL, Value114 TEXT NULL,
    Value115 TEXT NULL, Value116 TEXT NULL, Value117 TEXT NULL, Value118 TEXT NULL,
    Value119 TEXT NULL, Value120 TEXT NULL, Value121 TEXT NULL, Value122 TEXT NULL,
    Value123 TEXT NULL, Value124 TEXT NULL, Value125 TEXT NULL, Value126 TEXT NULL,
    Value127 TEXT NULL, Value128 TEXT NULL, Value129 TEXT NULL, Value130 TEXT NULL,
    Value131 TEXT NULL, Value132 TEXT NULL, Value133 TEXT NULL, Value134 TEXT NULL,
    Value135 TEXT NULL, Value136 TEXT NULL, Value137 TEXT NULL, Value138 TEXT NULL,
    Value139 TEXT NULL, Value140 TEXT NULL, Value141 TEXT NULL, Value142 TEXT NULL,
    Value143 TEXT NULL, Value144 TEXT NULL, Value145 TEXT NULL, Value146 TEXT NULL,
    Value147 TEXT NULL, Value148 TEXT NULL, Value149 TEXT NULL, Value150 TEXT NULL,
    Value151 TEXT NULL, Value152 TEXT NULL, Value153 TEXT NULL, Value154 TEXT NULL,
    Value155 TEXT NULL, Value156 TEXT NULL, Value157 TEXT NULL, Value158 TEXT NULL,
    Value159 TEXT NULL, Value160 TEXT NULL, Value161 TEXT NULL, Value162 TEXT NULL,
    Value163 TEXT NULL, Value164 TEXT NULL, Value165 TEXT NULL, Value166 TEXT NULL,
    Value167 TEXT NULL, Value168 TEXT NULL, Value169 TEXT NULL, Value170 TEXT NULL,
    Value171 TEXT NULL, Value172 TEXT NULL, Value173 TEXT NULL, Value174 TEXT NULL,
    Value175 TEXT NULL, Value176 TEXT NULL, Value177 TEXT NULL, Value178 TEXT NULL,
    Value179 TEXT NULL, Value180 TEXT NULL, Value181 TEXT NULL, Value182 TEXT NULL,
    Value183 TEXT NULL, Value184 TEXT NULL, Value185 TEXT NULL, Value186 TEXT NULL,
    Value187 TEXT NULL, Value188 TEXT NULL, Value189 TEXT NULL, Value190 TEXT NULL,
    Value191 TEXT NULL, Value192 TEXT NULL, Value193 TEXT NULL, Value194 TEXT NULL,
    Value195 TEXT NULL, Value196 TEXT NULL, Value197 TEXT NULL, Value198 TEXT NULL,
    Value199 TEXT NULL, Value200 TEXT NULL
);
CREATE INDEX IF NOT EXISTS IX_Staging_LoteID ON Staging_GenericData(LoteID, EndpointID);

-- ============================================================================
-- Staging_Catalogo
--   Catálogo persistente de datos de referencia por (endpoint, tenant): versión
--   ÚNICA (sin LoteID), actualizada por diferencias, con provenance AUTO/MANUAL y
--   baja lógica (EsVigente=0; nunca hard-delete). Fuera de la purga histórica.
--   Mismo layout Value001..Value200 que Staging_GenericData para reusar
--   Config_FieldMappings (EsClaveNegocio declara ClaveNegocio) y el writer.
--   El ruteo lo decide Config_Endpoints.TablaStagingDestino='Staging_Catalogo'.
-- ============================================================================
CREATE TABLE IF NOT EXISTS Staging_Catalogo (
    CatalogoID          INTEGER PRIMARY KEY AUTOINCREMENT,
    EndpointID          INTEGER NOT NULL,
    TenantId            TEXT    NOT NULL DEFAULT '',   -- '' = catálogo no tenant-scoped (UNIQUE no agrupa NULLs)
    ClaveNegocio        TEXT    NOT NULL,              -- de Config_FieldMappings.EsClaveNegocio
    HashContenido       TEXT    NULL,                  -- delta: SHA-256 de los valores mapeados
    Origen              TEXT    NOT NULL DEFAULT 'AUTO',  -- AUTO (captura) / MANUAL (carga por UI)
    EsVigente           INTEGER NOT NULL DEFAULT 1,    -- baja lógica; el refresh AUTO sólo retira filas AUTO
    UltimoLoteID        INTEGER NULL,                  -- último lote AUTO que tocó la fila; NULL en MANUAL
    ModificadoPor       TEXT    NULL,                  -- auditoría de la carga manual
    FechaPrimera        TEXT    NOT NULL DEFAULT (datetime('now')),
    FechaUltima         TEXT    NOT NULL DEFAULT (datetime('now')),
    Value001 TEXT NULL, Value002 TEXT NULL, Value003 TEXT NULL, Value004 TEXT NULL,
    Value005 TEXT NULL, Value006 TEXT NULL, Value007 TEXT NULL, Value008 TEXT NULL,
    Value009 TEXT NULL, Value010 TEXT NULL, Value011 TEXT NULL, Value012 TEXT NULL,
    Value013 TEXT NULL, Value014 TEXT NULL, Value015 TEXT NULL, Value016 TEXT NULL,
    Value017 TEXT NULL, Value018 TEXT NULL, Value019 TEXT NULL, Value020 TEXT NULL,
    Value021 TEXT NULL, Value022 TEXT NULL, Value023 TEXT NULL, Value024 TEXT NULL,
    Value025 TEXT NULL, Value026 TEXT NULL, Value027 TEXT NULL, Value028 TEXT NULL,
    Value029 TEXT NULL, Value030 TEXT NULL, Value031 TEXT NULL, Value032 TEXT NULL,
    Value033 TEXT NULL, Value034 TEXT NULL, Value035 TEXT NULL, Value036 TEXT NULL,
    Value037 TEXT NULL, Value038 TEXT NULL, Value039 TEXT NULL, Value040 TEXT NULL,
    Value041 TEXT NULL, Value042 TEXT NULL, Value043 TEXT NULL, Value044 TEXT NULL,
    Value045 TEXT NULL, Value046 TEXT NULL, Value047 TEXT NULL, Value048 TEXT NULL,
    Value049 TEXT NULL, Value050 TEXT NULL,
    Value051 TEXT NULL, Value052 TEXT NULL, Value053 TEXT NULL, Value054 TEXT NULL,
    Value055 TEXT NULL, Value056 TEXT NULL, Value057 TEXT NULL, Value058 TEXT NULL,
    Value059 TEXT NULL, Value060 TEXT NULL, Value061 TEXT NULL, Value062 TEXT NULL,
    Value063 TEXT NULL, Value064 TEXT NULL, Value065 TEXT NULL, Value066 TEXT NULL,
    Value067 TEXT NULL, Value068 TEXT NULL, Value069 TEXT NULL, Value070 TEXT NULL,
    Value071 TEXT NULL, Value072 TEXT NULL, Value073 TEXT NULL, Value074 TEXT NULL,
    Value075 TEXT NULL, Value076 TEXT NULL, Value077 TEXT NULL, Value078 TEXT NULL,
    Value079 TEXT NULL, Value080 TEXT NULL, Value081 TEXT NULL, Value082 TEXT NULL,
    Value083 TEXT NULL, Value084 TEXT NULL, Value085 TEXT NULL, Value086 TEXT NULL,
    Value087 TEXT NULL, Value088 TEXT NULL, Value089 TEXT NULL, Value090 TEXT NULL,
    Value091 TEXT NULL, Value092 TEXT NULL, Value093 TEXT NULL, Value094 TEXT NULL,
    Value095 TEXT NULL, Value096 TEXT NULL, Value097 TEXT NULL, Value098 TEXT NULL,
    Value099 TEXT NULL, Value100 TEXT NULL, Value101 TEXT NULL, Value102 TEXT NULL,
    Value103 TEXT NULL, Value104 TEXT NULL, Value105 TEXT NULL, Value106 TEXT NULL,
    Value107 TEXT NULL, Value108 TEXT NULL, Value109 TEXT NULL, Value110 TEXT NULL,
    Value111 TEXT NULL, Value112 TEXT NULL, Value113 TEXT NULL, Value114 TEXT NULL,
    Value115 TEXT NULL, Value116 TEXT NULL, Value117 TEXT NULL, Value118 TEXT NULL,
    Value119 TEXT NULL, Value120 TEXT NULL, Value121 TEXT NULL, Value122 TEXT NULL,
    Value123 TEXT NULL, Value124 TEXT NULL, Value125 TEXT NULL, Value126 TEXT NULL,
    Value127 TEXT NULL, Value128 TEXT NULL, Value129 TEXT NULL, Value130 TEXT NULL,
    Value131 TEXT NULL, Value132 TEXT NULL, Value133 TEXT NULL, Value134 TEXT NULL,
    Value135 TEXT NULL, Value136 TEXT NULL, Value137 TEXT NULL, Value138 TEXT NULL,
    Value139 TEXT NULL, Value140 TEXT NULL, Value141 TEXT NULL, Value142 TEXT NULL,
    Value143 TEXT NULL, Value144 TEXT NULL, Value145 TEXT NULL, Value146 TEXT NULL,
    Value147 TEXT NULL, Value148 TEXT NULL, Value149 TEXT NULL, Value150 TEXT NULL,
    Value151 TEXT NULL, Value152 TEXT NULL, Value153 TEXT NULL, Value154 TEXT NULL,
    Value155 TEXT NULL, Value156 TEXT NULL, Value157 TEXT NULL, Value158 TEXT NULL,
    Value159 TEXT NULL, Value160 TEXT NULL, Value161 TEXT NULL, Value162 TEXT NULL,
    Value163 TEXT NULL, Value164 TEXT NULL, Value165 TEXT NULL, Value166 TEXT NULL,
    Value167 TEXT NULL, Value168 TEXT NULL, Value169 TEXT NULL, Value170 TEXT NULL,
    Value171 TEXT NULL, Value172 TEXT NULL, Value173 TEXT NULL, Value174 TEXT NULL,
    Value175 TEXT NULL, Value176 TEXT NULL, Value177 TEXT NULL, Value178 TEXT NULL,
    Value179 TEXT NULL, Value180 TEXT NULL, Value181 TEXT NULL, Value182 TEXT NULL,
    Value183 TEXT NULL, Value184 TEXT NULL, Value185 TEXT NULL, Value186 TEXT NULL,
    Value187 TEXT NULL, Value188 TEXT NULL, Value189 TEXT NULL, Value190 TEXT NULL,
    Value191 TEXT NULL, Value192 TEXT NULL, Value193 TEXT NULL, Value194 TEXT NULL,
    Value195 TEXT NULL, Value196 TEXT NULL, Value197 TEXT NULL, Value198 TEXT NULL,
    Value199 TEXT NULL, Value200 TEXT NULL,
    UNIQUE (EndpointID, TenantId, ClaveNegocio)
);
CREATE INDEX IF NOT EXISTS IX_Catalogo_Endpoint ON Staging_Catalogo(EndpointID, TenantId, EsVigente);

-- ============================================================================
-- Config_CatalogoDominios
--   Diccionario configurable de dominios de traducción de códigos. Cada dominio
--   agrupa las equivalencias de un concepto de referencia (tipo de documento,
--   estado civil, país, ...). El token xlate:<Codigo>:<campoLogico> de
--   Config_TransformMappings.Transformacion referencia Codigo. Agregar un dominio
--   nuevo es una fila aquí (o en la UI), no código; el motor ramifica sobre datos.
-- ============================================================================
CREATE TABLE IF NOT EXISTS Config_CatalogoDominios (
    DominioID           INTEGER PRIMARY KEY AUTOINCREMENT,
    Codigo              TEXT    NOT NULL UNIQUE,
    Nombre              TEXT    NOT NULL,
    Descripcion         TEXT    NULL
);

-- Semilla del diccionario de dominios (idempotente por Codigo).
INSERT OR IGNORE INTO Config_CatalogoDominios (DominioID, Codigo, Nombre, Descripcion) VALUES
    (1, 'documentType',     'Tipo de documento', 'Traducción del tipo de documento de identidad (idType/idCountry).'),
    (2, 'maritalStatus',    'Estado civil',      'Traducción del estado civil al id del proveedor.'),
    (3, 'addressType',      'Tipo de dirección', 'Traducción del tipo de dirección.'),
    (4, 'relationshipType', 'Tipo de relación',  'Traducción del tipo de relación/contacto.'),
    (5, 'educationType',    'Tipo de estudio',   'Traducción del tipo de estudio/educación.'),
    (6, 'positionType',     'Tipo de puesto',    'Traducción del tipo de puesto/posición.'),
    (7, 'country',          'País',              'Traducción del país (idCountry).');

-- ============================================================================
-- Config_CodigoEquivalencias
--   Crosswalk de traducción de códigos: traduce un CodigoOrigen crudo del origen a
--   un ValorDestino del proveedor (Visma), tenant-scoped (TenantId = tenant destino)
--   y referenciado a Config_CatalogoDominios. Clave de resolución (TenantId,
--   DominioID, CampoLogico, CodigoOrigen): el caso bidimensional (documento) usa DOS
--   filas con distinto CampoLogico (idType/idCountry) desde el mismo CodigoOrigen.
--   Provenance AUTO/MANUAL con baja lógica (EsVigente); el override MANUAL gana.
-- ============================================================================
CREATE TABLE IF NOT EXISTS Config_CodigoEquivalencias (
    EquivalenciaID      INTEGER PRIMARY KEY AUTOINCREMENT,
    TenantId            TEXT    NOT NULL DEFAULT '',   -- tenant DESTINO (conexión Visma); '' = no tenant-scoped
    DominioID           INTEGER NOT NULL,              -- FK lógica a Config_CatalogoDominios
    CampoLogico         TEXT    NOT NULL,              -- campo del destino que alimenta (idType, idCountry)
    CodigoOrigen        TEXT    NOT NULL DEFAULT '',   -- valor crudo del origen ('' = default de clave vacía)
    ValorDestino        TEXT    NOT NULL,              -- valor traducido que se emite al destino
    EndpointIDDestino   INTEGER NULL,                  -- catálogo destino p/ validación referencial (ej. 29/24)
    Origen              TEXT    NOT NULL DEFAULT 'MANUAL',  -- AUTO (deriva del catálogo) / MANUAL (carga por UI)
    EsVigente           INTEGER NOT NULL DEFAULT 1,    -- baja lógica; sólo se resuelven filas vigentes
    ModificadoPor       TEXT    NULL,                  -- auditoría de la carga/edición manual
    FechaCreacion       TEXT    NOT NULL DEFAULT (datetime('now')),
    FechaModificacion   TEXT    NOT NULL DEFAULT (datetime('now')),
    UNIQUE (TenantId, DominioID, CampoLogico, CodigoOrigen)
);
CREATE INDEX IF NOT EXISTS IX_CodigoEquivalencias_Tenant ON Config_CodigoEquivalencias(TenantId, DominioID, EsVigente);

-- Variables de corrida configurables por interfaz (F3).
CREATE TABLE IF NOT EXISTS Config_InterfaceVariables (
    InterfaceVariableID INTEGER PRIMARY KEY AUTOINCREMENT,
    InterfaceID INTEGER NOT NULL,
    Nombre TEXT NOT NULL COLLATE NOCASE,
    EndpointIDOrigen INTEGER NOT NULL,
    CampoOrigen TEXT NOT NULL,
    CampoFiltro TEXT NOT NULL,
    ParametroCorrelacion TEXT NOT NULL,
    TipoDato TEXT NOT NULL DEFAULT 'INTEGER' CHECK (TipoDato IN ('INTEGER','STRING')),
    EndpointIDFallback INTEGER NULL,
    CampoCorrelacionFallback TEXT NULL,
    RutaRespuestaFallback TEXT NULL,
    EsActivo INTEGER NOT NULL DEFAULT 1,
    UNIQUE (InterfaceID, Nombre),
    FOREIGN KEY (InterfaceID) REFERENCES Config_Interfaces(InterfaceID) ON DELETE CASCADE
);

-- ============================================================================
-- Config_TransformMappings
--   Define el payload de salida del paso CONSOLIDATE_TRANSFORM (handler genérico
--   'StagingToJson'). Cada fila es un campo del JSON de salida que toma su valor
--   de un endpoint inbound. La consolidación agrupa por el/los campos marcados
--   EsClaveConsolicacion. RutaDestino permite anidación (ej: 'person.name').
-- ============================================================================
CREATE TABLE IF NOT EXISTS Config_TransformMappings (
    TransformMappingID   INTEGER PRIMARY KEY AUTOINCREMENT,
    InterfaceID          INTEGER NOT NULL,
    CampoDestino         TEXT    NOT NULL,   -- nombre del campo en el JSON de salida
    EndpointIDOrigen     INTEGER NOT NULL DEFAULT 0,  -- de qué endpoint inbound sale el valor (0 si es constante)
    NombreCampoOrigen    TEXT    NOT NULL DEFAULT '',  -- NombreCampoDestino del Config_FieldMappings de ese endpoint ('' si es constante)
    EsObligatorio        INTEGER NOT NULL DEFAULT 0,
    ExigirEquivalencia    INTEGER NOT NULL DEFAULT 0,
    TratamientoVacio      TEXT NOT NULL DEFAULT 'LEGACY',
    EsClaveConsolidacion INTEGER NOT NULL DEFAULT 0,  -- 1 = clave por la que se agrupan los registros
    RutaDestino          TEXT    NULL,       -- ruta anidada en el JSON (ej: 'person.name' o 'documents[].number'); NULL = raíz
    Orden                INTEGER NOT NULL DEFAULT 0,
    EsActivo             INTEGER NOT NULL DEFAULT 1,
    -- Valor literal del campo de salida. Si viene set, la fila NO lee de un campo de origen
    -- (EndpointIDOrigen=0, NombreCampoOrigen=''). P.ej. idType=5, idOrganizationModel=3.
    ValorConstante       TEXT    NULL,
    -- Token de transformación del valor origen. Valores: 'sfdate_mdyyyy_iso' (SF MM/DD/YYYY ->
    -- yyyy-MM-ddTHH:mm:ss), 'trim', 'upper', 'digits', 'digits_dash' (identificador de
    -- documento: conserva los guiones que el CUIL exige y quita los puntos del DNI).
    -- NULL = tal cual.
    Transformacion       TEXT    NULL,
    -- Reconciliación dueña de este mapeo (payload por entidad). NULL = compartido por la
    -- interfaz (retrocompatible con interfaces de una sola reconciliación).
    ReconciliacionID     INTEGER NULL,
    -- Destino dueño de este mapeo: permite que alta y modificación del MISMO dominio
    -- emitan cuerpos distintos (claves de Visma diferentes) desde una sola reconciliación.
    -- NULL = aplica a cualquier destino (retrocompatible).
    EndpointID_Destino   INTEGER NULL,
    FOREIGN KEY (InterfaceID)      REFERENCES Config_Interfaces(InterfaceID),
    FOREIGN KEY (EndpointIDOrigen) REFERENCES Config_Endpoints(EndpointID)
);

-- ============================================================================
-- Config_Reconciliaciones
--   Cabecera de la primitiva de reconciliación: correlaciona un conjunto IZQUIERDA
--   (origen candidato, ya consolidado por Config_TransformMappings) contra un
--   conjunto DERECHA (estado actual del destino, p.ej. Visma ep16). La correlación
--   usa el EntityKey = campo + normalización, tenant-scoped. Reutilizable: el par
--   SAP/Visma es solo el primer consumidor.
-- ============================================================================
CREATE TABLE IF NOT EXISTS Config_Reconciliaciones (
    ReconciliacionID          INTEGER PRIMARY KEY AUTOINCREMENT,
    InterfaceID               INTEGER NOT NULL,
    Nombre                    TEXT    NOT NULL,
    EndpointID_Derecha        INTEGER NOT NULL,          -- conjunto "ya existe" (p.ej. Visma ep16)
    EndpointsIzquierda        TEXT    NULL,              -- CSV EndpointID origen de la IZQUIERDA (p.ej. '8,10,4'); NULL = todo menos la derecha
    CampoClave_Izquierda      TEXT    NOT NULL,          -- NombreCampoDestino que da la clave de correlación (p.ej. 'nationalId')
    Normalizacion_Izquierda   TEXT    NULL,              -- 'digits'|'upper'|'trim'|NULL
    CampoPreferencia_Izquierda TEXT   NULL,              -- desempate entre varias filas del MISMO endpoint en el grupo (p.ej. 'isPrimary')
    ValorPreferencia_Izquierda  TEXT   NULL,             -- valor preferido ('true'); si ninguna matchea, primer row
    CampoClave_Derecha        TEXT    NOT NULL,          -- campo en las filas derechas ('document')
    Normalizacion_Derecha     TEXT    NULL,              -- 'digits'|...
    PoliticaNullClave         TEXT    NOT NULL DEFAULT 'CUARENTENA',  -- C5 (clave nula/vacía en izquierda)
    EsActivo                  INTEGER NOT NULL DEFAULT 1,
    FOREIGN KEY (InterfaceID) REFERENCES Config_Interfaces(InterfaceID)
);

-- ============================================================================
-- Config_ReconciliacionAcciones
--   Matriz de acción: dado el código de clasificación (C1..C7) que produce el
--   transform de reconciliación, qué hace (ENQUEUE a un destino / SKIP /
--   CUARENTENA / NOTOUCH). C1->alta (activo), C3->update (inactivo al inicio).
-- ============================================================================
CREATE TABLE IF NOT EXISTS Config_ReconciliacionAcciones (
    AccionID          INTEGER PRIMARY KEY AUTOINCREMENT,
    ReconciliacionID  INTEGER NOT NULL,
    Codigo            TEXT    NOT NULL,                  -- 'C1'|'C2'|'C3'|'C4'|'C5'|'C7'
    Accion            TEXT    NOT NULL,                  -- 'ENQUEUE'|'SKIP'|'CUARENTENA'|'NOTOUCH'
    EndpointID_Destino INTEGER NULL,                     -- solo ENQUEUE
    EsActivo          INTEGER NOT NULL DEFAULT 1,
    FOREIGN KEY (ReconciliacionID) REFERENCES Config_Reconciliaciones(ReconciliacionID)
);

-- ============================================================================
-- Config_ReconciliacionCampos
--   Pares de campos (izquierda<->derecha) a comparar para distinguir C2 (sin
--   cambio) de C3 (modificado). Sin filas => todo match se clasifica C2 (omitir).
-- ============================================================================
CREATE TABLE IF NOT EXISTS Config_ReconciliacionCampos (
    CampoID           INTEGER PRIMARY KEY AUTOINCREMENT,
    ReconciliacionID  INTEGER NOT NULL,
    CampoIzquierda    TEXT    NOT NULL,                  -- NombreCampoDestino en la entidad izquierda
    Normalizacion     TEXT    NULL,
    CampoDerecha      TEXT    NOT NULL,                  -- campo equivalente en la derecha
    EsActivo          INTEGER NOT NULL DEFAULT 1,
    FOREIGN KEY (ReconciliacionID) REFERENCES Config_Reconciliaciones(ReconciliacionID)
);

-- ============================================================================
-- Staging_RecordState
--   Estado del último registro visto por (endpoint, tenant, clave de negocio).
--   Base de la detección incremental: compara HashContenido para decidir si un
--   registro es NUEVO, MODIFICADO o SIN_CAMBIO entre ejecuciones.
--   TenantId se guarda como '' (no NULL) para que el UNIQUE funcione en SQLite.
-- ============================================================================
CREATE TABLE IF NOT EXISTS Staging_RecordState (
    RecordStateID   INTEGER PRIMARY KEY AUTOINCREMENT,
    EndpointID      INTEGER NOT NULL,
    TenantId        TEXT    NOT NULL DEFAULT '',
    ClaveNegocio    TEXT    NOT NULL,
    HashContenido   TEXT    NOT NULL,
    UltimoLoteID    INTEGER NULL,
    FechaPrimera    TEXT    NOT NULL DEFAULT (datetime('now')),
    FechaUltima     TEXT    NOT NULL DEFAULT (datetime('now')),
    UNIQUE (EndpointID, TenantId, ClaveNegocio)
);

-- ============================================================================
-- Config_InterfaceCheckpoint
--   Watermark por (interfaz, endpoint) del descubrimiento incremental. Guarda el ULTIMO
--   valor observado del campo-checkpoint, en representacion canonica segun su tipo
--   (Config_Endpoints.CheckpointTipo): datetime -> 'yyyy-MM-dd HH:mm:ss' UTC, number ->
--   valor invariante, text -> crudo. El motor lo usa para generar el $filter (campo +
--   operador + literal formateado) y solo lo avanza al MAX efectivamente traido en un
--   lote COMPLETADO. Cold-start (sin fila) = no se aplica filtro (trae todo). Un endpoint
--   compartido por varias interfaces checkpointea por separado.
-- ============================================================================
CREATE TABLE IF NOT EXISTS Config_InterfaceCheckpoint (
    InterfaceID        INTEGER NOT NULL,
    EndpointID         INTEGER NOT NULL,
    UltimoCheckpoint   TEXT    NOT NULL,                 -- valor canonico segun CheckpointTipo
    UltimoLoteID       INTEGER NULL,
    FechaActualizacion TEXT    NOT NULL DEFAULT (datetime('now')),
    PRIMARY KEY (InterfaceID, EndpointID)
);

-- ============================================================================
-- Outbound_PayloadQueue
-- ============================================================================
CREATE TABLE IF NOT EXISTS Outbound_PayloadQueue (
    OutboundID          INTEGER PRIMARY KEY AUTOINCREMENT,
    LoteID              INTEGER NOT NULL,
    InterfaceID         INTEGER NOT NULL,
    EndpointID_Destino  INTEGER NOT NULL,
    PayloadJSON         TEXT    NOT NULL,
    Estado              TEXT    NOT NULL DEFAULT 'PENDIENTE',
    Intentos            INTEGER NOT NULL DEFAULT 0,
    HTTP_StatusCode     INTEGER NULL,
    RespuestaDestino    TEXT    NULL,
    DetalleError        TEXT    NULL,
    FechaCreacion       TEXT    NOT NULL DEFAULT (datetime('now')),
    FechaEnvio          TEXT    NULL,
    MotivoBloqueo       TEXT    NULL,
    FechaBloqueo        TEXT    NULL,
    PathVariables       TEXT    NULL,
    FOREIGN KEY (EndpointID_Destino) REFERENCES Config_Endpoints(EndpointID),
    FOREIGN KEY (InterfaceID)        REFERENCES Config_Interfaces(InterfaceID)
);
CREATE INDEX IF NOT EXISTS IX_Outbound_Estado ON Outbound_PayloadQueue(Estado, FechaCreacion);

-- ============================================================================
-- Log_ExecutionBatches
-- ============================================================================
CREATE TABLE IF NOT EXISTS Log_ExecutionBatches (
    LoteID                      INTEGER PRIMARY KEY AUTOINCREMENT,
    InterfaceID                 INTEGER NULL,
    EndpointID                  INTEGER NULL,
    SistemaOrigen               TEXT    NOT NULL,
    NombreInterface             TEXT    NOT NULL,
    Estado                      TEXT    NOT NULL DEFAULT 'EN_PROCESO',
    FechaInicio                 TEXT    NOT NULL DEFAULT (datetime('now')),
    FechaFin                    TEXT    NULL,
    TiempoTotal_Ms              INTEGER NULL,
    TotalRegistrosProcesados    INTEGER NOT NULL DEFAULT 0,
    -- Desglose de auditoría (agregado del lote)
    RegistrosRecibidos          INTEGER NOT NULL DEFAULT 0,
    RegistrosNuevos             INTEGER NOT NULL DEFAULT 0,
    RegistrosModificados        INTEGER NOT NULL DEFAULT 0,
    RegistrosSinCambios         INTEGER NOT NULL DEFAULT 0,
    RegistrosError              INTEGER NOT NULL DEFAULT 0,
    HostEjecucion               TEXT    NULL,
    UsuarioEjecucion            TEXT    NULL,
    -- Modo de ejecución del lote: 'SIMULACIÓN' cuando el disparo manual pidió dry-run
    -- (no se envían payloads). NULL para corridas programadas y manuales "en firme".
    -- Queda grabado aunque el transform no produzca payloads (único rastro persistente).
    ModoEjecucion               TEXT    NULL,
    MensajeErrorGeneral         TEXT    NULL
);

-- ============================================================================
-- Log_ExecutionSteps
-- ============================================================================
CREATE TABLE IF NOT EXISTS Log_ExecutionSteps (
    StepID              INTEGER PRIMARY KEY AUTOINCREMENT,
    LoteID              INTEGER NOT NULL,
    PasoNumero          INTEGER NOT NULL,
    NombrePaso          TEXT    NOT NULL,
    EstadoPaso          TEXT    NOT NULL DEFAULT 'INICIADO',
    FechaInicio         TEXT    NOT NULL DEFAULT (datetime('now')),
    FechaFin            TEXT    NULL,
    Duracion_Ms         INTEGER NULL,
    RegistrosAfectados  INTEGER NOT NULL DEFAULT 0,
    -- Desglose de auditoría (del paso)
    RegistrosRecibidos  INTEGER NOT NULL DEFAULT 0,
    RegistrosNuevos     INTEGER NOT NULL DEFAULT 0,
    RegistrosModificados INTEGER NOT NULL DEFAULT 0,
    RegistrosSinCambios INTEGER NOT NULL DEFAULT 0,
    -- Embudo del paso (transform/salida): NULL = el tipo de paso no lo reporta
    RegistrosEntrada     INTEGER NULL,
    RegistrosSalida      INTEGER NULL,
    RegistrosDescartados INTEGER NULL,
    BloqueosValidacion   INTEGER NULL,
    HTTP_StatusCode     INTEGER NULL,
    ContextoPayload     TEXT    NULL,
    DetalleError        TEXT    NULL,
    FechaCreacion       TEXT    NOT NULL DEFAULT (datetime('now')),
    FOREIGN KEY (LoteID) REFERENCES Log_ExecutionBatches(LoteID)
);
CREATE INDEX IF NOT EXISTS IX_LogSteps_LoteID ON Log_ExecutionSteps(LoteID, PasoNumero);

-- ============================================================================
-- Log_PaginacionInbound
-- ============================================================================
CREATE TABLE IF NOT EXISTS Log_PaginacionInbound (
    PaginacionID        INTEGER PRIMARY KEY AUTOINCREMENT,
    LoteID              INTEGER NOT NULL,
    EndpointID          INTEGER NOT NULL,
    NumeroPagina        INTEGER NOT NULL,
    TotalPaginas        INTEGER NULL,
    TotalRegistros      INTEGER NULL,
    RegistrosPagina     INTEGER NOT NULL DEFAULT 0,
    -- Desglose de auditoría (de la página)
    RegistrosRecibidos  INTEGER NOT NULL DEFAULT 0,
    RegistrosNuevos     INTEGER NOT NULL DEFAULT 0,
    RegistrosModificados INTEGER NOT NULL DEFAULT 0,
    RegistrosSinCambios INTEGER NOT NULL DEFAULT 0,
    Estado              TEXT    NOT NULL DEFAULT 'EN_PROCESO',
    HTTP_StatusCode     INTEGER NULL,
    DetalleError        TEXT    NULL,
    FechaInicio         TEXT    NULL,
    FechaFin            TEXT    NULL,
    Duracion_Ms         INTEGER NULL,
    FOREIGN KEY (LoteID)      REFERENCES Log_ExecutionBatches(LoteID),
    FOREIGN KEY (EndpointID)  REFERENCES Config_Endpoints(EndpointID)
);
CREATE INDEX IF NOT EXISTS IX_LogPaginacion_LoteID
    ON Log_PaginacionInbound(LoteID, NumeroPagina);

-- ============================================================================
-- Log_ReconciliacionDetalle
-- Ledger por entidad procesada en cada paso Reconcile. El Motor clasifica C1..C7
-- por entidad; esta tabla persiste el "qué / por qué" para el drill-down del
-- Monitor (alta vs modificación vs sin-cambio vs no-tocar vs cuarentena).
-- ============================================================================
CREATE TABLE IF NOT EXISTS Log_ReconciliacionDetalle (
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
    FechaCreacion      TEXT    NOT NULL DEFAULT (datetime('now')),
    FOREIGN KEY (LoteID) REFERENCES Log_ExecutionBatches(LoteID)
);
CREATE INDEX IF NOT EXISTS IX_LogReconDetalle_LoteID
    ON Log_ReconciliacionDetalle(LoteID);

-- Auditoría por ejecución, sin FK al origen para conservar referencias tras la purga.
CREATE TABLE IF NOT EXISTS Log_OutboundDespachos (
    DespachoID INTEGER PRIMARY KEY AUTOINCREMENT,
    LoteID_Ejecucion INTEGER NOT NULL, StepID INTEGER NULL,
    OutboundID INTEGER NOT NULL, LoteID_Origen INTEGER NOT NULL,
    EndpointID_Destino INTEGER NOT NULL, FechaInicio TEXT NOT NULL,
    FechaFin TEXT NULL, Resultado TEXT NOT NULL DEFAULT 'INICIADO',
    HTTP_StatusCode INTEGER NULL, Detalle TEXT NULL
);
CREATE INDEX IF NOT EXISTS IX_Despachos_Lote ON Log_OutboundDespachos(LoteID_Ejecucion, StepID);


-- ============================================================================
-- FASE 1: NUEVAS TABLAS - CAPTURA INTEGRAL EN MOTOR
-- Propósito: Motor captura TODO contexto en el momento, UI solo consulta
-- ============================================================================

-- ============================================================================
-- Log_InboundMetrics: Agregado de performance HTTP inbound por endpoint/lote
-- ============================================================================
CREATE TABLE IF NOT EXISTS Log_InboundMetrics (
    MetricID            INTEGER PRIMARY KEY AUTOINCREMENT,
    LoteID              INTEGER NOT NULL,
    EndpointID          INTEGER NOT NULL,
    -- Agregado de HTTP calls a este endpoint en este lote
    TotalCalls          INTEGER NOT NULL DEFAULT 0,
    TotalDuracion_Ms    INTEGER NOT NULL DEFAULT 0,
    Duracion_Min_Ms     INTEGER NULL,
    Duracion_Max_Ms     INTEGER NULL,
    Duracion_Promedio_Ms INTEGER NULL,
    -- Contadores de respuesta
    HTTP_200_Count      INTEGER NOT NULL DEFAULT 0,
    HTTP_404_Count      INTEGER NOT NULL DEFAULT 0,
    HTTP_401_Count      INTEGER NOT NULL DEFAULT 0,
    HTTP_429_Count      INTEGER NOT NULL DEFAULT 0,
    HTTP_5xx_Count      INTEGER NOT NULL DEFAULT 0,
    -- Resultado final
    Estado              TEXT NOT NULL DEFAULT 'OK',
    Intentos_Total      INTEGER NOT NULL DEFAULT 0,
    Reintentos_Exitosos INTEGER NOT NULL DEFAULT 0,
    -- Cuando se escribió
    FechaInsercion      TEXT NOT NULL DEFAULT (datetime('now')),
    UNIQUE (LoteID, EndpointID),
    FOREIGN KEY (LoteID) REFERENCES Log_ExecutionBatches(LoteID),
    FOREIGN KEY (EndpointID) REFERENCES Config_Endpoints(EndpointID)
);
CREATE INDEX IF NOT EXISTS IX_InboundMetrics_Lote ON Log_InboundMetrics(LoteID);

-- ============================================================================
-- Log_OutboundMetrics: Agregado de performance HTTP outbound por endpoint/lote
-- ============================================================================
CREATE TABLE IF NOT EXISTS Log_OutboundMetrics (
    MetricID            INTEGER PRIMARY KEY AUTOINCREMENT,
    LoteID              INTEGER NOT NULL,
    EndpointID_Destino  INTEGER NOT NULL,
    -- Agregado
    TotalPayloads       INTEGER NOT NULL DEFAULT 0,
    Payloads_ENVIADOS   INTEGER NOT NULL DEFAULT 0,
    Payloads_REINTENTO  INTEGER NOT NULL DEFAULT 0,
    Payloads_ERROR      INTEGER NOT NULL DEFAULT 0,
    Payloads_SIMULADO   INTEGER NOT NULL DEFAULT 0,
    Payloads_CANCELADO  INTEGER NOT NULL DEFAULT 0,
    -- Performance
    TotalDuracion_Ms    INTEGER NOT NULL DEFAULT 0,
    Duracion_Promedio_Ms INTEGER NULL,
    -- Respuestas HTTP
    HTTP_200_Count      INTEGER NOT NULL DEFAULT 0,
    HTTP_201_Count      INTEGER NOT NULL DEFAULT 0,
    HTTP_400_Count      INTEGER NOT NULL DEFAULT 0,
    HTTP_409_Count      INTEGER NOT NULL DEFAULT 0,
    HTTP_5xx_Count      INTEGER NOT NULL DEFAULT 0,
    -- Resultado final
    Estado              TEXT NOT NULL DEFAULT 'OK',
    FechaInsercion      TEXT NOT NULL DEFAULT (datetime('now')),
    UNIQUE (LoteID, EndpointID_Destino),
    FOREIGN KEY (LoteID) REFERENCES Log_ExecutionBatches(LoteID),
    FOREIGN KEY (EndpointID_Destino) REFERENCES Config_Endpoints(EndpointID)
);
CREATE INDEX IF NOT EXISTS IX_OutboundMetrics_Lote ON Log_OutboundMetrics(LoteID);

-- ============================================================================
-- Log_ReconciliacionResumen: Agregado de clasificaciones C1-C7 por lote
-- ============================================================================
CREATE TABLE IF NOT EXISTS Log_ReconciliacionResumen (
    ResumenID           INTEGER PRIMARY KEY AUTOINCREMENT,
    LoteID              INTEGER NOT NULL,
    ReconciliacionID    INTEGER NOT NULL,
    -- Contadores por clasificación
    C1_Nuevo            INTEGER NOT NULL DEFAULT 0,
    C2_SinCambio        INTEGER NOT NULL DEFAULT 0,
    C3_Modificado       INTEGER NOT NULL DEFAULT 0,
    C4_Especial         INTEGER NOT NULL DEFAULT 0,
    C5_Especial         INTEGER NOT NULL DEFAULT 0,
    C6_Especial         INTEGER NOT NULL DEFAULT 0,
    C7_Especial         INTEGER NOT NULL DEFAULT 0,
    -- Acciones
    Total_ENQUEUE       INTEGER NOT NULL DEFAULT 0,
    Total_SKIP          INTEGER NOT NULL DEFAULT 0,
    Total_CUARENTENA    INTEGER NOT NULL DEFAULT 0,
    Total_NOTOUCH       INTEGER NOT NULL DEFAULT 0,
    -- Metadatos
    Duracion_Reconcile_Ms INTEGER NULL,
    FechaInsercion      TEXT NOT NULL DEFAULT (datetime('now')),
    UNIQUE (LoteID, ReconciliacionID),
    FOREIGN KEY (LoteID) REFERENCES Log_ExecutionBatches(LoteID)
);
CREATE INDEX IF NOT EXISTS IX_ReconciliacionResumen_Lote ON Log_ReconciliacionResumen(LoteID);

-- ============================================================================
-- Log_ParametrosConsumidos: Rastro de parámetros dinámicos consumidos
-- ============================================================================
CREATE TABLE IF NOT EXISTS Log_ParametrosConsumidos (
    ParametroID         INTEGER PRIMARY KEY AUTOINCREMENT,
    LoteID              INTEGER NOT NULL,
    ParamNombre         TEXT NOT NULL,
    ParamValor          TEXT NOT NULL,
    FechaConsumo        TEXT NOT NULL DEFAULT (datetime('now')),
    FOREIGN KEY (LoteID) REFERENCES Log_ExecutionBatches(LoteID)
);
CREATE INDEX IF NOT EXISTS IX_ParametrosConsumidos_Lote ON Log_ParametrosConsumidos(LoteID);

-- ============================================================================
-- Log_CheckpointAplicado: Rastro de watermark usado en cada inbound incremental
-- ============================================================================
CREATE TABLE IF NOT EXISTS Log_CheckpointAplicado (
    CheckpointLogID     INTEGER PRIMARY KEY AUTOINCREMENT,
    LoteID              INTEGER NOT NULL,
    EndpointID          INTEGER NOT NULL,
    CheckpointCampo     TEXT NOT NULL,
    ValorAplicado       TEXT NOT NULL,
    Operador            TEXT NOT NULL DEFAULT 'ge',
    FechaAplicacion     TEXT NOT NULL DEFAULT (datetime('now')),
    FOREIGN KEY (LoteID) REFERENCES Log_ExecutionBatches(LoteID),
    FOREIGN KEY (EndpointID) REFERENCES Config_Endpoints(EndpointID)
);
CREATE INDEX IF NOT EXISTS IX_CheckpointAplicado_Lote ON Log_CheckpointAplicado(LoteID);

-- ============================================================================
-- Log_RechazoDetalle: Por qué falló una validación (motivo específico)
-- ============================================================================
CREATE TABLE IF NOT EXISTS Log_RechazoDetalle (
    RechazoID           INTEGER PRIMARY KEY AUTOINCREMENT,
    LoteID              INTEGER NOT NULL,
    PasoNumero          INTEGER NOT NULL,
    CodigoRechazo       TEXT NOT NULL,
    Motivo              TEXT NOT NULL,
    EntidadAfectada     TEXT NULL,
    DatosContext        TEXT NULL,
    FechaRechazo        TEXT NOT NULL DEFAULT (datetime('now')),
    FOREIGN KEY (LoteID) REFERENCES Log_ExecutionBatches(LoteID)
);
CREATE INDEX IF NOT EXISTS IX_RechazoDetalle_Lote ON Log_RechazoDetalle(LoteID);

-- ============================================================================
-- Log_ErrorDiagnostico: TABLA CENTRAL - Captura integral de errores con atajo interactivo
-- ============================================================================
CREATE TABLE IF NOT EXISTS Log_ErrorDiagnostico (
    ErrorDiagnosticoID      INTEGER PRIMARY KEY AUTOINCREMENT,
    
    -- Contexto de ejecución
    LoteID                  INTEGER NOT NULL,
    InterfaceID             INTEGER NOT NULL,
    EndpointID_Origen       INTEGER NULL,
    ClaveNegocio            TEXT NULL,
    
    -- Clasificación del error
    TipoError               TEXT NOT NULL,
    EstadoError             TEXT NOT NULL DEFAULT 'NO_RESUELTA',
    
    -- Detalles del error
    DetalleError            TEXT NULL,
    StackTrace              TEXT NULL,
    HTTP_StatusCode         INTEGER NULL,
    
    -- Datos capturados
    StagingData_JSON        TEXT NULL,
    CamposFaltantes_JSON    TEXT NULL,
    
    -- Acción recomendada
    AccionRecomendada       TEXT NULL,
    
    -- Atajo interactivo para resolver (Fase 2)
    RutaAtajo               TEXT NULL,
    TipoAtajo               TEXT NULL,
    ContextoAtajo_JSON      TEXT NULL,
    EstadoAtajo             TEXT NULL,
    
    -- Información del paso
    NombrePaso              TEXT NULL,
    Paso_OrdenEjecucion     REAL NULL,
    
    -- Timestamps
    FechaError              TEXT NOT NULL DEFAULT (datetime('now')),
    FechaResolucion         TEXT NULL,
    
    FOREIGN KEY (LoteID) REFERENCES Log_ExecutionBatches(LoteID),
    FOREIGN KEY (InterfaceID) REFERENCES Config_Interfaces(InterfaceID)
);
CREATE INDEX IF NOT EXISTS IX_ErrorDiagnostico_Lote ON Log_ErrorDiagnostico(LoteID);
CREATE INDEX IF NOT EXISTS IX_ErrorDiagnostico_Estado ON Log_ErrorDiagnostico(EstadoError, FechaError);
CREATE INDEX IF NOT EXISTS IX_ErrorDiagnostico_Interfaz ON Log_ErrorDiagnostico(InterfaceID, FechaError DESC);

-- ============================================================================
-- Config_AuditoriaConfiguracion: Rastro de cambios a tablas Config_*
-- ============================================================================
CREATE TABLE IF NOT EXISTS Config_AuditoriaConfiguracion (
    AuditoriaID         INTEGER PRIMARY KEY AUTOINCREMENT,
    TablaAfectada       TEXT NOT NULL,
    Operacion           TEXT NOT NULL,
    Registro_ID         TEXT NOT NULL,
    CamposAnteriores    TEXT NULL,
    CamposNuevos        TEXT NULL,
    UsuarioModificacion TEXT NULL,
    FechaModificacion   TEXT NOT NULL DEFAULT (datetime('now')),
    UNIQUE (TablaAfectada, Registro_ID, FechaModificacion)
);
CREATE INDEX IF NOT EXISTS IX_AuditoriaConfiguracion_Tabla ON Config_AuditoriaConfiguracion(TablaAfectada);
CREATE INDEX IF NOT EXISTS IX_AuditoriaConfiguracion_Fecha ON Config_AuditoriaConfiguracion(FechaModificacion DESC);

-- ============================================================================
-- Ampliación de Log_ExecutionSteps: Agregar columnas de contexto
-- ============================================================================
-- Nota: Estas columnas se crean aquí para esquemas nuevos. 
-- Para esquemas existentes, aplicar ALTER TABLE en migration script.
-- Por ahora se crean nuevas tablas sin modificar existentes (compatibilidad).

-- ============================================================================
-- Indexación adicional para optimizar queries diagnóstico
-- ============================================================================
CREATE INDEX IF NOT EXISTS IX_ErrorDiagnostico_Interfaz ON Log_ErrorDiagnostico(Interfaz, FechaError DESC);
CREATE INDEX IF NOT EXISTS IX_ErrorDiagnostico_TipoError ON Log_ErrorDiagnostico(ErrorTipo, EstadoError);

-- Fin de nuevas tablas Fase 1
