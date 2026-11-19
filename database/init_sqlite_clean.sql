PRAGMA journal_mode = WAL;
PRAGMA foreign_keys = OFF;

CREATE TABLE IF NOT EXISTS Schema_Version (
    VersionID INTEGER PRIMARY KEY AUTOINCREMENT,
    Version TEXT NOT NULL,
    Descripcion TEXT NULL,
    FechaAplicacion TEXT NOT NULL DEFAULT (datetime('now'))
);

CREATE TABLE IF NOT EXISTS Config_Authentication (
    AuthID INTEGER PRIMARY KEY AUTOINCREMENT,
    SistemaOrigen TEXT NOT NULL UNIQUE,
    TipoAuth TEXT NOT NULL,
    AuthURL TEXT NULL,
    MetodoHTTP TEXT NOT NULL DEFAULT 'POST',
    ApiKey TEXT NULL,
    ApiSecret TEXT NULL,
    Username TEXT NULL,
    Password TEXT NULL,
    CompanyId TEXT NULL,
    ClientId TEXT NULL,
    OAuthGrantType TEXT NULL,
    JSON_Path_Token TEXT NULL,
    TokenActual TEXT NULL,
    FechaExpiracionToken TEXT NULL,
    EsActivo INTEGER NOT NULL DEFAULT 1,
    FechaCreacion TEXT NOT NULL DEFAULT (datetime('now')),
    FechaActualizacion TEXT NULL
);

