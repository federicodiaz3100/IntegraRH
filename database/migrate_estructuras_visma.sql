-- =====================================================================
-- IF_ESTRUCTURAS (SSFF -> Visma): clonado de IF_LEGAJO (InterfaceID 16) y alta de los
-- pasos de estructuras. SQLite. Idempotente: si IF_ESTRUCTURAS ya existe, no cambia
-- nada (salvo la reconstruccion del CHECK de Config_InterfaceVariables, que da el mismo
-- resultado en cada ejecucion).
--
-- No modifica IF_LEGAJO ni sus endpoints. Los pasos copiados se insertan con
-- ModoIncremental=0, asi el estado de hash (Staging_RecordState) de IF16 queda aislado.
--
-- Precondiciones (si alguna falla, no se inserta nada en IF_ESTRUCTURAS):
--   - IF_LEGAJO es InterfaceID 16 con 24 pasos, todos con ModoIncremental=0.
--   - Existen las autenticaciones 4 (SSFF BASIC) y 6 (Visma).
--
-- Ejecucion: sqlite3.exe <base> ".read database/migrate_estructuras_visma.sql"
-- =====================================================================
BEGIN IMMEDIATE;

-- Tablas de configuracion de estructuras (mismas definiciones que SqliteRepository).
CREATE TABLE IF NOT EXISTS Config_EstructurasEndpoints (
    TenantId    TEXT    NOT NULL,
    Rol         TEXT    NOT NULL CHECK (Rol IN ('EMPLEADO','HISTORIAL')),
    EndpointID  INTEGER NOT NULL REFERENCES Config_Endpoints(EndpointID),
    PRIMARY KEY (TenantId, Rol)
);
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
CREATE UNIQUE INDEX IF NOT EXISTS UX_EstrDominio_Tipo
    ON Config_EstructurasDominio (TenantId, IdTypeStructure)
    WHERE IdTypeStructure IS NOT NULL;
CREATE TABLE IF NOT EXISTS Config_EstructurasOperacion (
    TenantId          TEXT    NOT NULL,
    Operacion         TEXT    NOT NULL CHECK (Operacion IN ('ALTA','MODIFICACION')),
    IdReasonType      INTEGER NOT NULL CHECK (IdReasonType > 0),
    Reason            TEXT    NOT NULL CHECK (length(trim(Reason)) BETWEEN 1 AND 100),
    FechaFinAbierta   TEXT    NOT NULL,
    PRIMARY KEY (TenantId, Operacion)
);

