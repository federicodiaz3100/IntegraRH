/*
================================================================================
  IntegraRH - Schema SQL Server (Entorno de Desarrollo)
  Base de datos: INTEGRARH_DEV
  Versión schema: 1.0
  Fecha: 2026-09-21

  Propósito:
    Base de datos de desarrollo y testing. Aquí se diseñan, prueban y validan
    las integraciones antes de exportar la configuración al archivo SQLite
    que acompaña el ejecutable distribuido al cliente.

  Nomenclatura de tablas:
    Config_*   → Configuración del framework (endpoints, auth, mappings, etc.)
    Log_*      → Registro de ejecuciones y auditoría
    Staging_*  → Datos crudos recibidos de APIs inbound
    Outbound_* → Cola de payloads pendientes de envío a APIs outbound

  IMPORTANTE: Este schema es la fuente de verdad.
    El archivo schema_sqlite.sql se genera a partir de este.
================================================================================
*/

USE [master];
GO

-- Crear base de datos si no existe
IF DB_ID('INTEGRARH_DEV') IS NULL
BEGIN
    CREATE DATABASE [INTEGRARH_DEV]
        CONTAINMENT = NONE
        ON PRIMARY (
            NAME        = N'INTEGRARH_DEV',
            FILENAME    = N'C:\Program Files\Microsoft SQL Server\MSSQL17.MSSQLSERVER\MSSQL\DATA\INTEGRARH_DEV.mdf',
            SIZE        = 8192KB,
            MAXSIZE     = UNLIMITED,
            FILEGROWTH  = 65536KB
        )
        LOG ON (
            NAME        = N'INTEGRARH_DEV_log',
            FILENAME    = N'C:\Program Files\Microsoft SQL Server\MSSQL17.MSSQLSERVER\MSSQL\DATA\INTEGRARH_DEV_log.ldf',
            SIZE        = 8192KB,
            MAXSIZE     = 2048GB,
            FILEGROWTH  = 65536KB
        )
        WITH CATALOG_COLLATION = DATABASE_DEFAULT;
    PRINT 'Base de datos INTEGRARH_DEV creada.';
END
ELSE
    PRINT 'Base de datos INTEGRARH_DEV ya existe.';
GO

USE [INTEGRARH_DEV];
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

PRINT '=======================================================================';
PRINT ' IntegraRH - Creación de schema v1.0';
PRINT ' Inicio: ' + CONVERT(VARCHAR(30), GETDATE(), 120);
PRINT '=======================================================================';