CREATE TABLE IF NOT EXISTS Config_AuthParams (
    AuthParamID INTEGER PRIMARY KEY AUTOINCREMENT,
    AuthID INTEGER NOT NULL,
    ParamNombre TEXT NOT NULL,
    ParamValor TEXT NULL,
    EsSensible INTEGER NOT NULL DEFAULT 0,
    EsActivo INTEGER NOT NULL DEFAULT 1,
    FechaCreacion TEXT NOT NULL DEFAULT (datetime('now')),
    FechaActualizacion TEXT NULL,
    UNIQUE (AuthID, ParamNombre),
    FOREIGN KEY (AuthID) REFERENCES Config_Authentication(AuthID) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS Config_Endpoints (
    EndpointID INTEGER PRIMARY KEY AUTOINCREMENT,
    SistemaOrigen TEXT NOT NULL,
    AuthID INTEGER NULL,
    NombreEndpoint TEXT NOT NULL,
    URL_Base TEXT NOT NULL,
    RutaEndpoint TEXT NOT NULL,
    MetodoHTTP TEXT NOT NULL DEFAULT 'GET',
    TablaStagingDestino TEXT NOT NULL DEFAULT 'Staging_GenericData',
    TipoBody TEXT NOT NULL DEFAULT 'NONE',
    BodyTemplate TEXT NULL,
    PreRequestScript TEXT NULL,
    PostRequestScript TEXT NULL,
    TenantCode TEXT NULL,
    SoportaPaginacion INTEGER NOT NULL DEFAULT 0,
    TipoPaginacion TEXT NULL,
    JSONPath_PaginaActual TEXT NULL,
    JSONPath_TotalPaginas TEXT NULL,
    JSONPath_TotalRegistros TEXT NULL,
    JSONPath_EsUltimaPagina TEXT NULL,
    JSONPath_CursorSiguiente TEXT NULL,
    NombreParamPagina TEXT NULL,
    NombreParamTamano TEXT NULL,
    TamanoPagina INTEGER NULL,
    JSONPath_NodosDatos TEXT NULL DEFAULT '$.data',
    PaginaInicial INTEGER NOT NULL DEFAULT 1,
    EsActivo INTEGER NOT NULL DEFAULT 1,
    FechaCreacion TEXT NOT NULL DEFAULT (datetime('now')),
    FOREIGN KEY (AuthID) REFERENCES Config_Authentication(AuthID)
);

CREATE TABLE IF NOT EXISTS Config_EndpointHeaders (
    HeaderID INTEGER PRIMARY KEY AUTOINCREMENT,
    EndpointID INTEGER NOT NULL,
    HeaderNombre TEXT NOT NULL,
    HeaderValor TEXT NOT NULL,
    EsDinamico INTEGER NOT NULL DEFAULT 0,
    EsActivo INTEGER NOT NULL DEFAULT 1,
    UNIQUE (EndpointID, HeaderNombre),
    FOREIGN KEY (EndpointID) REFERENCES Config_Endpoints(EndpointID) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS Config_EndpointParams (
    ParamID INTEGER PRIMARY KEY AUTOINCREMENT,
    EndpointID INTEGER NOT NULL,
    NombreParametro TEXT NOT NULL,
    ValorParametro TEXT NOT NULL,
    EsDinamico INTEGER NOT NULL DEFAULT 0,
    EsActivo INTEGER NOT NULL DEFAULT 1,
    FOREIGN KEY (EndpointID) REFERENCES Config_Endpoints(EndpointID)
);

CREATE TABLE IF NOT EXISTS Config_FieldMappings (
    MappingID INTEGER PRIMARY KEY AUTOINCREMENT,
    EndpointID INTEGER NOT NULL,
    JSON_Path TEXT NOT NULL,
    ColumnaStaging TEXT NOT NULL,
    TipoDato TEXT NOT NULL DEFAULT 'TEXT',
    NombreCampoDestino TEXT NOT NULL,
    EsClaveNegocio INTEGER NOT NULL DEFAULT 0,
    EsActivo INTEGER NOT NULL DEFAULT 1,
    FOREIGN KEY (EndpointID) REFERENCES Config_Endpoints(EndpointID)
);

CREATE TABLE IF NOT EXISTS Config_Interfaces (
    InterfaceID INTEGER PRIMARY KEY AUTOINCREMENT,
    NombreInterface TEXT NOT NULL UNIQUE,
    Descripcion TEXT NULL,
    TipoUnidadTiempo TEXT NOT NULL DEFAULT 'MINUTOS',
    IntervaloTiempo INTEGER NOT NULL DEFAULT 60,
    HoraInicio TEXT NULL DEFAULT '00:00:00',
    HoraFinPermitida TEXT NULL DEFAULT '23:59:59',
    UltimaEjecucion TEXT NULL,
    ProximaEjecucion TEXT NULL,
    EsActivo INTEGER NOT NULL DEFAULT 1,
    FechaCreacion TEXT NOT NULL DEFAULT (datetime('now'))
);

CREATE TABLE IF NOT EXISTS Config_InterfaceSteps (
    StepID INTEGER PRIMARY KEY AUTOINCREMENT,
    InterfaceID INTEGER NOT NULL,
    OrdenPaso INTEGER NOT NULL,
    TipoPaso TEXT NOT NULL,
    EndpointID_Inbound INTEGER NULL,
    EndpointID_Outbound INTEGER NULL,
    TransformHandler TEXT NULL,
    TenantId TEXT NULL,
    ModoIncremental INTEGER NOT NULL DEFAULT 0,
    EsActivo INTEGER NOT NULL DEFAULT 1,
    UNIQUE (InterfaceID, OrdenPaso),
    FOREIGN KEY (InterfaceID) REFERENCES Config_Interfaces(InterfaceID),
    FOREIGN KEY (EndpointID_Inbound) REFERENCES Config_Endpoints(EndpointID),
    FOREIGN KEY (EndpointID_Outbound) REFERENCES Config_Endpoints(EndpointID)
);

CREATE TABLE IF NOT EXISTS Config_Tenants (
    TenantID INTEGER PRIMARY KEY AUTOINCREMENT,
    AuthID INTEGER NOT NULL,
    TenantCode TEXT NOT NULL,
    NombreTenant TEXT NULL,
    EsActivo INTEGER NOT NULL DEFAULT 1,
    FechaSincronizacion TEXT NULL,
    FechaCreacion TEXT NOT NULL DEFAULT (datetime('now')),
    UNIQUE (AuthID, TenantCode),
    FOREIGN KEY (AuthID) REFERENCES Config_Authentication(AuthID) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS Staging_GenericData (
    StagingID INTEGER PRIMARY KEY AUTOINCREMENT,
    EndpointID INTEGER NOT NULL,
    LoteID INTEGER NOT NULL,
    TenantId TEXT NULL,
    TipoNovedad TEXT NULL,
    FechaProcesamiento TEXT NOT NULL DEFAULT (datetime('now')),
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

CREATE TABLE IF NOT EXISTS Config_TransformMappings (
    TransformMappingID INTEGER PRIMARY KEY AUTOINCREMENT,
    InterfaceID INTEGER NOT NULL,
    CampoDestino TEXT NOT NULL,
    EndpointIDOrigen INTEGER NOT NULL,
    NombreCampoOrigen TEXT NOT NULL,
    EsClaveConsolidacion INTEGER NOT NULL DEFAULT 0,
    RutaDestino TEXT NULL,
    Orden INTEGER NOT NULL DEFAULT 0,
    EsActivo INTEGER NOT NULL DEFAULT 1,
    FOREIGN KEY (InterfaceID) REFERENCES Config_Interfaces(InterfaceID),
    FOREIGN KEY (EndpointIDOrigen) REFERENCES Config_Endpoints(EndpointID)
);

CREATE TABLE IF NOT EXISTS Staging_RecordState (
    RecordStateID INTEGER PRIMARY KEY AUTOINCREMENT,
    EndpointID INTEGER NOT NULL,
    TenantId TEXT NULL,
    ClaveNegocio TEXT NOT NULL,
    HashContenido TEXT NOT NULL,
    UltimoLoteID INTEGER NULL,
    FechaPrimera TEXT NOT NULL DEFAULT (datetime('now')),
    FechaUltima TEXT NOT NULL DEFAULT (datetime('now')),
    UNIQUE (EndpointID, TenantId, ClaveNegocio)
);

CREATE TABLE IF NOT EXISTS Outbound_PayloadQueue (
    OutboundID INTEGER PRIMARY KEY AUTOINCREMENT,
    LoteID INTEGER NOT NULL,
    InterfaceID INTEGER NOT NULL,
    EndpointID_Destino INTEGER NOT NULL,
    PayloadJSON TEXT NOT NULL,
    Estado TEXT NOT NULL DEFAULT 'PENDIENTE',
    Intentos INTEGER NOT NULL DEFAULT 0,
    HTTP_StatusCode INTEGER NULL,
    RespuestaDestino TEXT NULL,
    DetalleError TEXT NULL,
    FechaCreacion TEXT NOT NULL DEFAULT (datetime('now')),
    FechaEnvio TEXT NULL
);

CREATE TABLE IF NOT EXISTS Log_ExecutionBatches (
    LoteID INTEGER PRIMARY KEY AUTOINCREMENT,
    InterfaceID INTEGER NULL,
    EndpointID INTEGER NULL,
    SistemaOrigen TEXT NOT NULL,
    NombreInterface TEXT NOT NULL,
    Estado TEXT NOT NULL DEFAULT 'EN_PROCESO',
    FechaInicio TEXT NOT NULL DEFAULT (datetime('now')),
    FechaFin TEXT NULL,
    TiempoTotal_Ms INTEGER NULL,
    TotalRegistrosProcesados INTEGER NOT NULL DEFAULT 0,
    HostEjecucion TEXT NULL,
    UsuarioEjecucion TEXT NULL,
    MensajeErrorGeneral TEXT NULL
);

CREATE TABLE IF NOT EXISTS Log_ExecutionSteps (
    StepID INTEGER PRIMARY KEY AUTOINCREMENT,
    LoteID INTEGER NOT NULL,
    PasoNumero INTEGER NOT NULL,
    NombrePaso TEXT NOT NULL,
    EstadoPaso TEXT NOT NULL DEFAULT 'INICIADO',
    FechaInicio TEXT NOT NULL DEFAULT (datetime('now')),
    FechaFin TEXT NULL,
    Duracion_Ms INTEGER NULL,
    RegistrosAfectados INTEGER NOT NULL DEFAULT 0,
    HTTP_StatusCode INTEGER NULL,
    ContextoPayload TEXT NULL,
    DetalleError TEXT NULL,
    FechaCreacion TEXT NOT NULL DEFAULT (datetime('now')),
    FOREIGN KEY (LoteID) REFERENCES Log_ExecutionBatches(LoteID)
);

CREATE TABLE IF NOT EXISTS Log_PaginacionInbound (
    PaginacionID INTEGER PRIMARY KEY AUTOINCREMENT,
    LoteID INTEGER NOT NULL,
    EndpointID INTEGER NOT NULL,
    NumeroPagina INTEGER NOT NULL,
    TotalPaginas INTEGER NULL,
    TotalRegistros INTEGER NULL,
    RegistrosPagina INTEGER NOT NULL DEFAULT 0,
    Estado TEXT NOT NULL DEFAULT 'EN_PROCESO',
    HTTP_StatusCode INTEGER NULL,
    DetalleError TEXT NULL,
    FechaInicio TEXT NULL,
    FechaFin TEXT NULL,
    Duracion_Ms INTEGER NULL
);

-- ============================================================================
-- DATOS DE CONFIGURACION
-- ============================================================================

-- Auth: GeoVictoria (API_KEY sandbox - sin usar en prueba CL)
INSERT OR IGNORE INTO Config_Authentication (AuthID,SistemaOrigen,TipoAuth,MetodoHTTP,ApiKey,EsActivo)
VALUES (1,'GeoVictoria','API_KEY','GET','REEMPLAZAR_CON_API_KEY',1);

-- Auth: GeoVictoria CL (OAUTH con token ya vigente)
INSERT OR IGNORE INTO Config_Authentication
    (AuthID,SistemaOrigen,TipoAuth,AuthURL,MetodoHTTP,Username,Password,OAuthGrantType,JSON_Path_Token,
     TokenActual,FechaExpiracionToken,EsActivo)
VALUES (
    3,'GeoVictoria_CL','OAUTH_CLIENT_CRED',
    'https://customerapi.geovictoria.com/api/v1/Login','POST',
    'bf2d9e','db385a5d','password','$.token',
    'eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJqdGkiOiJialZQQm1yLXZKYWctS3Q3N01taHZUNmY2X0lJdElzS1JKdWVwZS1lWWx0Y1pDYy1MTk83Nko4MW1sRHEzZng1cGdvYW9JRVdHa1h4S01XWlhVMFc1VXhkdzdzVHI2aXZ2RnZma09PWEYtU0xJZE1SdXpyRWN4OGhiWWZxRTBkbiIsImlhdCI6MTc4OTQyOTIwMSwibmJmIjoxNzg5NDI5MjAxLCJleHAiOjI1MzQwMjMwMDgwMCwiaXNzIjoiR2VvVmljdG9yaWEgLSBDdXN0b21lciBBUEkifQ.Yd3xBohvUdI-KDjx7vKRnrNoV-W8zchLaKHx4JxIRRg',
    '2802-11-20 00:00:00',1
);

-- Auth: SF Sandbox
INSERT OR IGNORE INTO Config_Authentication
    (AuthID,SistemaOrigen,TipoAuth,MetodoHTTP,Username,Password,EsActivo)
VALUES (4,'SAP_SF_SBX','BASIC','GET','ddeagustini@SFCPART000511','#B25nQtB&PXXj9Ah',1);

-- Endpoint: GeoVictoria CL (POST, paginado)
INSERT OR IGNORE INTO Config_Endpoints (
    EndpointID,SistemaOrigen,AuthID,NombreEndpoint,
    URL_Base,RutaEndpoint,MetodoHTTP,
    TablaStagingDestino,TipoBody,
    BodyTemplate,
    SoportaPaginacion,TipoPaginacion,
    JSONPath_PaginaActual,JSONPath_TotalPaginas,JSONPath_EsUltimaPagina,
    JSONPath_NodosDatos,TamanoPagina,PaginaInicial,EsActivo
) VALUES (
    1,'GeoVictoria_CL',3,'GeoVictoria CL',
    'https://customerapi.geovictoria.com','/api/v1/Punch/PaginatedListByDate','POST',
    'Staging_GenericData','JSON',
    '{"startDate":"{{startDate}}","endDate":"{{endDate}}","page":{{page}},"pageSize":{{pageSize}}}',
    1,'PAGE_NUMBER',
    '$.CurrentPage','$.TotalOfPages','$.IsLastPage',
    '$.Punches',100,1,1
);

-- Field Mappings GeoVictoria
INSERT OR IGNORE INTO Config_FieldMappings (EndpointID,JSON_Path,ColumnaStaging,TipoDato,NombreCampoDestino,EsActivo) VALUES
(1,'$.Type','Value001','TEXT','Type',1),
(1,'$.Date','Value002','TEXT','Date',1),
(1,'$.Origin','Value003','TEXT','Origin',1),
(1,'$.GroupDescription','Value004','TEXT','GroupDescription',1),
(1,'$.UploadDate','Value005','TEXT','UploadDate',1),
(1,'$.ShiftPunchType','Value006','TEXT','ShiftPunchType',1),
(1,'$.UserIdentifier','Value007','TEXT','UserIdentifier',1),
(1,'$.AssignedInBook','Value008','TEXT','AssignedInBook',1),
(1,'$.BoxSn','Value009','TEXT','BoxSn',1),
(1,'$.IdTask','Value010','TEXT','IdTask',1),
(1,'$.IdProject','Value011','TEXT','IdProject',1),
(1,'$.PunchId','Value012','TEXT','PunchId',1);

-- Endpoint: SF Sandbox (GET, paginado OFFSET)
INSERT OR IGNORE INTO Config_Endpoints (
    EndpointID,SistemaOrigen,AuthID,NombreEndpoint,
    URL_Base,RutaEndpoint,MetodoHTTP,
    TablaStagingDestino,TipoBody,
    SoportaPaginacion,TipoPaginacion,
    JSONPath_NodosDatos,JSONPath_TotalRegistros,
    NombreParamPagina,NombreParamTamano,TamanoPagina,PaginaInicial,EsActivo
) VALUES (
    2,'SAP_SF_SBX',4,'EmpEmployment',
    'https://apisalesdemo8.successfactors.com','/odata/v2/EmpEmployment','GET',
    'Staging_GenericData','NONE',
    1,'OFFSET',
    '$.d.results','$.d.__count',
    '$skip','$top',100,0,1
);

-- Params SF Sandbox
INSERT OR IGNORE INTO Config_EndpointParams (EndpointID,NombreParametro,ValorParametro,EsDinamico,EsActivo) VALUES
(2,'$format','json',0,1),
(2,'$inlinecount','allpages',0,1),
(2,'$expand','personNav/personalInfoNav,personNav/nationalIdNav,personNav/homeAddressNavDEFLT,personNav/dateOfBirthNav,jobInfoNav',0,1);

-- Field Mappings SF Sandbox
INSERT OR IGNORE INTO Config_FieldMappings (EndpointID,JSON_Path,ColumnaStaging,TipoDato,NombreCampoDestino,EsActivo) VALUES
(2,'$.userId','Value001','TEXT','userId',1),
(2,'$.personIdExternal','Value002','TEXT','personIdExternal',1),
(2,'$.assignmentIdExternal','Value003','TEXT','assignmentIdExternal',1),
(2,'$.employmentId','Value004','TEXT','employmentId',1),
(2,'$.startDate','Value005','TEXT','startDate',1),
(2,'$.originalStartDate','Value006','TEXT','originalStartDate',1),
(2,'$.seniorityDate','Value007','TEXT','seniorityDate',1),
(2,'$.firstDateWorked','Value008','TEXT','firstDateWorked',1),
(2,'$.benefitsEligibilityStartDate','Value009','TEXT','benefitsEligibilityStartDate',1),
(2,'$.endDate','Value010','TEXT','endDate',1),
(2,'$.assignmentClass','Value011','TEXT','assignmentClass',1),
(2,'$.isContingentWorker','Value012','TEXT','isContingentWorker',1),
(2,'$.isECRecord','Value013','TEXT','isECRecord',1),
(2,'$.createdBy','Value014','TEXT','createdBy',1),
(2,'$.lastModifiedBy','Value015','TEXT','lastModifiedBy',1),
(2,'$.personNav.personalInfoNav.results[0].firstName','Value016','TEXT','firstName',1),
(2,'$.personNav.personalInfoNav.results[0].lastName','Value017','TEXT','lastName',1),
(2,'$.personNav.personalInfoNav.results[0].gender','Value018','TEXT','gender',1),
(2,'$.personNav.dateOfBirth','Value019','TEXT','dateOfBirth',1),
(2,'$.personNav.nationalIdNav.results[0].cardType','Value020','TEXT','cardType',1),
(2,'$.personNav.nationalIdNav.results[0].nationalId','Value021','TEXT','nationalId',1),
(2,'$.personNav.homeAddressNavDEFLT.results[0].address1','Value022','TEXT','address1',1),
(2,'$.personNav.homeAddressNavDEFLT.results[0].city','Value023','TEXT','city',1),
(2,'$.jobInfoNav.results[0].eventReason','Value024','TEXT','eventReason',1),
(2,'$.jobInfoNav.results[0].emplStatusNav.externalCode','Value025','TEXT','employeeStatus',1);

-- Interfaz: GeoVictoria CL
INSERT OR IGNORE INTO Config_Interfaces
    (InterfaceID,NombreInterface,Descripcion,TipoUnidadTiempo,IntervaloTiempo,EsActivo)
VALUES (1,'GeoVictoria_Punches','Marcaciones desde GeoVictoria CL','HORAS',1,1);

INSERT OR IGNORE INTO Config_InterfaceSteps
    (InterfaceID,OrdenPaso,TipoPaso,EndpointID_Inbound,EsActivo)
VALUES (1,1,'INBOUND_API',1,1);

-- Interfaz: SF Sandbox
INSERT OR IGNORE INTO Config_Interfaces
    (InterfaceID,NombreInterface,Descripcion,TipoUnidadTiempo,IntervaloTiempo,EsActivo)
VALUES (2,'SF_EmpEmployment_SBX','Empleo desde SF Sandbox','HORAS',4,1);

INSERT OR IGNORE INTO Config_InterfaceSteps
    (InterfaceID,OrdenPaso,TipoPaso,EndpointID_Inbound,EsActivo)
VALUES (2,1,'INBOUND_API',2,1);

INSERT OR IGNORE INTO Schema_Version (Version,Descripcion) VALUES ('1.0.0','IntegraRH inicial');

PRAGMA foreign_keys = ON;