-- Config_InterfaceVariables: el CHECK de TipoDato debe admitir FECHA. SQLite no cambia un
-- CHECK con ALTER, asi que la tabla se reconstruye conservando los InterfaceVariableID.
DROP TABLE IF EXISTS Config_InterfaceVariables_new;
CREATE TABLE Config_InterfaceVariables_new (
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
INSERT INTO Config_InterfaceVariables_new (InterfaceVariableID, InterfaceID, Nombre, EndpointIDOrigen,
    CampoOrigen, CampoFiltro, ParametroCorrelacion, TipoDato, EndpointIDFallback,
    CampoCorrelacionFallback, RutaRespuestaFallback, EsActivo)
SELECT InterfaceVariableID, InterfaceID, Nombre, EndpointIDOrigen,
    CampoOrigen, CampoFiltro, ParametroCorrelacion, TipoDato, EndpointIDFallback,
    CampoCorrelacionFallback, RutaRespuestaFallback, EsActivo
FROM Config_InterfaceVariables;
DROP TABLE Config_InterfaceVariables;
ALTER TABLE Config_InterfaceVariables_new RENAME TO Config_InterfaceVariables;

-- ---------------------------------------------------------------------
-- Control: ids temporales. 'go' = 1 solo si IF_ESTRUCTURAS no existe y IF16 cumple las
-- precondiciones. Todas las inserciones condicionan por 'go'.
-- ---------------------------------------------------------------------
CREATE TEMP TABLE IF NOT EXISTS ids (k TEXT PRIMARY KEY, v INTEGER);
DELETE FROM ids;
INSERT INTO ids (k, v) VALUES ('go', CASE WHEN
    NOT EXISTS (SELECT 1 FROM Config_Interfaces WHERE NombreInterface = 'IF_ESTRUCTURAS')
    AND (SELECT COUNT(*) FROM Config_Interfaces WHERE InterfaceID = 16 AND NombreInterface = 'IF_LEGAJO') = 1
    AND (SELECT COUNT(*) FROM Config_InterfaceSteps WHERE InterfaceID = 16) = 24
    AND (SELECT COUNT(*) FROM Config_InterfaceSteps WHERE InterfaceID = 16 AND ModoIncremental <> 0) = 0
    AND (SELECT COUNT(*) FROM Config_Authentication WHERE AuthID IN (4, 6)) = 2
    THEN 1 ELSE 0 END);

-- ---------------------------------------------------------------------
-- 1. Interfaz (EsActivo=0; sin programacion ni lease copiados).
-- ---------------------------------------------------------------------
INSERT INTO Config_Interfaces (NombreInterface, Descripcion, TipoUnidadTiempo, IntervaloTiempo,
    HoraInicio, HoraFinPermitida, EsActivo, TipoInterfaceID)
SELECT 'IF_ESTRUCTURAS', 'Estructuras SSFF a Visma (alta y modificacion por dominio)',
    TipoUnidadTiempo, IntervaloTiempo, HoraInicio, HoraFinPermitida, 0, TipoInterfaceID
FROM Config_Interfaces WHERE InterfaceID = 16 AND (SELECT v FROM ids WHERE k = 'go') = 1;
INSERT INTO ids (k, v) SELECT 'iface', last_insert_rowid() WHERE (SELECT v FROM ids WHERE k = 'go') = 1;

-- ---------------------------------------------------------------------
-- 2. Reconciliaciones 3 a 6 clonadas, y la 7 nueva (estructuras).
-- ---------------------------------------------------------------------
INSERT INTO Config_Reconciliaciones (InterfaceID, Nombre, EndpointID_Derecha, CampoClave_Izquierda,
    Normalizacion_Izquierda, CampoPreferencia_Izquierda, ValorPreferencia_Izquierda, CampoClave_Derecha,
    Normalizacion_Derecha, PoliticaNullClave, EsActivo, EndpointsIzquierda)
SELECT (SELECT v FROM ids WHERE k = 'iface'), Nombre, EndpointID_Derecha, CampoClave_Izquierda,
    Normalizacion_Izquierda, CampoPreferencia_Izquierda, ValorPreferencia_Izquierda, CampoClave_Derecha,
    Normalizacion_Derecha, PoliticaNullClave, EsActivo, EndpointsIzquierda
FROM Config_Reconciliaciones WHERE ReconciliacionID = 3 AND (SELECT v FROM ids WHERE k = 'go') = 1;
INSERT INTO ids (k, v) SELECT 'rec3', last_insert_rowid() WHERE (SELECT v FROM ids WHERE k = 'go') = 1;

INSERT INTO Config_Reconciliaciones (InterfaceID, Nombre, EndpointID_Derecha, CampoClave_Izquierda,
    Normalizacion_Izquierda, CampoPreferencia_Izquierda, ValorPreferencia_Izquierda, CampoClave_Derecha,
    Normalizacion_Derecha, PoliticaNullClave, EsActivo, EndpointsIzquierda)
SELECT (SELECT v FROM ids WHERE k = 'iface'), Nombre, EndpointID_Derecha, CampoClave_Izquierda,
    Normalizacion_Izquierda, CampoPreferencia_Izquierda, ValorPreferencia_Izquierda, CampoClave_Derecha,
    Normalizacion_Derecha, PoliticaNullClave, EsActivo, EndpointsIzquierda
FROM Config_Reconciliaciones WHERE ReconciliacionID = 4 AND (SELECT v FROM ids WHERE k = 'go') = 1;
INSERT INTO ids (k, v) SELECT 'rec4', last_insert_rowid() WHERE (SELECT v FROM ids WHERE k = 'go') = 1;

INSERT INTO Config_Reconciliaciones (InterfaceID, Nombre, EndpointID_Derecha, CampoClave_Izquierda,
    Normalizacion_Izquierda, CampoPreferencia_Izquierda, ValorPreferencia_Izquierda, CampoClave_Derecha,
    Normalizacion_Derecha, PoliticaNullClave, EsActivo, EndpointsIzquierda)
SELECT (SELECT v FROM ids WHERE k = 'iface'), Nombre, EndpointID_Derecha, CampoClave_Izquierda,
    Normalizacion_Izquierda, CampoPreferencia_Izquierda, ValorPreferencia_Izquierda, CampoClave_Derecha,
    Normalizacion_Derecha, PoliticaNullClave, EsActivo, EndpointsIzquierda
FROM Config_Reconciliaciones WHERE ReconciliacionID = 5 AND (SELECT v FROM ids WHERE k = 'go') = 1;
INSERT INTO ids (k, v) SELECT 'rec5', last_insert_rowid() WHERE (SELECT v FROM ids WHERE k = 'go') = 1;

INSERT INTO Config_Reconciliaciones (InterfaceID, Nombre, EndpointID_Derecha, CampoClave_Izquierda,
    Normalizacion_Izquierda, CampoPreferencia_Izquierda, ValorPreferencia_Izquierda, CampoClave_Derecha,
    Normalizacion_Derecha, PoliticaNullClave, EsActivo, EndpointsIzquierda)
SELECT (SELECT v FROM ids WHERE k = 'iface'), Nombre, EndpointID_Derecha, CampoClave_Izquierda,
    Normalizacion_Izquierda, CampoPreferencia_Izquierda, ValorPreferencia_Izquierda, CampoClave_Derecha,
    Normalizacion_Derecha, PoliticaNullClave, EsActivo, EndpointsIzquierda
FROM Config_Reconciliaciones WHERE ReconciliacionID = 6 AND (SELECT v FROM ids WHERE k = 'go') = 1;
INSERT INTO ids (k, v) SELECT 'rec6', last_insert_rowid() WHERE (SELECT v FROM ids WHERE k = 'go') = 1;

-- Campos y acciones de 3 a 6, con el ReconciliacionID nuevo.
INSERT INTO Config_ReconciliacionCampos (ReconciliacionID, CampoIzquierda, CampoDerecha, EsActivo, Normalizacion)
SELECT (SELECT v FROM ids WHERE k = 'rec' || c.ReconciliacionID), c.CampoIzquierda, c.CampoDerecha, c.EsActivo, c.Normalizacion
FROM Config_ReconciliacionCampos c WHERE c.ReconciliacionID IN (3, 4, 5, 6) AND (SELECT v FROM ids WHERE k = 'go') = 1;
INSERT INTO Config_ReconciliacionAcciones (ReconciliacionID, Codigo, Accion, EndpointID_Destino, EsActivo)
SELECT (SELECT v FROM ids WHERE k = 'rec' || a.ReconciliacionID), a.Codigo, a.Accion, a.EndpointID_Destino, a.EsActivo
FROM Config_ReconciliacionAcciones a WHERE a.ReconciliacionID IN (3, 4, 5, 6) AND (SELECT v FROM ids WHERE k = 'go') = 1;

-- ---------------------------------------------------------------------
-- 3. Endpoints nuevos. Cada uno copia las columnas de su base y luego se corrige lo propio.
-- ---------------------------------------------------------------------
-- 3.1 EP_EMPJOB (base 12, SSFF BASIC). Filtro por userId y fecha abierta; picklists por ID.
INSERT INTO Config_Endpoints (SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP,
    TablaStagingDestino, TipoBody, BodyTemplate, PreRequestScript, PostRequestScript, TenantCode,
    SoportaPaginacion, TipoPaginacion, JSONPath_PaginaActual, JSONPath_TotalPaginas, JSONPath_TotalRegistros,
    JSONPath_EsUltimaPagina, JSONPath_CursorSiguiente, NombreParamPagina, NombreParamTamano, TamanoPagina,
    JSONPath_NodosDatos, PaginaInicial, EsActivo, CheckpointHabilitado, CheckpointCampo, CheckpointTipo,
    CheckpointOperador, SinApi, Tratar404ComoFallida)
SELECT SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP,
    TablaStagingDestino, TipoBody, BodyTemplate, PreRequestScript, PostRequestScript, TenantCode,
    SoportaPaginacion, TipoPaginacion, JSONPath_PaginaActual, JSONPath_TotalPaginas, JSONPath_TotalRegistros,
    JSONPath_EsUltimaPagina, JSONPath_CursorSiguiente, NombreParamPagina, NombreParamTamano, TamanoPagina,
    JSONPath_NodosDatos, PaginaInicial, EsActivo, CheckpointHabilitado, CheckpointCampo, CheckpointTipo,
    CheckpointOperador, SinApi, Tratar404ComoFallida
FROM Config_Endpoints WHERE EndpointID = 12 AND (SELECT v FROM ids WHERE k = 'go') = 1;
INSERT INTO ids (k, v) SELECT 'ep_EMPJOB', last_insert_rowid() WHERE (SELECT v FROM ids WHERE k = 'go') = 1;
UPDATE Config_Endpoints SET NombreEndpoint = 'SSFF EmpJob vigente por userId (IF_ESTRUCTURAS)',
    RutaEndpoint = '/odata/v2/EmpJob?$filter=userId%20eq%20%27{{param:empleado}}%27%20and%20endDate%20eq%20datetime%279999-12-31T00%3A00%3A00%27&$inlinecount=allpages',
    SoportaPaginacion = 1, JSONPath_NodosDatos = '$.d.results', JSONPath_TotalRegistros = '$.d.__count',
    Tratar404ComoFallida = 1, TipoBody = 'NONE'
WHERE EndpointID = (SELECT v FROM ids WHERE k = 'ep_EMPJOB');

-- 3.2 Picklists por ID (base 12, sin paginacion). Contrato y situacion: 404 es fatal.
INSERT INTO Config_Endpoints (SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP,
    TablaStagingDestino, TipoBody, BodyTemplate, PreRequestScript, PostRequestScript, TenantCode,
    SoportaPaginacion, TipoPaginacion, JSONPath_PaginaActual, JSONPath_TotalPaginas, JSONPath_TotalRegistros,
    JSONPath_EsUltimaPagina, JSONPath_CursorSiguiente, NombreParamPagina, NombreParamTamano, TamanoPagina,
    JSONPath_NodosDatos, PaginaInicial, EsActivo, CheckpointHabilitado, CheckpointCampo, CheckpointTipo,
    CheckpointOperador, SinApi, Tratar404ComoFallida)
SELECT SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP,
    TablaStagingDestino, TipoBody, BodyTemplate, PreRequestScript, PostRequestScript, TenantCode,
    SoportaPaginacion, TipoPaginacion, JSONPath_PaginaActual, JSONPath_TotalPaginas, JSONPath_TotalRegistros,
    JSONPath_EsUltimaPagina, JSONPath_CursorSiguiente, NombreParamPagina, NombreParamTamano, TamanoPagina,
    JSONPath_NodosDatos, PaginaInicial, EsActivo, CheckpointHabilitado, CheckpointCampo, CheckpointTipo,
    CheckpointOperador, SinApi, Tratar404ComoFallida
FROM Config_Endpoints WHERE EndpointID = 12 AND (SELECT v FROM ids WHERE k = 'go') = 1;
INSERT INTO ids (k, v) SELECT 'ep_PICK_CONTRATO', last_insert_rowid() WHERE (SELECT v FROM ids WHERE k = 'go') = 1;
UPDATE Config_Endpoints SET NombreEndpoint = 'SSFF Picklist contrato (IF_ESTRUCTURAS)',
    RutaEndpoint = '/odata/v2/PicklistOption({{var:pickContrato}}L)?$select=externalCode',
    SoportaPaginacion = 0, JSONPath_NodosDatos = '$.d', JSONPath_TotalRegistros = NULL,
    Tratar404ComoFallida = 1, TipoBody = 'NONE'
WHERE EndpointID = (SELECT v FROM ids WHERE k = 'ep_PICK_CONTRATO');

INSERT INTO Config_Endpoints (SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP,
    TablaStagingDestino, TipoBody, BodyTemplate, PreRequestScript, PostRequestScript, TenantCode,
    SoportaPaginacion, TipoPaginacion, JSONPath_PaginaActual, JSONPath_TotalPaginas, JSONPath_TotalRegistros,
    JSONPath_EsUltimaPagina, JSONPath_CursorSiguiente, NombreParamPagina, NombreParamTamano, TamanoPagina,
    JSONPath_NodosDatos, PaginaInicial, EsActivo, CheckpointHabilitado, CheckpointCampo, CheckpointTipo,
    CheckpointOperador, SinApi, Tratar404ComoFallida)
SELECT SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP,
    TablaStagingDestino, TipoBody, BodyTemplate, PreRequestScript, PostRequestScript, TenantCode,
    SoportaPaginacion, TipoPaginacion, JSONPath_PaginaActual, JSONPath_TotalPaginas, JSONPath_TotalRegistros,
    JSONPath_EsUltimaPagina, JSONPath_CursorSiguiente, NombreParamPagina, NombreParamTamano, TamanoPagina,
    JSONPath_NodosDatos, PaginaInicial, EsActivo, CheckpointHabilitado, CheckpointCampo, CheckpointTipo,
    CheckpointOperador, SinApi, Tratar404ComoFallida
FROM Config_Endpoints WHERE EndpointID = 12 AND (SELECT v FROM ids WHERE k = 'go') = 1;
INSERT INTO ids (k, v) SELECT 'ep_PICK_SITUACION', last_insert_rowid() WHERE (SELECT v FROM ids WHERE k = 'go') = 1;
UPDATE Config_Endpoints SET NombreEndpoint = 'SSFF Picklist situacion de revista (IF_ESTRUCTURAS)',
    RutaEndpoint = '/odata/v2/PicklistOption({{var:pickSituacion}}L)?$select=externalCode',
    SoportaPaginacion = 0, JSONPath_NodosDatos = '$.d', JSONPath_TotalRegistros = NULL,
    Tratar404ComoFallida = 1, TipoBody = 'NONE'
WHERE EndpointID = (SELECT v FROM ids WHERE k = 'ep_PICK_SITUACION');

-- Area de personal: informativo; un 404 no es fatal.
INSERT INTO Config_Endpoints (SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP,
    TablaStagingDestino, TipoBody, BodyTemplate, PreRequestScript, PostRequestScript, TenantCode,
    SoportaPaginacion, TipoPaginacion, JSONPath_PaginaActual, JSONPath_TotalPaginas, JSONPath_TotalRegistros,
    JSONPath_EsUltimaPagina, JSONPath_CursorSiguiente, NombreParamPagina, NombreParamTamano, TamanoPagina,
    JSONPath_NodosDatos, PaginaInicial, EsActivo, CheckpointHabilitado, CheckpointCampo, CheckpointTipo,
    CheckpointOperador, SinApi, Tratar404ComoFallida)
SELECT SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP,
    TablaStagingDestino, TipoBody, BodyTemplate, PreRequestScript, PostRequestScript, TenantCode,
    SoportaPaginacion, TipoPaginacion, JSONPath_PaginaActual, JSONPath_TotalPaginas, JSONPath_TotalRegistros,
    JSONPath_EsUltimaPagina, JSONPath_CursorSiguiente, NombreParamPagina, NombreParamTamano, TamanoPagina,
    JSONPath_NodosDatos, PaginaInicial, EsActivo, CheckpointHabilitado, CheckpointCampo, CheckpointTipo,
    CheckpointOperador, SinApi, Tratar404ComoFallida
FROM Config_Endpoints WHERE EndpointID = 12 AND (SELECT v FROM ids WHERE k = 'go') = 1;
INSERT INTO ids (k, v) SELECT 'ep_PICK_AREAPERSONAL', last_insert_rowid() WHERE (SELECT v FROM ids WHERE k = 'go') = 1;
UPDATE Config_Endpoints SET NombreEndpoint = 'SSFF Picklist area de personal (IF_ESTRUCTURAS)',
    RutaEndpoint = '/odata/v2/PicklistOption({{var:pickAreaPersonal}}L)?$select=externalCode',
    SoportaPaginacion = 0, JSONPath_NodosDatos = '$.d', JSONPath_TotalRegistros = NULL,
    Tratar404ComoFallida = 0, TipoBody = 'NONE'
WHERE EndpointID = (SELECT v FROM ids WHERE k = 'ep_PICK_AREAPERSONAL');

-- 3.3 EP_HIST (base 53, Visma AuthID 6, GET). Respuesta con raiz arreglo.
INSERT INTO Config_Endpoints (SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP,
    TablaStagingDestino, TipoBody, BodyTemplate, PreRequestScript, PostRequestScript, TenantCode,
    SoportaPaginacion, TipoPaginacion, JSONPath_PaginaActual, JSONPath_TotalPaginas, JSONPath_TotalRegistros,
    JSONPath_EsUltimaPagina, JSONPath_CursorSiguiente, NombreParamPagina, NombreParamTamano, TamanoPagina,
    JSONPath_NodosDatos, PaginaInicial, EsActivo, CheckpointHabilitado, CheckpointCampo, CheckpointTipo,
    CheckpointOperador, SinApi, Tratar404ComoFallida)
SELECT SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP,
    TablaStagingDestino, TipoBody, BodyTemplate, PreRequestScript, PostRequestScript, TenantCode,
    SoportaPaginacion, TipoPaginacion, JSONPath_PaginaActual, JSONPath_TotalPaginas, JSONPath_TotalRegistros,
    JSONPath_EsUltimaPagina, JSONPath_CursorSiguiente, NombreParamPagina, NombreParamTamano, TamanoPagina,
    JSONPath_NodosDatos, PaginaInicial, EsActivo, CheckpointHabilitado, CheckpointCampo, CheckpointTipo,
    CheckpointOperador, SinApi, Tratar404ComoFallida
FROM Config_Endpoints WHERE EndpointID = 53 AND (SELECT v FROM ids WHERE k = 'go') = 1;
INSERT INTO ids (k, v) SELECT 'ep_HIST', last_insert_rowid() WHERE (SELECT v FROM ids WHERE k = 'go') = 1;
UPDATE Config_Endpoints SET NombreEndpoint = 'Visma historial de estructuras por empleado (IF_ESTRUCTURAS)',
    URL_Base = 'https://apim.vismalatam.com/organization',
    RutaEndpoint = '/api/employee-attributes/GetEmployeeAttributesHistory/{{var:idEmployee}}?date={{var:fechaInicio}}',
    MetodoHTTP = 'GET', TipoBody = 'NONE', BodyTemplate = NULL,
    SoportaPaginacion = 0, JSONPath_NodosDatos = '$', JSONPath_TotalRegistros = NULL,
    Tratar404ComoFallida = 0
WHERE EndpointID = (SELECT v FROM ids WHERE k = 'ep_HIST');

-- 3.4 Escrituras Visma (base 21, AuthID 6). El POST no lleva id; el PUT si (ver plan, punto 6).
INSERT INTO Config_Endpoints (SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP,
    TablaStagingDestino, TipoBody, BodyTemplate, PreRequestScript, PostRequestScript, TenantCode,
    SoportaPaginacion, TipoPaginacion, JSONPath_PaginaActual, JSONPath_TotalPaginas, JSONPath_TotalRegistros,
    JSONPath_EsUltimaPagina, JSONPath_CursorSiguiente, NombreParamPagina, NombreParamTamano, TamanoPagina,
    JSONPath_NodosDatos, PaginaInicial, EsActivo, CheckpointHabilitado, CheckpointCampo, CheckpointTipo,
    CheckpointOperador, SinApi, Tratar404ComoFallida)
SELECT SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP,
    TablaStagingDestino, TipoBody, BodyTemplate, PreRequestScript, PostRequestScript, TenantCode,
    SoportaPaginacion, TipoPaginacion, JSONPath_PaginaActual, JSONPath_TotalPaginas, JSONPath_TotalRegistros,
    JSONPath_EsUltimaPagina, JSONPath_CursorSiguiente, NombreParamPagina, NombreParamTamano, TamanoPagina,
    JSONPath_NodosDatos, PaginaInicial, EsActivo, CheckpointHabilitado, CheckpointCampo, CheckpointTipo,
    CheckpointOperador, SinApi, Tratar404ComoFallida
FROM Config_Endpoints WHERE EndpointID = 21 AND (SELECT v FROM ids WHERE k = 'go') = 1;
INSERT INTO ids (k, v) SELECT 'ep_EA_POST', last_insert_rowid() WHERE (SELECT v FROM ids WHERE k = 'go') = 1;
UPDATE Config_Endpoints SET NombreEndpoint = 'Visma alta de estructura (IF_ESTRUCTURAS)',
    URL_Base = 'https://apim.vismalatam.com/organization', RutaEndpoint = '/api/employee-attributes',
    MetodoHTTP = 'POST', AuthID = 6, Tratar404ComoFallida = 0
WHERE EndpointID = (SELECT v FROM ids WHERE k = 'ep_EA_POST');

INSERT INTO Config_Endpoints (SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP,
    TablaStagingDestino, TipoBody, BodyTemplate, PreRequestScript, PostRequestScript, TenantCode,
    SoportaPaginacion, TipoPaginacion, JSONPath_PaginaActual, JSONPath_TotalPaginas, JSONPath_TotalRegistros,
    JSONPath_EsUltimaPagina, JSONPath_CursorSiguiente, NombreParamPagina, NombreParamTamano, TamanoPagina,
    JSONPath_NodosDatos, PaginaInicial, EsActivo, CheckpointHabilitado, CheckpointCampo, CheckpointTipo,
    CheckpointOperador, SinApi, Tratar404ComoFallida)
SELECT SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP,
    TablaStagingDestino, TipoBody, BodyTemplate, PreRequestScript, PostRequestScript, TenantCode,
    SoportaPaginacion, TipoPaginacion, JSONPath_PaginaActual, JSONPath_TotalPaginas, JSONPath_TotalRegistros,
    JSONPath_EsUltimaPagina, JSONPath_CursorSiguiente, NombreParamPagina, NombreParamTamano, TamanoPagina,
    JSONPath_NodosDatos, PaginaInicial, EsActivo, CheckpointHabilitado, CheckpointCampo, CheckpointTipo,
    CheckpointOperador, SinApi, Tratar404ComoFallida
FROM Config_Endpoints WHERE EndpointID = 21 AND (SELECT v FROM ids WHERE k = 'go') = 1;
INSERT INTO ids (k, v) SELECT 'ep_EA_PUT', last_insert_rowid() WHERE (SELECT v FROM ids WHERE k = 'go') = 1;
UPDATE Config_Endpoints SET NombreEndpoint = 'Visma modificacion de estructura (IF_ESTRUCTURAS)',
    URL_Base = 'https://apim.vismalatam.com/organization', RutaEndpoint = '/api/employee-attributes',
    MetodoHTTP = 'PUT', AuthID = 6, Tratar404ComoFallida = 0
WHERE EndpointID = (SELECT v FROM ids WHERE k = 'ep_EA_PUT');

-- ---------------------------------------------------------------------
-- 4. Mappings de los endpoints nuevos (60 en total: 52 + 3 + 5).
-- ---------------------------------------------------------------------
-- EP_EMPJOB: los 50 de endpoint 12 y dos nuevos (location y contractType).
INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo, EsClaveNegocio)
SELECT (SELECT v FROM ids WHERE k = 'ep_EMPJOB'), JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo, EsClaveNegocio
FROM Config_FieldMappings WHERE EndpointID = 12 AND (SELECT v FROM ids WHERE k = 'go') = 1;
INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo, EsClaveNegocio)
SELECT (SELECT v FROM ids WHERE k = 'ep_EMPJOB'), '$.contractType', 'Value051', 'TEXT', 'contractType', 1, 0
WHERE (SELECT v FROM ids WHERE k = 'go') = 1;
INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo, EsClaveNegocio)
SELECT (SELECT v FROM ids WHERE k = 'ep_EMPJOB'), '$.location', 'Value052', 'TEXT', 'location', 1, 0
WHERE (SELECT v FROM ids WHERE k = 'go') = 1;