-- ============================================================================
-- TABLA: Config_Authentication
-- Credenciales y configuración de autenticación por sistema externo.
-- Una fila por sistema origen. El campo TipoAuth determina qué campos
-- y qué parámetros extendidos (Config_AuthParams) son relevantes.
-- ============================================================================
IF OBJECT_ID('dbo.Config_Authentication', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_Authentication (
        AuthID                  INT             IDENTITY(1,1)   NOT NULL,
        -- Nombre identificador único del sistema (ej: 'GeoVictoria', 'SAP_SF_PROD')
        SistemaOrigen           VARCHAR(100)                    NOT NULL,
        -- Tipo de autenticación:
        --   BASIC             → Username + Password → header Basic
        --   API_KEY           → ApiKey en header (ver Config_AuthParams: KeyHeaderName, KeyPrefix)
        --   OAUTH_CLIENT_CRED → ClientId + ApiSecret → POST AuthURL → token
        --   OAUTH_SAML_BEARER → Certificado X.509 + SAML Assertion → POST AuthURL → token (SF Prod)
        TipoAuth                VARCHAR(30)                     NOT NULL,
        -- URL del endpoint de autenticación (para flujos OAuth)
        AuthURL                 VARCHAR(500)                    NULL,
        -- Método HTTP para la llamada de auth (default POST)
        MetodoHTTP              VARCHAR(10)                     NOT NULL DEFAULT 'POST',
        -- Credenciales básicas
        ApiKey                  VARCHAR(255)                    NULL,
        ApiSecret               VARCHAR(255)                    NULL,
        Username                VARCHAR(150)                    NULL,
        -- NOTA DE SEGURIDAD: Password almacenado como texto plano en DEV.
        -- En producción considerar SQL Always Encrypted o Key Vault externo.
        Password                VARCHAR(255)                    NULL,
        -- Para OAuth multi-tenant
        CompanyId               VARCHAR(150)                    NULL,
        ClientId                VARCHAR(255)                    NULL,
        -- Tipo de grant OAuth: 'client_credentials', 'saml2_bearer', 'password'
        OAuthGrantType          VARCHAR(80)                     NULL,
        -- JSON path donde está el token en la respuesta de auth (ej: '$.access_token')
        JSON_Path_Token         VARCHAR(150)                    NULL,
        -- Token cacheado y su fecha de expiración
        TokenActual             NVARCHAR(MAX)                   NULL,
        FechaExpiracionToken    DATETIME                        NULL,
        EsActivo                BIT                             NOT NULL DEFAULT 1,
        FechaCreacion           DATETIME                        NOT NULL DEFAULT GETDATE(),
        FechaActualizacion      DATETIME                        NULL,

        CONSTRAINT PK_ConfigAuthentication  PRIMARY KEY CLUSTERED (AuthID),
        CONSTRAINT UQ_Auth_SistemaOrigen    UNIQUE (SistemaOrigen)
    );
    PRINT '[OK] Config_Authentication creada.';
END
ELSE PRINT '[SKIP] Config_Authentication ya existe.';
GO

-- ============================================================================
-- TABLA: Config_AuthParams
-- Parámetros extendidos de autenticación (clave-valor por AuthID).
-- Permite configurar cualquier flujo de auth sin modificar el schema base.
-- Ejemplos de ParamNombre:
--   OAUTH_SAML_BEARER: CertificadoPath, CertPassphrase, AssertionUserId,
--                      AssertionExpSeconds, SignAlgorithm, TokenExpSeconds
--   API_KEY:           KeyHeaderName, KeyPrefix
--   Genéricos:         TlsVersion, ProxyUrl
-- ============================================================================
IF OBJECT_ID('dbo.Config_AuthParams', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_AuthParams (
        AuthParamID         INT             IDENTITY(1,1)   NOT NULL,
        AuthID              INT                             NOT NULL,
        ParamNombre         VARCHAR(100)                    NOT NULL,
        ParamValor          NVARCHAR(MAX)                   NULL,
        -- EsSensible = 1: no loggear, no mostrar en UI (contraseñas, certs, etc.)
        EsSensible          BIT                             NOT NULL DEFAULT 0,
        EsActivo            BIT                             NOT NULL DEFAULT 1,
        FechaCreacion       DATETIME                        NOT NULL DEFAULT GETDATE(),
        FechaActualizacion  DATETIME                        NULL,

        CONSTRAINT PK_ConfigAuthParams  PRIMARY KEY CLUSTERED (AuthParamID),
        CONSTRAINT UQ_AuthParam         UNIQUE (AuthID, ParamNombre),
        CONSTRAINT FK_AuthParams_Auth   FOREIGN KEY (AuthID)
            REFERENCES dbo.Config_Authentication(AuthID) ON DELETE CASCADE
    );
    PRINT '[OK] Config_AuthParams creada.';
END
ELSE PRINT '[SKIP] Config_AuthParams ya existe.';
GO

-- ============================================================================
-- TABLA: Config_Endpoints
-- Define cada API endpoint que el framework puede invocar.
-- Una fila por endpoint. Incluye configuración de paginación.
-- ============================================================================
IF OBJECT_ID('dbo.Config_Endpoints', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_Endpoints (
        EndpointID              INT             IDENTITY(1,1)   NOT NULL,
        -- Sistema al que pertenece este endpoint (debe coincidir con SistemaOrigen en Auth)
        SistemaOrigen           VARCHAR(100)                    NOT NULL,
        -- Referencia opcional a la configuración de autenticación
        AuthID                  INT                             NULL,
        NombreEndpoint          VARCHAR(100)                    NOT NULL,
        -- URL base y ruta se unen automáticamente respetando slashes
        URL_Base                VARCHAR(255)                    NOT NULL,
        RutaEndpoint            VARCHAR(255)                    NOT NULL,
        -- GET, POST, PUT, PATCH, DELETE
        MetodoHTTP              VARCHAR(10)                     NOT NULL DEFAULT 'GET',
        -- Tabla staging donde se almacenan los datos recibidos
        -- Default: dbo.Staging_GenericData (usa columnas genéricas Value001..Value200)
        -- Alternativa: tabla dedicada generada por el auto-configurador
        TablaStagingDestino     VARCHAR(128)                    NOT NULL DEFAULT 'dbo.Staging_GenericData',
        -- Endpoint virtual/sin API: con SinApi=1 el endpoint no se captura (carga manual del catálogo).
        SinApi                  BIT                             NOT NULL DEFAULT 0,
        -- NONE, JSON, FORM
        TipoBody                VARCHAR(20)                     NOT NULL DEFAULT 'NONE',
        BodyTemplate            NVARCHAR(MAX)                   NULL,
        -- SP de pre/post proceso (opcional, para lógica custom por endpoint)
        PreRequestScript        VARCHAR(255)                    NULL,
        PostRequestScript       VARCHAR(255)                    NULL,
        -- Multi-tenant: código del tenant que se envía como header
        TenantCode              VARCHAR(100)                    NULL,

        -- ── Configuración de paginación ──────────────────────────────────────
        -- Indica si este endpoint requiere paginación
        SoportaPaginacion       BIT                             NOT NULL DEFAULT 0,
        -- PAGE_NUMBER → parámetro numérico (GeoVictoria: page=1,2,3...)
        -- OFFSET      → skip/top (OData SF: $skip=0,100,200...)
        -- CURSOR      → token en respuesta para siguiente página
        TipoPaginacion          VARCHAR(30)                     NULL,
        -- JSON paths para extraer metadata de paginación de la respuesta
        JSONPath_PaginaActual   VARCHAR(150)                    NULL,   -- ej: $.CurrentPage
        JSONPath_TotalPaginas   VARCHAR(150)                    NULL,   -- ej: $.TotalOfPages
        JSONPath_TotalRegistros VARCHAR(150)                    NULL,   -- ej: $.totalCount
        JSONPath_EsUltimaPagina VARCHAR(150)                    NULL,   -- ej: $.IsLastPage
        JSONPath_CursorSiguiente VARCHAR(150)                   NULL,   -- ej: $.nextCursor
        -- Nombres de los parámetros HTTP de paginación
        NombreParamPagina       VARCHAR(100)                    NULL,   -- ej: page, $skip
        NombreParamTamano       VARCHAR(100)                    NULL,   -- ej: pageSize, $top
        TamanoPagina            INT                             NULL,   -- registros por página
        -- JSON path del array de datos en la respuesta
        JSONPath_NodosDatos     VARCHAR(150)                    NULL DEFAULT '$.data',
        -- Desde qué número empieza la paginación (1 = GeoVictoria, 0 = OData)
        PaginaInicial           INT                             NOT NULL DEFAULT 1,
        -- ─────────────────────────────────────────────────────────────────────

        EsActivo                BIT                             NOT NULL DEFAULT 1,
        FechaCreacion           DATETIME                        NOT NULL DEFAULT GETDATE(),

        CONSTRAINT PK_ConfigEndpoints   PRIMARY KEY CLUSTERED (EndpointID),
        CONSTRAINT FK_Endpoints_Auth    FOREIGN KEY (AuthID)
            REFERENCES dbo.Config_Authentication(AuthID)
    );
    PRINT '[OK] Config_Endpoints creada.';
END
ELSE PRINT '[SKIP] Config_Endpoints ya existe.';
GO

-- ============================================================================
-- TABLA: Config_EndpointHeaders
-- Headers HTTP estáticos o semi-dinámicos por endpoint.
-- EsDinamico = 1 indica que el valor se resuelve en runtime
-- (ej: token Bearer que varía por ejecución).
-- ============================================================================
IF OBJECT_ID('dbo.Config_EndpointHeaders', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_EndpointHeaders (
        HeaderID        INT             IDENTITY(1,1)   NOT NULL,
        EndpointID      INT                             NOT NULL,
        HeaderNombre    VARCHAR(100)                    NOT NULL,
        HeaderValor     VARCHAR(500)                    NOT NULL,
        EsDinamico      BIT                             NOT NULL DEFAULT 0,
        EsActivo        BIT                             NOT NULL DEFAULT 1,

        CONSTRAINT PK_ConfigEndpointHeaders PRIMARY KEY CLUSTERED (HeaderID),
        CONSTRAINT UQ_Endpoint_Header       UNIQUE (EndpointID, HeaderNombre),
        CONSTRAINT FK_Headers_Endpoint      FOREIGN KEY (EndpointID)
            REFERENCES dbo.Config_Endpoints(EndpointID) ON DELETE CASCADE
    );
    PRINT '[OK] Config_EndpointHeaders creada.';
END
ELSE PRINT '[SKIP] Config_EndpointHeaders ya existe.';
GO

-- ============================================================================
-- TABLA: Config_EndpointParams
-- Parámetros query string o body por endpoint.
-- EsDinamico = 1 para parámetros que cambian en runtime (ej: fechas).
-- ============================================================================
IF OBJECT_ID('dbo.Config_EndpointParams', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_EndpointParams (
        ParamID             INT             IDENTITY(1,1)   NOT NULL,
        EndpointID          INT                             NOT NULL,
        NombreParametro     VARCHAR(100)                    NOT NULL,
        ValorParametro      NVARCHAR(500)                   NOT NULL,
        EsDinamico          BIT                             NOT NULL DEFAULT 0,
        EsActivo            BIT                             NOT NULL DEFAULT 1,

        CONSTRAINT PK_ConfigEndpointParams  PRIMARY KEY CLUSTERED (ParamID),
        CONSTRAINT FK_Params_Endpoint       FOREIGN KEY (EndpointID)
            REFERENCES dbo.Config_Endpoints(EndpointID)
    );
    PRINT '[OK] Config_EndpointParams creada.';
END
ELSE PRINT '[SKIP] Config_EndpointParams ya existe.';
GO

-- ============================================================================
-- TABLA: Config_FieldMappings
-- Mapeo entre JSON paths de la respuesta API y columnas de la tabla staging.
-- Una fila por campo. La secuencia determina Value001, Value002, etc.
-- ============================================================================
IF OBJECT_ID('dbo.Config_FieldMappings', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_FieldMappings (
        MappingID           INT             IDENTITY(1,1)   NOT NULL,
        EndpointID          INT                             NOT NULL,
        -- JSON path en la respuesta (ej: $.Punches[*].UserIdentifier)
        JSON_Path           VARCHAR(150)                    NOT NULL,
        -- Columna en la tabla staging (ej: Value007 o columna dedicada)
        ColumnaStaging      VARCHAR(50)                     NOT NULL,
        -- Tipo de dato SQL para DDL de tabla dedicada
        TipoDato            VARCHAR(30)                     NOT NULL DEFAULT 'NVARCHAR(MAX)',
        -- Nombre legible del campo (ej: UserIdentifier, empleadoId)
        NombreCampoDestino  VARCHAR(100)                    NOT NULL,
        EsActivo            BIT                             NOT NULL DEFAULT 1,

        CONSTRAINT PK_ConfigFieldMappings   PRIMARY KEY CLUSTERED (MappingID),
        CONSTRAINT FK_Mappings_Endpoint     FOREIGN KEY (EndpointID)
            REFERENCES dbo.Config_Endpoints(EndpointID)
    );
    PRINT '[OK] Config_FieldMappings creada.';
END
ELSE PRINT '[SKIP] Config_FieldMappings ya existe.';
GO

-- ============================================================================
-- TABLA: Config_InterfaceTipos
-- Diccionario configurable de tipos de interfaz + flags de capacidad que el motor
-- lee (nunca por el string del nombre). Config_Interfaces.TipoInterfaceID referencia
-- un tipo (FK lógica, nullable). Flags: SoloLectura (no escribe en destino),
-- EsSistema (probe/test/diagnóstico), RequiereResguardoReal (productiva), ModoCatalogo.
-- ============================================================================
IF OBJECT_ID('dbo.Config_InterfaceTipos', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_InterfaceTipos (
        TipoInterfaceID         INT             IDENTITY(1,1)   NOT NULL,
        Codigo                  VARCHAR(30)                     NOT NULL,
        Nombre                  VARCHAR(100)                    NOT NULL,
        Descripcion             VARCHAR(255)                    NULL,
        SoloLectura             BIT                             NOT NULL DEFAULT 0,
        EsSistema               BIT                             NOT NULL DEFAULT 0,
        RequiereResguardoReal   BIT                             NOT NULL DEFAULT 0,
        ModoCatalogo            BIT                             NOT NULL DEFAULT 0,
        CONSTRAINT PK_ConfigInterfaceTipos  PRIMARY KEY CLUSTERED (TipoInterfaceID),
        CONSTRAINT UQ_InterfaceTipo_Codigo  UNIQUE (Codigo)
    );
    PRINT '[OK] Config_InterfaceTipos creada.';
END
ELSE PRINT '[SKIP] Config_InterfaceTipos ya existe.';
GO

-- Semilla del diccionario de tipos (idempotente por Codigo).
SET IDENTITY_INSERT dbo.Config_InterfaceTipos ON;
IF NOT EXISTS (SELECT 1 FROM dbo.Config_InterfaceTipos WHERE Codigo='PRODUCTIVA')
    INSERT INTO dbo.Config_InterfaceTipos (TipoInterfaceID, Codigo, Nombre, Descripcion, SoloLectura, EsSistema, RequiereResguardoReal, ModoCatalogo)
    VALUES (1, 'PRODUCTIVA', 'Productiva', 'Integración de cliente real que escribe en destino.', 0, 0, 1, 0);
IF NOT EXISTS (SELECT 1 FROM dbo.Config_InterfaceTipos WHERE Codigo='TENANT')
    INSERT INTO dbo.Config_InterfaceTipos (TipoInterfaceID, Codigo, Nombre, Descripcion, SoloLectura, EsSistema, RequiereResguardoReal, ModoCatalogo)
    VALUES (2, 'TENANT', 'Tenant', 'Mantenimiento de tenants del proveedor (Visma).', 0, 1, 0, 0);
IF NOT EXISTS (SELECT 1 FROM dbo.Config_InterfaceTipos WHERE Codigo='TEST')
    INSERT INTO dbo.Config_InterfaceTipos (TipoInterfaceID, Codigo, Nombre, Descripcion, SoloLectura, EsSistema, RequiereResguardoReal, ModoCatalogo)
    VALUES (3, 'TEST', 'Test', 'Prueba aislada de alta/diagnóstico.', 0, 1, 0, 0);
IF NOT EXISTS (SELECT 1 FROM dbo.Config_InterfaceTipos WHERE Codigo='SONDA')
    INSERT INTO dbo.Config_InterfaceTipos (TipoInterfaceID, Codigo, Nombre, Descripcion, SoloLectura, EsSistema, RequiereResguardoReal, ModoCatalogo)
    VALUES (4, 'SONDA', 'Sonda', 'Sonda de sólo lectura para capturar ids/catálogos.', 1, 1, 0, 0);
IF NOT EXISTS (SELECT 1 FROM dbo.Config_InterfaceTipos WHERE Codigo='CATALOGO')
    INSERT INTO dbo.Config_InterfaceTipos (TipoInterfaceID, Codigo, Nombre, Descripcion, SoloLectura, EsSistema, RequiereResguardoReal, ModoCatalogo)
    VALUES (5, 'CATALOGO', 'Catálogo', 'Captura de datos de referencia (catálogo).', 1, 0, 0, 1);
SET IDENTITY_INSERT dbo.Config_InterfaceTipos OFF;
GO

-- ============================================================================
-- TABLA: Config_Interfaces
-- Unidad de integración ejecutable. Agrupa pasos ordenados que forman
-- un flujo completo: inbound API → transform → outbound API.
-- Contiene la configuración de scheduling (cuándo y con qué frecuencia).
-- ============================================================================
IF OBJECT_ID('dbo.Config_Interfaces', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_Interfaces (
        InterfaceID             INT             IDENTITY(1,1)   NOT NULL,
        NombreInterface         VARCHAR(100)                    NOT NULL,
        Descripcion             VARCHAR(255)                    NULL,
        -- Tipo de interfaz (FK lógica a Config_InterfaceTipos). NULL = sin clasificar.
        TipoInterfaceID         INT                             NULL,
        -- Unidad de tiempo para el intervalo: MINUTOS, HORAS, DIAS
        TipoUnidadTiempo        VARCHAR(20)                     NOT NULL DEFAULT 'MINUTOS',
        IntervaloTiempo         INT                             NOT NULL DEFAULT 60,
        -- Ventana horaria permitida para ejecución (la columna se llama HoraInicio)
        HoraInicio              TIME(0)                         NULL DEFAULT '00:00:00',
        HoraFinPermitida        TIME(0)                         NULL DEFAULT '23:59:59',
        UltimaEjecucion         DATETIME                        NULL,
        ProximaEjecucion        DATETIME                        NULL,
        -- Reserva de trabajo del scheduler (ver documentacion-tecnica.md §10.6)
        EjecutandoPor           VARCHAR(128)                    NULL,
        LeaseHasta              DATETIME                        NULL,
        -- Parámetros de corrida a demanda (JSON {"clave":"valor"}); scratch efímero que el
        -- disparo manual escribe y el Engine consume/limpia al abrir el lote.
        ParametrosEjecucion     NVARCHAR(MAX)                   NULL,
        EsActivo                BIT                             NOT NULL DEFAULT 1,
        FechaCreacion           DATETIME                        NOT NULL DEFAULT GETDATE(),

        CONSTRAINT PK_ConfigInterfaces      PRIMARY KEY CLUSTERED (InterfaceID),
        CONSTRAINT UQ_Interface_Nombre      UNIQUE (NombreInterface)
    );
    PRINT '[OK] Config_Interfaces creada.';
END
ELSE PRINT '[SKIP] Config_Interfaces ya existe.';
GO

-- ============================================================================
-- TABLA: Config_InterfaceSteps
-- Pasos ordenados de una interfaz. Cada paso tiene un tipo:
--   INBOUND_API          → llama a una API externa y guarda en staging
--   CONSOLIDATE_TRANSFORM → ejecuta lógica de transformación/merge
--   OUTBOUND_API         → envía datos desde la cola al sistema destino
-- ============================================================================
IF OBJECT_ID('dbo.Config_InterfaceSteps', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_InterfaceSteps (
        StepID                  INT             IDENTITY(1,1)   NOT NULL,
        InterfaceID             INT                             NOT NULL,
        OrdenPaso               INT                             NOT NULL,
        -- INBOUND_API | CONSOLIDATE_TRANSFORM | OUTBOUND_API
        TipoPaso                VARCHAR(30)                     NOT NULL,
        -- Endpoint fuente (para INBOUND_API y CONSOLIDATE_TRANSFORM)
        EndpointID_Inbound      INT                             NULL,
        -- Endpoint destino (para OUTBOUND_API y CONSOLIDATE_TRANSFORM)
        EndpointID_Outbound     INT                             NULL,
        -- Nombre del transform handler C# que implementa ITransformStep
        -- (ej: 'GeoVictoriaToJson', 'SFEmployeesToPayroll')
        TransformHandler        VARCHAR(255)                    NULL,
        EsActivo                BIT                             NOT NULL DEFAULT 1,

        CONSTRAINT PK_ConfigInterfaceSteps  PRIMARY KEY CLUSTERED (StepID),
        CONSTRAINT UQ_Interface_Orden       UNIQUE (InterfaceID, OrdenPaso),
        CONSTRAINT FK_Steps_Interface       FOREIGN KEY (InterfaceID)
            REFERENCES dbo.Config_Interfaces(InterfaceID),
        CONSTRAINT FK_Steps_Inbound         FOREIGN KEY (EndpointID_Inbound)
            REFERENCES dbo.Config_Endpoints(EndpointID),
        CONSTRAINT FK_Steps_Outbound        FOREIGN KEY (EndpointID_Outbound)
            REFERENCES dbo.Config_Endpoints(EndpointID)
    );
    PRINT '[OK] Config_InterfaceSteps creada.';
END
ELSE PRINT '[SKIP] Config_InterfaceSteps ya existe.';
GO

-- ============================================================================
-- TABLA: Staging_GenericData
-- Tabla staging genérica con 200 columnas Value001..Value200.
-- Usada cuando no se genera una tabla dedicada por endpoint.
-- Config_FieldMappings define qué campo JSON va a qué columna ValueNNN.
-- ============================================================================
IF OBJECT_ID('dbo.Staging_GenericData', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Staging_GenericData (
        StagingID           BIGINT          IDENTITY(1,1)   NOT NULL,
        EndpointID          INT                             NOT NULL,
        LoteID              BIGINT                          NOT NULL,
        FechaProcesamiento  DATETIME                        NOT NULL DEFAULT GETDATE(),
        Value001 NVARCHAR(MAX) NULL, Value002 NVARCHAR(MAX) NULL, Value003 NVARCHAR(MAX) NULL,
        Value004 NVARCHAR(MAX) NULL, Value005 NVARCHAR(MAX) NULL, Value006 NVARCHAR(MAX) NULL,
        Value007 NVARCHAR(MAX) NULL, Value008 NVARCHAR(MAX) NULL, Value009 NVARCHAR(MAX) NULL,
        Value010 NVARCHAR(MAX) NULL, Value011 NVARCHAR(MAX) NULL, Value012 NVARCHAR(MAX) NULL,
        Value013 NVARCHAR(MAX) NULL, Value014 NVARCHAR(MAX) NULL, Value015 NVARCHAR(MAX) NULL,
        Value016 NVARCHAR(MAX) NULL, Value017 NVARCHAR(MAX) NULL, Value018 NVARCHAR(MAX) NULL,
        Value019 NVARCHAR(MAX) NULL, Value020 NVARCHAR(MAX) NULL, Value021 NVARCHAR(MAX) NULL,
        Value022 NVARCHAR(MAX) NULL, Value023 NVARCHAR(MAX) NULL, Value024 NVARCHAR(MAX) NULL,
        Value025 NVARCHAR(MAX) NULL, Value026 NVARCHAR(MAX) NULL, Value027 NVARCHAR(MAX) NULL,
        Value028 NVARCHAR(MAX) NULL, Value029 NVARCHAR(MAX) NULL, Value030 NVARCHAR(MAX) NULL,
        Value031 NVARCHAR(MAX) NULL, Value032 NVARCHAR(MAX) NULL, Value033 NVARCHAR(MAX) NULL,
        Value034 NVARCHAR(MAX) NULL, Value035 NVARCHAR(MAX) NULL, Value036 NVARCHAR(MAX) NULL,
        Value037 NVARCHAR(MAX) NULL, Value038 NVARCHAR(MAX) NULL, Value039 NVARCHAR(MAX) NULL,
        Value040 NVARCHAR(MAX) NULL, Value041 NVARCHAR(MAX) NULL, Value042 NVARCHAR(MAX) NULL,
        Value043 NVARCHAR(MAX) NULL, Value044 NVARCHAR(MAX) NULL, Value045 NVARCHAR(MAX) NULL,
        Value046 NVARCHAR(MAX) NULL, Value047 NVARCHAR(MAX) NULL, Value048 NVARCHAR(MAX) NULL,
        Value049 NVARCHAR(MAX) NULL, Value050 NVARCHAR(MAX) NULL,
        Value051 NVARCHAR(MAX) NULL, Value052 NVARCHAR(MAX) NULL, Value053 NVARCHAR(MAX) NULL, Value054 NVARCHAR(MAX) NULL,
        Value055 NVARCHAR(MAX) NULL, Value056 NVARCHAR(MAX) NULL, Value057 NVARCHAR(MAX) NULL, Value058 NVARCHAR(MAX) NULL,
        Value059 NVARCHAR(MAX) NULL, Value060 NVARCHAR(MAX) NULL, Value061 NVARCHAR(MAX) NULL, Value062 NVARCHAR(MAX) NULL,
        Value063 NVARCHAR(MAX) NULL, Value064 NVARCHAR(MAX) NULL, Value065 NVARCHAR(MAX) NULL, Value066 NVARCHAR(MAX) NULL,
        Value067 NVARCHAR(MAX) NULL, Value068 NVARCHAR(MAX) NULL, Value069 NVARCHAR(MAX) NULL, Value070 NVARCHAR(MAX) NULL,
        Value071 NVARCHAR(MAX) NULL, Value072 NVARCHAR(MAX) NULL, Value073 NVARCHAR(MAX) NULL, Value074 NVARCHAR(MAX) NULL,
        Value075 NVARCHAR(MAX) NULL, Value076 NVARCHAR(MAX) NULL, Value077 NVARCHAR(MAX) NULL, Value078 NVARCHAR(MAX) NULL,
        Value079 NVARCHAR(MAX) NULL, Value080 NVARCHAR(MAX) NULL, Value081 NVARCHAR(MAX) NULL, Value082 NVARCHAR(MAX) NULL,
        Value083 NVARCHAR(MAX) NULL, Value084 NVARCHAR(MAX) NULL, Value085 NVARCHAR(MAX) NULL, Value086 NVARCHAR(MAX) NULL,
        Value087 NVARCHAR(MAX) NULL, Value088 NVARCHAR(MAX) NULL, Value089 NVARCHAR(MAX) NULL, Value090 NVARCHAR(MAX) NULL,
        Value091 NVARCHAR(MAX) NULL, Value092 NVARCHAR(MAX) NULL, Value093 NVARCHAR(MAX) NULL, Value094 NVARCHAR(MAX) NULL,
        Value095 NVARCHAR(MAX) NULL, Value096 NVARCHAR(MAX) NULL, Value097 NVARCHAR(MAX) NULL, Value098 NVARCHAR(MAX) NULL,
        Value099 NVARCHAR(MAX) NULL, Value100 NVARCHAR(MAX) NULL, Value101 NVARCHAR(MAX) NULL, Value102 NVARCHAR(MAX) NULL,
        Value103 NVARCHAR(MAX) NULL, Value104 NVARCHAR(MAX) NULL, Value105 NVARCHAR(MAX) NULL, Value106 NVARCHAR(MAX) NULL,
        Value107 NVARCHAR(MAX) NULL, Value108 NVARCHAR(MAX) NULL, Value109 NVARCHAR(MAX) NULL, Value110 NVARCHAR(MAX) NULL,
        Value111 NVARCHAR(MAX) NULL, Value112 NVARCHAR(MAX) NULL, Value113 NVARCHAR(MAX) NULL, Value114 NVARCHAR(MAX) NULL,
        Value115 NVARCHAR(MAX) NULL, Value116 NVARCHAR(MAX) NULL, Value117 NVARCHAR(MAX) NULL, Value118 NVARCHAR(MAX) NULL,
        Value119 NVARCHAR(MAX) NULL, Value120 NVARCHAR(MAX) NULL, Value121 NVARCHAR(MAX) NULL, Value122 NVARCHAR(MAX) NULL,
        Value123 NVARCHAR(MAX) NULL, Value124 NVARCHAR(MAX) NULL, Value125 NVARCHAR(MAX) NULL, Value126 NVARCHAR(MAX) NULL,
        Value127 NVARCHAR(MAX) NULL, Value128 NVARCHAR(MAX) NULL, Value129 NVARCHAR(MAX) NULL, Value130 NVARCHAR(MAX) NULL,
        Value131 NVARCHAR(MAX) NULL, Value132 NVARCHAR(MAX) NULL, Value133 NVARCHAR(MAX) NULL, Value134 NVARCHAR(MAX) NULL,
        Value135 NVARCHAR(MAX) NULL, Value136 NVARCHAR(MAX) NULL, Value137 NVARCHAR(MAX) NULL, Value138 NVARCHAR(MAX) NULL,
        Value139 NVARCHAR(MAX) NULL, Value140 NVARCHAR(MAX) NULL, Value141 NVARCHAR(MAX) NULL, Value142 NVARCHAR(MAX) NULL,
        Value143 NVARCHAR(MAX) NULL, Value144 NVARCHAR(MAX) NULL, Value145 NVARCHAR(MAX) NULL, Value146 NVARCHAR(MAX) NULL,
        Value147 NVARCHAR(MAX) NULL, Value148 NVARCHAR(MAX) NULL, Value149 NVARCHAR(MAX) NULL, Value150 NVARCHAR(MAX) NULL,
        Value151 NVARCHAR(MAX) NULL, Value152 NVARCHAR(MAX) NULL, Value153 NVARCHAR(MAX) NULL, Value154 NVARCHAR(MAX) NULL,
        Value155 NVARCHAR(MAX) NULL, Value156 NVARCHAR(MAX) NULL, Value157 NVARCHAR(MAX) NULL, Value158 NVARCHAR(MAX) NULL,
        Value159 NVARCHAR(MAX) NULL, Value160 NVARCHAR(MAX) NULL, Value161 NVARCHAR(MAX) NULL, Value162 NVARCHAR(MAX) NULL,
        Value163 NVARCHAR(MAX) NULL, Value164 NVARCHAR(MAX) NULL, Value165 NVARCHAR(MAX) NULL, Value166 NVARCHAR(MAX) NULL,
        Value167 NVARCHAR(MAX) NULL, Value168 NVARCHAR(MAX) NULL, Value169 NVARCHAR(MAX) NULL, Value170 NVARCHAR(MAX) NULL,
        Value171 NVARCHAR(MAX) NULL, Value172 NVARCHAR(MAX) NULL, Value173 NVARCHAR(MAX) NULL, Value174 NVARCHAR(MAX) NULL,
        Value175 NVARCHAR(MAX) NULL, Value176 NVARCHAR(MAX) NULL, Value177 NVARCHAR(MAX) NULL, Value178 NVARCHAR(MAX) NULL,
        Value179 NVARCHAR(MAX) NULL, Value180 NVARCHAR(MAX) NULL, Value181 NVARCHAR(MAX) NULL, Value182 NVARCHAR(MAX) NULL,
        Value183 NVARCHAR(MAX) NULL, Value184 NVARCHAR(MAX) NULL, Value185 NVARCHAR(MAX) NULL, Value186 NVARCHAR(MAX) NULL,
        Value187 NVARCHAR(MAX) NULL, Value188 NVARCHAR(MAX) NULL, Value189 NVARCHAR(MAX) NULL, Value190 NVARCHAR(MAX) NULL,
        Value191 NVARCHAR(MAX) NULL, Value192 NVARCHAR(MAX) NULL, Value193 NVARCHAR(MAX) NULL, Value194 NVARCHAR(MAX) NULL,
        Value195 NVARCHAR(MAX) NULL, Value196 NVARCHAR(MAX) NULL, Value197 NVARCHAR(MAX) NULL, Value198 NVARCHAR(MAX) NULL,
        Value199 NVARCHAR(MAX) NULL, Value200 NVARCHAR(MAX) NULL,

        CONSTRAINT PK_StagingGenericData    PRIMARY KEY CLUSTERED (StagingID)
    );
    CREATE NONCLUSTERED INDEX IX_Staging_LoteID
        ON dbo.Staging_GenericData (LoteID, EndpointID);
    PRINT '[OK] Staging_GenericData creada.';
END
ELSE PRINT '[SKIP] Staging_GenericData ya existe.';
GO

-- ============================================================================
-- TABLA: Staging_Catalogo
-- Catálogo persistente de datos de referencia por (endpoint, tenant): versión única
-- (sin LoteID), delta por diferencias, provenance AUTO/MANUAL y baja lógica (EsVigente).
-- Fuera de la purga histórica. Mismo layout Value001..Value200 que Staging_GenericData.
-- ============================================================================
IF OBJECT_ID('dbo.Staging_Catalogo', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Staging_Catalogo (
        CatalogoID          BIGINT          IDENTITY(1,1)   NOT NULL,
        EndpointID          INT                             NOT NULL,
        TenantId            VARCHAR(100)                    NOT NULL DEFAULT '',
        ClaveNegocio        NVARCHAR(255)                   NOT NULL,
        HashContenido       VARCHAR(64)                     NULL,
        Origen              VARCHAR(10)                     NOT NULL DEFAULT 'AUTO',
        EsVigente           BIT                             NOT NULL DEFAULT 1,
        UltimoLoteID        BIGINT                          NULL,
        ModificadoPor       NVARCHAR(100)                   NULL,
        FechaPrimera        DATETIME                        NOT NULL DEFAULT GETDATE(),
        FechaUltima         DATETIME                        NOT NULL DEFAULT GETDATE(),
        Value001 NVARCHAR(MAX) NULL, Value002 NVARCHAR(MAX) NULL, Value003 NVARCHAR(MAX) NULL,
        Value004 NVARCHAR(MAX) NULL, Value005 NVARCHAR(MAX) NULL, Value006 NVARCHAR(MAX) NULL,
        Value007 NVARCHAR(MAX) NULL, Value008 NVARCHAR(MAX) NULL, Value009 NVARCHAR(MAX) NULL,
        Value010 NVARCHAR(MAX) NULL, Value011 NVARCHAR(MAX) NULL, Value012 NVARCHAR(MAX) NULL,
        Value013 NVARCHAR(MAX) NULL, Value014 NVARCHAR(MAX) NULL, Value015 NVARCHAR(MAX) NULL,
        Value016 NVARCHAR(MAX) NULL, Value017 NVARCHAR(MAX) NULL, Value018 NVARCHAR(MAX) NULL,
        Value019 NVARCHAR(MAX) NULL, Value020 NVARCHAR(MAX) NULL, Value021 NVARCHAR(MAX) NULL,
        Value022 NVARCHAR(MAX) NULL, Value023 NVARCHAR(MAX) NULL, Value024 NVARCHAR(MAX) NULL,
        Value025 NVARCHAR(MAX) NULL, Value026 NVARCHAR(MAX) NULL, Value027 NVARCHAR(MAX) NULL,
        Value028 NVARCHAR(MAX) NULL, Value029 NVARCHAR(MAX) NULL, Value030 NVARCHAR(MAX) NULL,
        Value031 NVARCHAR(MAX) NULL, Value032 NVARCHAR(MAX) NULL, Value033 NVARCHAR(MAX) NULL,
        Value034 NVARCHAR(MAX) NULL, Value035 NVARCHAR(MAX) NULL, Value036 NVARCHAR(MAX) NULL,
        Value037 NVARCHAR(MAX) NULL, Value038 NVARCHAR(MAX) NULL, Value039 NVARCHAR(MAX) NULL,
        Value040 NVARCHAR(MAX) NULL, Value041 NVARCHAR(MAX) NULL, Value042 NVARCHAR(MAX) NULL,
        Value043 NVARCHAR(MAX) NULL, Value044 NVARCHAR(MAX) NULL, Value045 NVARCHAR(MAX) NULL,
        Value046 NVARCHAR(MAX) NULL, Value047 NVARCHAR(MAX) NULL, Value048 NVARCHAR(MAX) NULL,
        Value049 NVARCHAR(MAX) NULL, Value050 NVARCHAR(MAX) NULL,
        Value051 NVARCHAR(MAX) NULL, Value052 NVARCHAR(MAX) NULL, Value053 NVARCHAR(MAX) NULL, Value054 NVARCHAR(MAX) NULL,
        Value055 NVARCHAR(MAX) NULL, Value056 NVARCHAR(MAX) NULL, Value057 NVARCHAR(MAX) NULL, Value058 NVARCHAR(MAX) NULL,
        Value059 NVARCHAR(MAX) NULL, Value060 NVARCHAR(MAX) NULL, Value061 NVARCHAR(MAX) NULL, Value062 NVARCHAR(MAX) NULL,
        Value063 NVARCHAR(MAX) NULL, Value064 NVARCHAR(MAX) NULL, Value065 NVARCHAR(MAX) NULL, Value066 NVARCHAR(MAX) NULL,
        Value067 NVARCHAR(MAX) NULL, Value068 NVARCHAR(MAX) NULL, Value069 NVARCHAR(MAX) NULL, Value070 NVARCHAR(MAX) NULL,
        Value071 NVARCHAR(MAX) NULL, Value072 NVARCHAR(MAX) NULL, Value073 NVARCHAR(MAX) NULL, Value074 NVARCHAR(MAX) NULL,
        Value075 NVARCHAR(MAX) NULL, Value076 NVARCHAR(MAX) NULL, Value077 NVARCHAR(MAX) NULL, Value078 NVARCHAR(MAX) NULL,
        Value079 NVARCHAR(MAX) NULL, Value080 NVARCHAR(MAX) NULL, Value081 NVARCHAR(MAX) NULL, Value082 NVARCHAR(MAX) NULL,
        Value083 NVARCHAR(MAX) NULL, Value084 NVARCHAR(MAX) NULL, Value085 NVARCHAR(MAX) NULL, Value086 NVARCHAR(MAX) NULL,
        Value087 NVARCHAR(MAX) NULL, Value088 NVARCHAR(MAX) NULL, Value089 NVARCHAR(MAX) NULL, Value090 NVARCHAR(MAX) NULL,
        Value091 NVARCHAR(MAX) NULL, Value092 NVARCHAR(MAX) NULL, Value093 NVARCHAR(MAX) NULL, Value094 NVARCHAR(MAX) NULL,
        Value095 NVARCHAR(MAX) NULL, Value096 NVARCHAR(MAX) NULL, Value097 NVARCHAR(MAX) NULL, Value098 NVARCHAR(MAX) NULL,
        Value099 NVARCHAR(MAX) NULL, Value100 NVARCHAR(MAX) NULL, Value101 NVARCHAR(MAX) NULL, Value102 NVARCHAR(MAX) NULL,
        Value103 NVARCHAR(MAX) NULL, Value104 NVARCHAR(MAX) NULL, Value105 NVARCHAR(MAX) NULL, Value106 NVARCHAR(MAX) NULL,
        Value107 NVARCHAR(MAX) NULL, Value108 NVARCHAR(MAX) NULL, Value109 NVARCHAR(MAX) NULL, Value110 NVARCHAR(MAX) NULL,
        Value111 NVARCHAR(MAX) NULL, Value112 NVARCHAR(MAX) NULL, Value113 NVARCHAR(MAX) NULL, Value114 NVARCHAR(MAX) NULL,
        Value115 NVARCHAR(MAX) NULL, Value116 NVARCHAR(MAX) NULL, Value117 NVARCHAR(MAX) NULL, Value118 NVARCHAR(MAX) NULL,
        Value119 NVARCHAR(MAX) NULL, Value120 NVARCHAR(MAX) NULL, Value121 NVARCHAR(MAX) NULL, Value122 NVARCHAR(MAX) NULL,
        Value123 NVARCHAR(MAX) NULL, Value124 NVARCHAR(MAX) NULL, Value125 NVARCHAR(MAX) NULL, Value126 NVARCHAR(MAX) NULL,
        Value127 NVARCHAR(MAX) NULL, Value128 NVARCHAR(MAX) NULL, Value129 NVARCHAR(MAX) NULL, Value130 NVARCHAR(MAX) NULL,
        Value131 NVARCHAR(MAX) NULL, Value132 NVARCHAR(MAX) NULL, Value133 NVARCHAR(MAX) NULL, Value134 NVARCHAR(MAX) NULL,
        Value135 NVARCHAR(MAX) NULL, Value136 NVARCHAR(MAX) NULL, Value137 NVARCHAR(MAX) NULL, Value138 NVARCHAR(MAX) NULL,
        Value139 NVARCHAR(MAX) NULL, Value140 NVARCHAR(MAX) NULL, Value141 NVARCHAR(MAX) NULL, Value142 NVARCHAR(MAX) NULL,
        Value143 NVARCHAR(MAX) NULL, Value144 NVARCHAR(MAX) NULL, Value145 NVARCHAR(MAX) NULL, Value146 NVARCHAR(MAX) NULL,
        Value147 NVARCHAR(MAX) NULL, Value148 NVARCHAR(MAX) NULL, Value149 NVARCHAR(MAX) NULL, Value150 NVARCHAR(MAX) NULL,
        Value151 NVARCHAR(MAX) NULL, Value152 NVARCHAR(MAX) NULL, Value153 NVARCHAR(MAX) NULL, Value154 NVARCHAR(MAX) NULL,
        Value155 NVARCHAR(MAX) NULL, Value156 NVARCHAR(MAX) NULL, Value157 NVARCHAR(MAX) NULL, Value158 NVARCHAR(MAX) NULL,
        Value159 NVARCHAR(MAX) NULL, Value160 NVARCHAR(MAX) NULL, Value161 NVARCHAR(MAX) NULL, Value162 NVARCHAR(MAX) NULL,
        Value163 NVARCHAR(MAX) NULL, Value164 NVARCHAR(MAX) NULL, Value165 NVARCHAR(MAX) NULL, Value166 NVARCHAR(MAX) NULL,
        Value167 NVARCHAR(MAX) NULL, Value168 NVARCHAR(MAX) NULL, Value169 NVARCHAR(MAX) NULL, Value170 NVARCHAR(MAX) NULL,
        Value171 NVARCHAR(MAX) NULL, Value172 NVARCHAR(MAX) NULL, Value173 NVARCHAR(MAX) NULL, Value174 NVARCHAR(MAX) NULL,
        Value175 NVARCHAR(MAX) NULL, Value176 NVARCHAR(MAX) NULL, Value177 NVARCHAR(MAX) NULL, Value178 NVARCHAR(MAX) NULL,
        Value179 NVARCHAR(MAX) NULL, Value180 NVARCHAR(MAX) NULL, Value181 NVARCHAR(MAX) NULL, Value182 NVARCHAR(MAX) NULL,
        Value183 NVARCHAR(MAX) NULL, Value184 NVARCHAR(MAX) NULL, Value185 NVARCHAR(MAX) NULL, Value186 NVARCHAR(MAX) NULL,
        Value187 NVARCHAR(MAX) NULL, Value188 NVARCHAR(MAX) NULL, Value189 NVARCHAR(MAX) NULL, Value190 NVARCHAR(MAX) NULL,
        Value191 NVARCHAR(MAX) NULL, Value192 NVARCHAR(MAX) NULL, Value193 NVARCHAR(MAX) NULL, Value194 NVARCHAR(MAX) NULL,
        Value195 NVARCHAR(MAX) NULL, Value196 NVARCHAR(MAX) NULL, Value197 NVARCHAR(MAX) NULL, Value198 NVARCHAR(MAX) NULL,
        Value199 NVARCHAR(MAX) NULL, Value200 NVARCHAR(MAX) NULL,

        CONSTRAINT PK_StagingCatalogo       PRIMARY KEY CLUSTERED (CatalogoID),
        CONSTRAINT UQ_Catalogo_Clave        UNIQUE (EndpointID, TenantId, ClaveNegocio)
    );
    CREATE NONCLUSTERED INDEX IX_Catalogo_Endpoint
        ON dbo.Staging_Catalogo (EndpointID, TenantId, EsVigente);
    PRINT '[OK] Staging_Catalogo creada.';
END
ELSE PRINT '[SKIP] Staging_Catalogo ya existe.';
GO

-- ============================================================================
-- TABLA: Config_CatalogoDominios
--   Diccionario configurable de dominios de traducción de códigos (token xlate:).
--   Cada dominio agrupa las equivalencias de un concepto de referencia. Agregar un
--   dominio nuevo es una fila, no código; el motor ramifica sobre datos (nunca el Codigo).
-- ============================================================================
IF OBJECT_ID('dbo.Config_CatalogoDominios', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_CatalogoDominios (
        DominioID           INT             IDENTITY(1,1)   NOT NULL,
        Codigo              VARCHAR(50)                     NOT NULL,
        Nombre              VARCHAR(100)                    NOT NULL,
        Descripcion         VARCHAR(255)                    NULL,
        CONSTRAINT PK_ConfigCatalogoDominios PRIMARY KEY CLUSTERED (DominioID),
        CONSTRAINT UQ_CatalogoDominio_Codigo UNIQUE (Codigo)
    );
    PRINT '[OK] Config_CatalogoDominios creada.';
END
ELSE PRINT '[SKIP] Config_CatalogoDominios ya existe.';
GO

-- Semilla del diccionario de dominios (idempotente por Codigo).
SET IDENTITY_INSERT dbo.Config_CatalogoDominios ON;
IF NOT EXISTS (SELECT 1 FROM dbo.Config_CatalogoDominios WHERE Codigo='documentType')
    INSERT INTO dbo.Config_CatalogoDominios (DominioID, Codigo, Nombre, Descripcion)
    VALUES (1, 'documentType', 'Tipo de documento', 'Traducción del tipo de documento de identidad (idType/idCountry).');
IF NOT EXISTS (SELECT 1 FROM dbo.Config_CatalogoDominios WHERE Codigo='maritalStatus')
    INSERT INTO dbo.Config_CatalogoDominios (DominioID, Codigo, Nombre, Descripcion)
    VALUES (2, 'maritalStatus', 'Estado civil', 'Traducción del estado civil al id del proveedor.');
IF NOT EXISTS (SELECT 1 FROM dbo.Config_CatalogoDominios WHERE Codigo='addressType')
    INSERT INTO dbo.Config_CatalogoDominios (DominioID, Codigo, Nombre, Descripcion)
    VALUES (3, 'addressType', 'Tipo de dirección', 'Traducción del tipo de dirección.');
IF NOT EXISTS (SELECT 1 FROM dbo.Config_CatalogoDominios WHERE Codigo='relationshipType')
    INSERT INTO dbo.Config_CatalogoDominios (DominioID, Codigo, Nombre, Descripcion)
    VALUES (4, 'relationshipType', 'Tipo de relación', 'Traducción del tipo de relación/contacto.');
IF NOT EXISTS (SELECT 1 FROM dbo.Config_CatalogoDominios WHERE Codigo='educationType')
    INSERT INTO dbo.Config_CatalogoDominios (DominioID, Codigo, Nombre, Descripcion)
    VALUES (5, 'educationType', 'Tipo de estudio', 'Traducción del tipo de estudio/educación.');
IF NOT EXISTS (SELECT 1 FROM dbo.Config_CatalogoDominios WHERE Codigo='positionType')
    INSERT INTO dbo.Config_CatalogoDominios (DominioID, Codigo, Nombre, Descripcion)
    VALUES (6, 'positionType', 'Tipo de puesto', 'Traducción del tipo de puesto/posición.');
IF NOT EXISTS (SELECT 1 FROM dbo.Config_CatalogoDominios WHERE Codigo='country')
    INSERT INTO dbo.Config_CatalogoDominios (DominioID, Codigo, Nombre, Descripcion)
    VALUES (7, 'country', 'País', 'Traducción del país (idCountry).');
SET IDENTITY_INSERT dbo.Config_CatalogoDominios OFF;
GO

-- ============================================================================
-- TABLA: Config_CodigoEquivalencias
--   Crosswalk de traducción de códigos: CodigoOrigen crudo del origen → ValorDestino
--   del proveedor (Visma), tenant-scoped (TenantId = tenant destino) y referenciado a
--   Config_CatalogoDominios. Clave de resolución (TenantId, DominioID, CampoLogico,
--   CodigoOrigen): el caso bidimensional (documento) usa DOS filas con distinto
--   CampoLogico (idType/idCountry) desde el mismo CodigoOrigen. Provenance AUTO/MANUAL.
-- ============================================================================
IF OBJECT_ID('dbo.Config_CodigoEquivalencias', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_CodigoEquivalencias (
        EquivalenciaID      INT             IDENTITY(1,1)   NOT NULL,
        TenantId            VARCHAR(100)                    NOT NULL DEFAULT '',
        DominioID           INT                             NOT NULL,
        CampoLogico         VARCHAR(100)                    NOT NULL,
        CodigoOrigen        NVARCHAR(255)                   NOT NULL DEFAULT '',
        ValorDestino        NVARCHAR(255)                   NOT NULL,
        EndpointIDDestino   INT                             NULL,
        Origen              VARCHAR(10)                     NOT NULL DEFAULT 'MANUAL',
        EsVigente           BIT                             NOT NULL DEFAULT 1,
        ModificadoPor       NVARCHAR(100)                   NULL,
        FechaCreacion       DATETIME                        NOT NULL DEFAULT GETDATE(),
        FechaModificacion   DATETIME                        NOT NULL DEFAULT GETDATE(),
        CONSTRAINT PK_ConfigCodigoEquivalencias PRIMARY KEY CLUSTERED (EquivalenciaID),
        CONSTRAINT UQ_CodigoEquivalencia_Clave  UNIQUE (TenantId, DominioID, CampoLogico, CodigoOrigen)
    );
    CREATE NONCLUSTERED INDEX IX_CodigoEquivalencias_Tenant
        ON dbo.Config_CodigoEquivalencias (TenantId, DominioID, EsVigente);
    PRINT '[OK] Config_CodigoEquivalencias creada.';
END
ELSE PRINT '[SKIP] Config_CodigoEquivalencias ya existe.';
GO

-- ============================================================================
-- TABLA: Outbound_PayloadQueue
-- Cola de payloads JSON pendientes de envío a sistemas destino.
-- El motor de outbound lee esta tabla y ejecuta los HTTP calls.
-- ============================================================================
IF OBJECT_ID('dbo.Outbound_PayloadQueue', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Outbound_PayloadQueue (
        OutboundID          BIGINT          IDENTITY(1,1)   NOT NULL,
        LoteID              BIGINT                          NOT NULL,
        InterfaceID         INT                             NOT NULL,
        EndpointID_Destino  INT                             NOT NULL,
        PayloadJSON         NVARCHAR(MAX)                   NOT NULL,
        -- PENDIENTE | EN_PROCESO | ENVIADO | ERROR | REINTENTO
        Estado              VARCHAR(30)                     NOT NULL DEFAULT 'PENDIENTE',
        Intentos            INT                             NOT NULL DEFAULT 0,
        HTTP_StatusCode     INT                             NULL,
        RespuestaDestino    NVARCHAR(MAX)                   NULL,
        DetalleError        NVARCHAR(MAX)                   NULL,
        FechaCreacion       DATETIME                        NOT NULL DEFAULT GETDATE(),
        FechaEnvio          DATETIME                        NULL,
        PathVariables       NVARCHAR(MAX)                   NULL,

        CONSTRAINT PK_OutboundPayloadQueue  PRIMARY KEY CLUSTERED (OutboundID),
        CONSTRAINT FK_Outbound_Endpoint     FOREIGN KEY (EndpointID_Destino)
            REFERENCES dbo.Config_Endpoints(EndpointID),
        CONSTRAINT FK_Outbound_Interface    FOREIGN KEY (InterfaceID)
            REFERENCES dbo.Config_Interfaces(InterfaceID)
    );
    CREATE NONCLUSTERED INDEX IX_Outbound_Estado
        ON dbo.Outbound_PayloadQueue (Estado, FechaCreacion);
    PRINT '[OK] Outbound_PayloadQueue creada.';
END
ELSE PRINT '[SKIP] Outbound_PayloadQueue ya existe.';
GO

-- ============================================================================
-- TABLA: Log_ExecutionBatches
-- Un registro por ejecución de interfaz (lote/batch).
-- Registra el estado global, duración y total de registros procesados.
-- ============================================================================
IF OBJECT_ID('dbo.Log_ExecutionBatches', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Log_ExecutionBatches (
        LoteID                      BIGINT          IDENTITY(10001,1)   NOT NULL,
        InterfaceID                 INT                                 NULL,
        EndpointID                  INT                                 NULL,
        SistemaOrigen               VARCHAR(100)                        NOT NULL,
        NombreInterface             VARCHAR(100)                        NOT NULL,
        -- EN_PROCESO | COMPLETADO | CON_ERRORES | FALLIDO
        Estado                      VARCHAR(30)                         NOT NULL DEFAULT 'EN_PROCESO',
        FechaInicio                 DATETIME                            NOT NULL DEFAULT GETDATE(),
        FechaFin                    DATETIME                            NULL,
        TiempoTotal_Ms              INT                                 NULL,
        TotalRegistrosProcesados    INT                                 NOT NULL DEFAULT 0,
        HostEjecucion               VARCHAR(100)                        NULL,
        UsuarioEjecucion            VARCHAR(100)                        NULL,
        -- 'SIMULACIÓN' cuando el disparo manual pidió dry-run; NULL en corridas en firme.
        ModoEjecucion               VARCHAR(30)                         NULL,
        MensajeErrorGeneral         NVARCHAR(MAX)                       NULL,

        CONSTRAINT PK_LogExecutionBatches   PRIMARY KEY CLUSTERED (LoteID),
        CONSTRAINT FK_Batch_Interface       FOREIGN KEY (InterfaceID)
            REFERENCES dbo.Config_Interfaces(InterfaceID),
        CONSTRAINT FK_Batch_Endpoint        FOREIGN KEY (EndpointID)
            REFERENCES dbo.Config_Endpoints(EndpointID)
    );
    PRINT '[OK] Log_ExecutionBatches creada.';
END
ELSE PRINT '[SKIP] Log_ExecutionBatches ya existe.';
GO

-- ============================================================================
-- TABLA: Log_ExecutionSteps
-- Un registro por paso dentro de un lote. Granularidad a nivel de step.
-- Registra HTTP status, duración y detalles de error por paso.
-- ============================================================================
IF OBJECT_ID('dbo.Log_ExecutionSteps', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Log_ExecutionSteps (
        StepID              BIGINT          IDENTITY(1,1)   NOT NULL,
        LoteID              BIGINT                          NOT NULL,
        PasoNumero          INT                             NOT NULL,
        NombrePaso          VARCHAR(100)                    NOT NULL,
        -- INICIADO | EXITO | ERROR | OMITIDO
        EstadoPaso          VARCHAR(30)                     NOT NULL DEFAULT 'INICIADO',
        FechaInicio         DATETIME                        NOT NULL DEFAULT GETDATE(),
        FechaFin            DATETIME                        NULL,
        Duracion_Ms         INT                             NULL,
        RegistrosAfectados  INT                             NOT NULL DEFAULT 0,
        HTTP_StatusCode     INT                             NULL,
        ContextoPayload     NVARCHAR(MAX)                   NULL,
        DetalleError        NVARCHAR(MAX)                   NULL,
        FechaCreacion       DATETIME                        NOT NULL DEFAULT GETDATE(),

        CONSTRAINT PK_LogExecutionSteps     PRIMARY KEY CLUSTERED (StepID),
        CONSTRAINT FK_Steps_Batch           FOREIGN KEY (LoteID)
            REFERENCES dbo.Log_ExecutionBatches(LoteID)
    );
    CREATE NONCLUSTERED INDEX IX_LogSteps_LoteID
        ON dbo.Log_ExecutionSteps (LoteID, PasoNumero);
    PRINT '[OK] Log_ExecutionSteps creada.';
END
ELSE PRINT '[SKIP] Log_ExecutionSteps ya existe.';
GO

-- ============================================================================
-- TABLA: Log_PaginacionInbound
-- Registro granular de progreso de paginación.
-- Permite monitoreo en tiempo real y reanudación de lotes interrumpidos.
-- ============================================================================
IF OBJECT_ID('dbo.Log_PaginacionInbound', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Log_PaginacionInbound (
        PaginacionID        BIGINT          IDENTITY(1,1)   NOT NULL,
        LoteID              BIGINT                          NOT NULL,
        EndpointID          INT                             NOT NULL,
        NumeroPagina        INT                             NOT NULL,
        TotalPaginas        INT                             NULL,
        TotalRegistros      INT                             NULL,
        RegistrosPagina     INT                             NOT NULL DEFAULT 0,
        -- EN_PROCESO | COMPLETADO | ERROR | REINTENTO
        Estado              VARCHAR(30)                     NOT NULL DEFAULT 'EN_PROCESO',
        HTTP_StatusCode     INT                             NULL,
        DetalleError        NVARCHAR(MAX)                   NULL,
        FechaInicio         DATETIME                        NULL,
        FechaFin            DATETIME                        NULL,
        Duracion_Ms         INT                             NULL,

        CONSTRAINT PK_LogPaginacion         PRIMARY KEY CLUSTERED (PaginacionID),
        CONSTRAINT FK_Paginacion_Lote       FOREIGN KEY (LoteID)
            REFERENCES dbo.Log_ExecutionBatches(LoteID),
        CONSTRAINT FK_Paginacion_Endpoint   FOREIGN KEY (EndpointID)
            REFERENCES dbo.Config_Endpoints(EndpointID)
    );
    CREATE NONCLUSTERED INDEX IX_LogPaginacion_LoteID
        ON dbo.Log_PaginacionInbound (LoteID, NumeroPagina)
        INCLUDE (Estado, RegistrosPagina);
    PRINT '[OK] Log_PaginacionInbound creada.';
END
ELSE PRINT '[SKIP] Log_PaginacionInbound ya existe.';
GO

-- ============================================================================
-- TABLA: Log_ReconciliacionDetalle
-- Ledger por entidad procesada en cada paso Reconcile (codigo C1..C7, accion,
-- clave de negocio y motivo legible para el drill-down del Monitor).
-- ============================================================================
IF OBJECT_ID('dbo.Log_ReconciliacionDetalle', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Log_ReconciliacionDetalle (
        DetalleID          BIGINT          IDENTITY(1,1)   NOT NULL,
        LoteID             BIGINT                          NOT NULL,
        InterfaceID        INT                             NOT NULL,
        ReconciliacionID   INT                             NOT NULL,
        ClaveNegocio       NVARCHAR(400)                   NULL,
        ClaveNormalizada   NVARCHAR(400)                   NULL,
        Codigo             VARCHAR(10)                     NOT NULL,
        Accion             VARCHAR(20)                     NOT NULL,
        EndpointID_Destino INT                             NULL,
        Motivo             NVARCHAR(500)                   NULL,
        FechaCreacion      DATETIME                        NOT NULL DEFAULT GETDATE(),

        CONSTRAINT PK_LogReconDetalle  PRIMARY KEY CLUSTERED (DetalleID),
        CONSTRAINT FK_ReconDetalle_Lote FOREIGN KEY (LoteID)
            REFERENCES dbo.Log_ExecutionBatches(LoteID)
    );
    CREATE NONCLUSTERED INDEX IX_LogReconDetalle_LoteID
        ON dbo.Log_ReconciliacionDetalle (LoteID)
        INCLUDE (Codigo, Accion, ReconciliacionID);
    PRINT '[OK] Log_ReconciliacionDetalle creada.';
END
ELSE PRINT '[SKIP] Log_ReconciliacionDetalle ya existe.';
GO

-- ============================================================================
-- Variables y políticas F3 (sin migrar configuración de interfaces).
IF OBJECT_ID('dbo.Config_InterfaceVariables','U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_InterfaceVariables (
        InterfaceVariableID INT IDENTITY(1,1) PRIMARY KEY,
        InterfaceID INT NOT NULL,
        Nombre VARCHAR(100) COLLATE Latin1_General_100_CI_AS NOT NULL,
        EndpointIDOrigen INT NOT NULL,
        CampoOrigen VARCHAR(150) NOT NULL,
        CampoFiltro VARCHAR(150) NOT NULL,
        ParametroCorrelacion VARCHAR(100) NOT NULL,
        TipoDato VARCHAR(10) NOT NULL DEFAULT 'INTEGER' CHECK (TipoDato IN ('INTEGER','STRING')),
        EndpointIDFallback INT NULL,
        CampoCorrelacionFallback VARCHAR(150) NULL,
        RutaRespuestaFallback VARCHAR(500) NULL,
        EsActivo BIT NOT NULL DEFAULT 1,
        UNIQUE (InterfaceID, Nombre),
        FOREIGN KEY (InterfaceID) REFERENCES dbo.Config_Interfaces(InterfaceID) ON DELETE CASCADE
    );
END
IF OBJECT_ID('dbo.Config_TransformMappings','U') IS NOT NULL AND COL_LENGTH('dbo.Config_TransformMappings','ExigirEquivalencia') IS NULL
    ALTER TABLE dbo.Config_TransformMappings ADD ExigirEquivalencia BIT NOT NULL DEFAULT 0;
IF OBJECT_ID('dbo.Config_TransformMappings','U') IS NOT NULL AND COL_LENGTH('dbo.Config_TransformMappings','TratamientoVacio') IS NULL
    ALTER TABLE dbo.Config_TransformMappings ADD TratamientoVacio VARCHAR(10) NOT NULL DEFAULT 'LEGACY';
GO

-- Validación y auditoría de despachos (idempotente para bases existentes).
IF OBJECT_ID('dbo.Config_TransformMappings','U') IS NOT NULL AND COL_LENGTH('dbo.Config_TransformMappings','EsObligatorio') IS NULL
    ALTER TABLE dbo.Config_TransformMappings ADD EsObligatorio BIT NOT NULL DEFAULT 0;
IF COL_LENGTH('dbo.Config_InterfaceSteps','RequiereReconciliacionID') IS NULL
    ALTER TABLE dbo.Config_InterfaceSteps ADD RequiereReconciliacionID INT NULL;
IF OBJECT_ID('dbo.Config_ReconciliacionCampos','U') IS NOT NULL AND COL_LENGTH('dbo.Config_ReconciliacionCampos','Normalizacion') IS NULL
    ALTER TABLE dbo.Config_ReconciliacionCampos ADD Normalizacion NVARCHAR(20) NULL;
IF COL_LENGTH('dbo.Outbound_PayloadQueue','MotivoBloqueo') IS NULL
    ALTER TABLE dbo.Outbound_PayloadQueue ADD MotivoBloqueo NVARCHAR(500) NULL;
IF COL_LENGTH('dbo.Outbound_PayloadQueue','FechaBloqueo') IS NULL
    ALTER TABLE dbo.Outbound_PayloadQueue ADD FechaBloqueo DATETIME2 NULL;
IF COL_LENGTH('dbo.Log_ExecutionSteps','BloqueosValidacion') IS NULL
    ALTER TABLE dbo.Log_ExecutionSteps ADD BloqueosValidacion INT NULL;
IF OBJECT_ID('dbo.Log_OutboundDespachos','U') IS NULL
    CREATE TABLE dbo.Log_OutboundDespachos (
        DespachoID BIGINT IDENTITY(1,1) PRIMARY KEY,
        LoteID_Ejecucion BIGINT NOT NULL, StepID BIGINT NULL,
        OutboundID BIGINT NOT NULL, LoteID_Origen BIGINT NOT NULL,
        EndpointID_Destino INT NOT NULL, FechaInicio DATETIME2 NOT NULL,
        FechaFin DATETIME2 NULL, Resultado VARCHAR(20) NOT NULL DEFAULT 'INICIADO',
        HTTP_StatusCode INT NULL, Detalle NVARCHAR(500) NULL
    );
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.Log_OutboundDespachos') AND name='IX_Despachos_Lote')
    CREATE INDEX IX_Despachos_Lote ON dbo.Log_OutboundDespachos(LoteID_Ejecucion, StepID);
GO

-- TABLA: Schema_Version
-- Control de versiones del schema. Permite migraciones incrementales.
-- ============================================================================
IF OBJECT_ID('dbo.Schema_Version', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Schema_Version (
        VersionID       INT             IDENTITY(1,1)   NOT NULL,
        Version         VARCHAR(20)                     NOT NULL,
        Descripcion     VARCHAR(255)                    NULL,
        FechaAplicacion DATETIME                        NOT NULL DEFAULT GETDATE(),
        CONSTRAINT PK_SchemaVersion PRIMARY KEY CLUSTERED (VersionID)
    );
    INSERT INTO dbo.Schema_Version (Version, Descripcion)
    VALUES ('1.0.0', 'Schema inicial IntegraRH');
    PRINT '[OK] Schema_Version creada.';
END
ELSE PRINT '[SKIP] Schema_Version ya existe.';
GO

-- ============================================================================
-- VISTAS
-- ============================================================================

-- Vista: interfaces listas para ejecutar ahora
CREATE OR ALTER VIEW dbo.vw_InterfacesPendientes AS
SELECT
    InterfaceID,
    NombreInterface,
    TipoUnidadTiempo,
    IntervaloTiempo,
    UltimaEjecucion,
    ProximaEjecucion,
    DATEDIFF(MINUTE, ISNULL(ProximaEjecucion, GETDATE()), GETDATE()) AS MinutosAtrasado
FROM dbo.Config_Interfaces
WHERE EsActivo = 1
  AND (ProximaEjecucion IS NULL OR GETDATE() >= ProximaEjecucion)
  AND (EjecutandoPor IS NULL OR LeaseHasta < GETUTCDATE())  -- reserva de trabajo (§10.6), LeaseHasta en UTC
  AND CAST(GETDATE() AS TIME)
      BETWEEN ISNULL(HoraInicio, '00:00:00')
          AND ISNULL(HoraFinPermitida, '23:59:59');
GO
PRINT '[OK] vw_InterfacesPendientes creada.';

-- Vista: monitor de ejecuciones (batches + steps)
CREATE OR ALTER VIEW dbo.vw_Monitor_Ejecuciones AS
SELECT
    b.LoteID,
    b.NombreInterface,
    b.SistemaOrigen,
    b.Estado            AS EstadoLote,
    b.FechaInicio       AS InicioLote,
    b.TiempoTotal_Ms    AS DuracionTotal_Ms,
    b.TotalRegistrosProcesados,
    b.HostEjecucion,
    s.PasoNumero,
    s.NombrePaso,
    s.EstadoPaso,
    s.Duracion_Ms       AS DuracionPaso_Ms,
    s.RegistrosAfectados,
    s.HTTP_StatusCode,
    s.DetalleError
FROM dbo.Log_ExecutionBatches b
INNER JOIN dbo.Log_ExecutionSteps s ON b.LoteID = s.LoteID;
GO
PRINT '[OK] vw_Monitor_Ejecuciones creada.';

PRINT '';
PRINT '=======================================================================';
PRINT ' Schema INTEGRARH_DEV creado correctamente.';
PRINT ' Fin: ' + CONVERT(VARCHAR(30), GETDATE(), 120);
PRINT '=======================================================================';
GO