-- Picklists: un mapping cada uno (externalCode en Value001).
INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo, EsClaveNegocio)
SELECT (SELECT v FROM ids WHERE k = 'ep_PICK_CONTRATO'), '$.externalCode', 'Value001', 'TEXT', 'externalCode', 1, 0
WHERE (SELECT v FROM ids WHERE k = 'go') = 1;
INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo, EsClaveNegocio)
SELECT (SELECT v FROM ids WHERE k = 'ep_PICK_SITUACION'), '$.externalCode', 'Value001', 'TEXT', 'externalCode', 1, 0
WHERE (SELECT v FROM ids WHERE k = 'go') = 1;
INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo, EsClaveNegocio)
SELECT (SELECT v FROM ids WHERE k = 'ep_PICK_AREAPERSONAL'), '$.externalCode', 'Value001', 'TEXT', 'externalCode', 1, 0
WHERE (SELECT v FROM ids WHERE k = 'go') = 1;

-- EP_HIST: id, idTypeStructure, idStructure, startDate, endDate.
INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo, EsClaveNegocio)
SELECT (SELECT v FROM ids WHERE k = 'ep_HIST'), m.JSON_Path, m.ColumnaStaging, 'TEXT', m.NombreCampoDestino, 1, 0
FROM (SELECT '$.id' AS JSON_Path, 'Value001' AS ColumnaStaging, 'id' AS NombreCampoDestino
      UNION ALL SELECT '$.idTypeStructure', 'Value002', 'idTypeStructure'
      UNION ALL SELECT '$.idStructure', 'Value003', 'idStructure'
      UNION ALL SELECT '$.startDate', 'Value004', 'startDate'
      UNION ALL SELECT '$.endDate', 'Value005', 'endDate') m
WHERE (SELECT v FROM ids WHERE k = 'go') = 1;

-- ---------------------------------------------------------------------
-- 5. Transform mappings de IF16 (84) con ReconciliacionID remapeado.
-- ---------------------------------------------------------------------
INSERT INTO Config_TransformMappings (InterfaceID, CampoDestino, EndpointIDOrigen, NombreCampoOrigen,
    EsClaveConsolidacion, RutaDestino, Orden, EsActivo, ValorConstante, Transformacion, ReconciliacionID,
    EndpointID_Destino, EsObligatorio, ExigirEquivalencia, TratamientoVacio)
SELECT (SELECT v FROM ids WHERE k = 'iface'), m.CampoDestino, m.EndpointIDOrigen, m.NombreCampoOrigen,
    m.EsClaveConsolidacion, m.RutaDestino, m.Orden, m.EsActivo, m.ValorConstante, m.Transformacion,
    (SELECT v FROM ids WHERE k = 'rec' || m.ReconciliacionID), m.EndpointID_Destino, m.EsObligatorio,
    m.ExigirEquivalencia, m.TratamientoVacio
FROM Config_TransformMappings m WHERE m.InterfaceID = 16 AND (SELECT v FROM ids WHERE k = 'go') = 1;

-- ---------------------------------------------------------------------
-- 6. Acciones de la reconciliacion 7 (estructuras): C1 POST, C3 PUT, C2 SKIP, C4 NOTOUCH, C7 CUARENTENA.
-- ---------------------------------------------------------------------
INSERT INTO Config_Reconciliaciones (InterfaceID, Nombre, EndpointID_Derecha, CampoClave_Izquierda,
    Normalizacion_Izquierda, CampoPreferencia_Izquierda, ValorPreferencia_Izquierda, CampoClave_Derecha,
    Normalizacion_Derecha, PoliticaNullClave, EsActivo, EndpointsIzquierda)
SELECT (SELECT v FROM ids WHERE k = 'iface'), 'ESTRUCTURAS Visma', (SELECT v FROM ids WHERE k = 'ep_HIST'),
    'idTypeStructure;startDate', NULL, NULL, NULL, 'idTypeStructure;startDate', NULL, 'CUARENTENA', 1,
    (SELECT CAST(v AS TEXT) FROM ids WHERE k = 'ep_EMPJOB')
WHERE (SELECT v FROM ids WHERE k = 'go') = 1;
INSERT INTO ids (k, v) SELECT 'rec7', last_insert_rowid() WHERE (SELECT v FROM ids WHERE k = 'go') = 1;

INSERT INTO Config_ReconciliacionAcciones (ReconciliacionID, Codigo, Accion, EndpointID_Destino, EsActivo)
SELECT (SELECT v FROM ids WHERE k = 'rec7'), a.Codigo, a.Accion, a.Destino, 1
FROM (SELECT 'C1' AS Codigo, 'ENQUEUE' AS Accion, (SELECT v FROM ids WHERE k = 'ep_EA_POST') AS Destino
      UNION ALL SELECT 'C3', 'ENQUEUE', (SELECT v FROM ids WHERE k = 'ep_EA_PUT')
      UNION ALL SELECT 'C2', 'SKIP', NULL
      UNION ALL SELECT 'C4', 'NOTOUCH', NULL
      UNION ALL SELECT 'C7', 'CUARENTENA', NULL) a
WHERE (SELECT v FROM ids WHERE k = 'go') = 1;

-- ---------------------------------------------------------------------
-- 7. Variables: 3 de IF16 clonadas y 5 nuevas (FECHA para inicio y fin).
-- ---------------------------------------------------------------------
INSERT INTO Config_InterfaceVariables (InterfaceID, Nombre, EndpointIDOrigen, CampoOrigen, CampoFiltro,
    ParametroCorrelacion, TipoDato, EndpointIDFallback, CampoCorrelacionFallback, RutaRespuestaFallback, EsActivo)
SELECT (SELECT v FROM ids WHERE k = 'iface'), Nombre, EndpointIDOrigen, CampoOrigen, CampoFiltro,
    ParametroCorrelacion, TipoDato, EndpointIDFallback, CampoCorrelacionFallback, RutaRespuestaFallback, EsActivo
FROM Config_InterfaceVariables WHERE InterfaceID = 16 AND (SELECT v FROM ids WHERE k = 'go') = 1;

INSERT INTO Config_InterfaceVariables (InterfaceID, Nombre, EndpointIDOrigen, CampoOrigen, CampoFiltro,
    ParametroCorrelacion, TipoDato, EndpointIDFallback, CampoCorrelacionFallback, RutaRespuestaFallback, EsActivo)
SELECT (SELECT v FROM ids WHERE k = 'iface'), v.Nombre, (SELECT v FROM ids WHERE k = 'ep_EMPJOB'), v.CampoOrigen,
    'userId', 'empleado', v.TipoDato, NULL, NULL, NULL, 1
FROM (SELECT 'pickContrato' AS Nombre, 'contractType' AS CampoOrigen, 'STRING' AS TipoDato
      UNION ALL SELECT 'pickSituacion', 'emplStatus', 'STRING'
      UNION ALL SELECT 'pickAreaPersonal', 'employmentType', 'STRING'
      UNION ALL SELECT 'fechaInicio', 'startDate', 'FECHA'
      UNION ALL SELECT 'fechaFin', 'endDate', 'FECHA') v
WHERE (SELECT v FROM ids WHERE k = 'go') = 1;

-- ---------------------------------------------------------------------
-- 8. Pasos: 23 de IF16 (sin el 9) con ModoIncremental=0, y 8 nuevos (25 a 32).
-- ---------------------------------------------------------------------
INSERT INTO Config_InterfaceSteps (InterfaceID, OrdenPaso, TipoPaso, EndpointID_Inbound, EndpointID_Outbound,
    TransformHandler, EsActivo, TenantId, ModoIncremental, BodyTemplate, Filtro, ReconciliacionID,
    RequiereReconciliacionID, TenantHeaderNombre)
SELECT (SELECT v FROM ids WHERE k = 'iface'), s.OrdenPaso, s.TipoPaso, s.EndpointID_Inbound, s.EndpointID_Outbound,
    s.TransformHandler, s.EsActivo, s.TenantId, 0, s.BodyTemplate, s.Filtro,
    (SELECT v FROM ids WHERE k = 'rec' || s.ReconciliacionID),
    (SELECT v FROM ids WHERE k = 'rec' || s.RequiereReconciliacionID), s.TenantHeaderNombre
FROM Config_InterfaceSteps s WHERE s.InterfaceID = 16 AND s.OrdenPaso <> 9 AND (SELECT v FROM ids WHERE k = 'go') = 1;

INSERT INTO Config_InterfaceSteps (InterfaceID, OrdenPaso, TipoPaso, EndpointID_Inbound, EndpointID_Outbound,
    TransformHandler, EsActivo, TenantId, ModoIncremental, BodyTemplate, Filtro, ReconciliacionID,
    RequiereReconciliacionID, TenantHeaderNombre)
SELECT (SELECT v FROM ids WHERE k = 'iface'), n.OrdenPaso, n.TipoPaso, n.EpIn, n.EpOut, n.Handler, 1, n.TenantId, 0,
    NULL, NULL, n.Rec, n.Req, n.Header
FROM (
    SELECT 25 AS OrdenPaso, 'INBOUND_API' AS TipoPaso, (SELECT v FROM ids WHERE k = 'ep_EMPJOB') AS EpIn, NULL AS EpOut,
        NULL AS Handler, NULL AS TenantId, NULL AS Rec, NULL AS Req, NULL AS Header
    UNION ALL SELECT 26, 'INBOUND_API', (SELECT v FROM ids WHERE k = 'ep_PICK_CONTRATO'), NULL, NULL, NULL, NULL, NULL, NULL
    UNION ALL SELECT 27, 'INBOUND_API', (SELECT v FROM ids WHERE k = 'ep_PICK_SITUACION'), NULL, NULL, NULL, NULL, NULL, NULL
    UNION ALL SELECT 28, 'INBOUND_API', (SELECT v FROM ids WHERE k = 'ep_PICK_AREAPERSONAL'), NULL, NULL, NULL, NULL, NULL, NULL
    UNION ALL SELECT 29, 'INBOUND_API', (SELECT v FROM ids WHERE k = 'ep_HIST'), NULL, NULL, '3710', NULL, NULL, 'X-Tenant-Id'
    UNION ALL SELECT 30, 'CONSOLIDATE_TRANSFORM', NULL, NULL, 'EstructurasVisma', '3710', NULL, NULL, NULL
    UNION ALL SELECT 31, 'OUTBOUND_API', NULL, (SELECT v FROM ids WHERE k = 'ep_EA_POST'), NULL, '3710', NULL, NULL, 'X-Tenant-Id'
    UNION ALL SELECT 32, 'OUTBOUND_API', NULL, (SELECT v FROM ids WHERE k = 'ep_EA_PUT'), NULL, '3710', NULL, NULL, 'X-Tenant-Id'
) n
WHERE (SELECT v FROM ids WHERE k = 'go') = 1;
-- Los pasos 25 a 28 no llevan tenant. Los rec/req de 30 se resuelven aca (no son endpoints).
UPDATE Config_InterfaceSteps SET ReconciliacionID = (SELECT v FROM ids WHERE k = 'rec7'),
    RequiereReconciliacionID = (SELECT v FROM ids WHERE k = 'rec3')
WHERE InterfaceID = (SELECT v FROM ids WHERE k = 'iface') AND OrdenPaso = 30
  AND (SELECT v FROM ids WHERE k = 'go') = 1;

-- ---------------------------------------------------------------------
-- 9. Configuracion de estructuras del tenant 3710.
-- ---------------------------------------------------------------------
INSERT INTO Config_EstructurasEndpoints (TenantId, Rol, EndpointID)
SELECT '3710', 'EMPLEADO', (SELECT v FROM ids WHERE k = 'ep_EMPJOB') WHERE (SELECT v FROM ids WHERE k = 'go') = 1
UNION ALL SELECT '3710', 'HISTORIAL', (SELECT v FROM ids WHERE k = 'ep_HIST') WHERE (SELECT v FROM ids WHERE k = 'go') = 1;

INSERT INTO Config_EstructurasDominio (TenantId, Rol, Codigo, DominioID, IdTypeStructure, EndpointIDOrigen, CampoOrigen, EsActivo)
SELECT '3710', d.Rol, d.Codigo, d.DominioID, d.IdType, (SELECT v FROM ids WHERE k = d.Ep), d.Campo, 1
FROM (SELECT 'DOMINIO' AS Rol, 'empresa' AS Codigo, 9 AS DominioID, 10 AS IdType, 'ep_EMPJOB' AS Ep, 'company' AS Campo
      UNION ALL SELECT 'DOMINIO', 'sucursal', 10, 1, 'ep_EMPJOB', 'location'
      UNION ALL SELECT 'DOMINIO', 'puesto', 11, 4, 'ep_EMPJOB', 'position'
      UNION ALL SELECT 'DOMINIO', 'situacionRevista', 12, 30, 'ep_PICK_SITUACION', 'externalCode'
      UNION ALL SELECT 'DOMINIO', 'contrato', 13, 18, 'ep_PICK_CONTRATO', 'externalCode'
      UNION ALL SELECT 'DOMINIO', 'regimenHorario', 14, 21, 'ep_EMPJOB', 'workscheduleCode'
      UNION ALL SELECT 'DOMINIO', 'area', 15, 6, 'ep_EMPJOB', 'department'
      UNION ALL SELECT 'DOMINIO', 'centroCosto', 16, 5, 'ep_EMPJOB', 'costCenter'
      UNION ALL SELECT 'PENDIENTE', 'areaPersonal', NULL, NULL, 'ep_PICK_AREAPERSONAL', 'externalCode'
      UNION ALL SELECT 'FECHA_INICIO', 'inicio', NULL, NULL, 'ep_EMPJOB', 'startDate'
      UNION ALL SELECT 'FECHA_FIN', 'fin', NULL, NULL, 'ep_EMPJOB', 'endDate') d
WHERE (SELECT v FROM ids WHERE k = 'go') = 1;

INSERT INTO Config_EstructurasOperacion (TenantId, Operacion, IdReasonType, Reason, FechaFinAbierta)
SELECT '3710', 'ALTA', 2, 'Agregado IntegraRH', '9999-12-31' WHERE (SELECT v FROM ids WHERE k = 'go') = 1
UNION ALL SELECT '3710', 'MODIFICACION', 3, 'Modificado IntegraRH', '9999-12-31' WHERE (SELECT v FROM ids WHERE k = 'go') = 1;

-- ---------------------------------------------------------------------
-- 10. Verificacion (conteos esperados: 31 pasos, 5 reconciliaciones, 84 transform mappings
-- de IF16 mas las filas de la interfaz nueva, 8 variables, 7 endpoints, 60 mappings nuevos,
-- 2 endpoints de rol, 11 dominios, 2 operaciones).
-- ---------------------------------------------------------------------
SELECT 'VERIF_go', v FROM ids WHERE k = 'go';
SELECT 'VERIF_pasos', COUNT(*) FROM Config_InterfaceSteps WHERE InterfaceID = (SELECT v FROM ids WHERE k = 'iface');
SELECT 'VERIF_reconciliaciones', COUNT(*) FROM Config_Reconciliaciones WHERE InterfaceID = (SELECT v FROM ids WHERE k = 'iface');
SELECT 'VERIF_transform', COUNT(*) FROM Config_TransformMappings WHERE InterfaceID = (SELECT v FROM ids WHERE k = 'iface');
SELECT 'VERIF_variables', COUNT(*) FROM Config_InterfaceVariables WHERE InterfaceID = (SELECT v FROM ids WHERE k = 'iface');
SELECT 'VERIF_endpoints_nuevos', COUNT(*) FROM ids WHERE k LIKE 'ep_%';
SELECT 'VERIF_mappings_nuevos', COUNT(*) FROM Config_FieldMappings WHERE EndpointID IN (SELECT v FROM ids WHERE k LIKE 'ep_%');
SELECT 'VERIF_roles', COUNT(*) FROM Config_EstructurasEndpoints WHERE TenantId = '3710';
SELECT 'VERIF_dominios', COUNT(*) FROM Config_EstructurasDominio WHERE TenantId = '3710';
SELECT 'VERIF_operaciones', COUNT(*) FROM Config_EstructurasOperacion WHERE TenantId = '3710';
SELECT 'VERIF_IF16_pasos', COUNT(*) FROM Config_InterfaceSteps WHERE InterfaceID = 16;
SELECT 'VERIF_IF16_rec', COUNT(*) FROM Config_Reconciliaciones WHERE InterfaceID = 16;
SELECT 'VERIF_IF16_transform', COUNT(*) FROM Config_TransformMappings WHERE InterfaceID = 16;
SELECT 'VERIF_IF16_variables', COUNT(*) FROM Config_InterfaceVariables WHERE InterfaceID = 16;

COMMIT;
