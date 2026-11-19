/*
================================================================================
  IntegraRH - Schema SQL Server COMPLETO (Entorno de Desarrollo / Diseño)
  Base de datos: IntegraRH
  Versión schema: 2.0  (incluye Tenants, modo incremental, auto-mapeo, bootstrap)
  Generado: 2026-10-02

  QUÉ ES ESTE ARCHIVO
    Script único e idempotente que crea desde cero la base de datos IntegraRH
    en SQL Server, con TODAS las tablas, datos de configuración de ejemplo,
    vistas de apoyo y stored procedures de CONFIGURACIÓN y CONSULTA.

  ARQUITECTURA (IMPORTANTE)
    La lógica de PROCESAMIENTO (orquestación, paginación, autenticación,
    detección incremental, sincronización de tenants, refresh de tokens) vive
    en el motor C# (IntegraRH.Engine.exe), NO en stored procedures.
    SQL Server se usa como entorno de DISEÑO: aquí se configuran y prueban las
    integraciones; luego la configuración se exporta a un archivo SQLite
    (integrarh.db) que acompaña al ejecutable distribuido al cliente.

    Por eso este script NO contiene SPs que ejecuten las APIs. Los SPs incluidos
    son helpers de configuración (alta de endpoints, mappings, interfaces) y de
    consulta (estado de lotes, novedades, tokens).

  ORDEN DE EJECUCIÓN
    1. Crear base IntegraRH
    2. Tablas (Config_*, Staging_*, Outbound_*, Log_*, Schema_Version)
    3. Vistas (vw_*)
    4. Stored procedures de configuración/consulta (usp_Cfg_*, usp_Qry_*)
    5. Datos de configuración de ejemplo (GeoVictoria, SF Sandbox, Visma)

  CONVENCIÓN DE NOMBRES
    Config_*   configuración del framework
    Staging_*  datos crudos recibidos de APIs inbound (+ estado incremental)
    Outbound_* cola de payloads a enviar a APIs destino
    Log_*      auditoría de ejecuciones
    vw_*       vistas de apoyo
    usp_Cfg_*  SPs de configuración (alta/baja/modificación)
    usp_Qry_*  SPs de consulta (solo lectura)
================================================================================
*/

USE [master];
GO

IF DB_ID('IntegraRH') IS NULL
BEGIN
    CREATE DATABASE [IntegraRH];
    PRINT 'Base de datos IntegraRH creada.';
END
ELSE
    PRINT 'Base de datos IntegraRH ya existe.';
GO

USE [IntegraRH];
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

PRINT '=======================================================================';
PRINT ' IntegraRH - Schema v2.0';
PRINT ' Inicio: ' + CONVERT(VARCHAR(30), GETDATE(), 120);
PRINT '=======================================================================';
GO

-- ============================================================================
-- Config_Authentication
--   Credenciales por sistema externo. TipoAuth define el flujo:
--     BASIC              Username + Password -> header Basic
--     API_KEY            ApiKey en header (ver Config_AuthParams)
--     OAUTH_CLIENT_CRED  login OAuth / password grant -> token (GeoVictoria, Visma)
--     OAUTH_SAML_BEARER  certificado X.509 + SAML Assertion -> token (SF Prod)
-- ============================================================================
IF OBJECT_ID('dbo.Config_Authentication','U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_Authentication (
        AuthID                  INT            IDENTITY(1,1) NOT NULL,
        SistemaOrigen           VARCHAR(100)                 NOT NULL,
        TipoAuth                VARCHAR(30)                  NOT NULL,
        AuthURL                 VARCHAR(500)                 NULL,
        MetodoHTTP              VARCHAR(10)                  NOT NULL CONSTRAINT DF_Auth_Metodo DEFAULT 'POST',
        ApiKey                  VARCHAR(255)                 NULL,
        ApiSecret               VARCHAR(255)                 NULL,
        Username                VARCHAR(150)                 NULL,
        Password                VARCHAR(255)                 NULL,  -- texto plano en DEV; en prod usar Always Encrypted / Key Vault
        CompanyId               VARCHAR(150)                 NULL,
        ClientId                VARCHAR(255)                 NULL,
        OAuthGrantType          VARCHAR(80)                  NULL,  -- client_credentials | password | saml2_bearer
        JSON_Path_Token         VARCHAR(150)                 NULL,  -- ej: $.access_token, $.token
        TokenActual             NVARCHAR(MAX)                NULL,
        FechaExpiracionToken    DATETIME                     NULL,
        EsActivo                BIT                          NOT NULL CONSTRAINT DF_Auth_Activo DEFAULT 1,
        FechaCreacion           DATETIME                     NOT NULL CONSTRAINT DF_Auth_FCrea DEFAULT GETDATE(),
        FechaActualizacion      DATETIME                     NULL,
        CONSTRAINT PK_ConfigAuthentication PRIMARY KEY CLUSTERED (AuthID),
        CONSTRAINT UQ_Auth_SistemaOrigen   UNIQUE (SistemaOrigen)
    );
    PRINT '[OK] Config_Authentication';
END
GO

-- ============================================================================
-- Config_AuthParams
--   Parámetros extendidos de auth (clave-valor por AuthID). Permite configurar
--   cualquier flujo sin cambiar el schema. Nombres usados por el motor:
--     API_KEY:            KeyHeaderName, KeyPrefix
--     OAUTH_SAML_BEARER:  CertificadoPath, CertPassphrase (sensible),
--                         AssertionUserId, AssertionExpSeconds, TokenExpSeconds
--     OAUTH login custom: BodyFormat (form|json), UserFieldName, PassFieldName,
--                         IncludeGrantType, MargenExpSeconds, Scope
--     Azure APIM:         SubscriptionKey (sensible), SubscriptionKeyHeader
--     Multi-tenant:       TenantHeader (default X-Tenant-Id),
--                         TenantCodePath, TenantNamePath (para SYNC_TENANTS)
-- ============================================================================
IF OBJECT_ID('dbo.Config_AuthParams','U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_AuthParams (
        AuthParamID         INT            IDENTITY(1,1) NOT NULL,
        AuthID              INT                          NOT NULL,
        ParamNombre         VARCHAR(100)                 NOT NULL,
        ParamValor          NVARCHAR(MAX)                NULL,
        EsSensible          BIT                          NOT NULL CONSTRAINT DF_AuthParam_Sens DEFAULT 0,
        EsActivo            BIT                          NOT NULL CONSTRAINT DF_AuthParam_Activo DEFAULT 1,
        FechaCreacion       DATETIME                     NOT NULL CONSTRAINT DF_AuthParam_FCrea DEFAULT GETDATE(),
        FechaActualizacion  DATETIME                     NULL,
        CONSTRAINT PK_ConfigAuthParams PRIMARY KEY CLUSTERED (AuthParamID),
        CONSTRAINT UQ_AuthParam        UNIQUE (AuthID, ParamNombre),
        CONSTRAINT FK_AuthParams_Auth  FOREIGN KEY (AuthID)
            REFERENCES dbo.Config_Authentication(AuthID) ON DELETE CASCADE
    );
    PRINT '[OK] Config_AuthParams';
END
GO

-- ============================================================================
-- Config_Tenants
--   Catálogo de tenants (empresas) por sistema multi-tenant (ej: Visma).
--   Se sincroniza desde la API del proveedor mediante el paso SYNC_TENANTS.
--   Sirve para saber qué TenantId asignar a cada paso de interfaz.
-- ============================================================================
IF OBJECT_ID('dbo.Config_Tenants','U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_Tenants (
        TenantID            INT            IDENTITY(1,1) NOT NULL,
        AuthID              INT                          NOT NULL,
        TenantCode          VARCHAR(100)                 NOT NULL,  -- valor que viaja en el header X-Tenant-Id
        NombreTenant        VARCHAR(200)                 NULL,
        EsActivo            BIT                          NOT NULL CONSTRAINT DF_Tenant_Activo DEFAULT 1,
        FechaSincronizacion DATETIME                     NULL,
        FechaCreacion       DATETIME                     NOT NULL CONSTRAINT DF_Tenant_FCrea DEFAULT GETDATE(),
        CONSTRAINT PK_ConfigTenants  PRIMARY KEY CLUSTERED (TenantID),
        CONSTRAINT UQ_Tenant         UNIQUE (AuthID, TenantCode),
        CONSTRAINT FK_Tenant_Auth    FOREIGN KEY (AuthID)
            REFERENCES dbo.Config_Authentication(AuthID) ON DELETE CASCADE
    );
    PRINT '[OK] Config_Tenants';
END
GO

-- ============================================================================
-- Config_Endpoints
--   Define cada API endpoint invocable (URL, método, paginación, staging).
--   El endpoint se define UNA sola vez; el tenant con el que se ejecuta vive
--   en Config_InterfaceSteps.TenantId (no se duplican endpoints por tenant).
-- ============================================================================
IF OBJECT_ID('dbo.Config_Endpoints','U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_Endpoints (
        EndpointID              INT            IDENTITY(1,1) NOT NULL,
        SistemaOrigen           VARCHAR(100)                 NOT NULL,
        AuthID                  INT                          NULL,
        NombreEndpoint          VARCHAR(100)                 NOT NULL,
        URL_Base                VARCHAR(255)                 NOT NULL,
        RutaEndpoint            VARCHAR(255)                 NOT NULL,
        MetodoHTTP              VARCHAR(10)                  NOT NULL CONSTRAINT DF_Ep_Metodo DEFAULT 'GET',
        TablaStagingDestino     VARCHAR(128)                 NOT NULL CONSTRAINT DF_Ep_Staging DEFAULT 'Staging_GenericData',
        SinApi                  BIT                          NOT NULL CONSTRAINT DF_Ep_SinApi DEFAULT 0,
        TipoBody                VARCHAR(20)                  NOT NULL CONSTRAINT DF_Ep_TipoBody DEFAULT 'NONE',
        BodyTemplate            NVARCHAR(MAX)                NULL,
        PreRequestScript        VARCHAR(255)                 NULL,
        PostRequestScript       VARCHAR(255)                 NULL,
        TenantCode              VARCHAR(100)                 NULL,  -- (legacy; el tenant efectivo va en el step)
        -- Paginación
        SoportaPaginacion       BIT                          NOT NULL CONSTRAINT DF_Ep_Pag DEFAULT 0,
        TipoPaginacion          VARCHAR(30)                  NULL,  -- PAGE_NUMBER | OFFSET | CURSOR
        JSONPath_PaginaActual   VARCHAR(150)                 NULL,
        JSONPath_TotalPaginas   VARCHAR(150)                 NULL,
        JSONPath_TotalRegistros VARCHAR(150)                 NULL,  -- total de REGISTROS (ej: $.quantity, $.d.__count)
        JSONPath_EsUltimaPagina VARCHAR(150)                 NULL,
        JSONPath_CursorSiguiente VARCHAR(150)                NULL,
        NombreParamPagina       VARCHAR(100)                 NULL,  -- ej: page, Page, $skip
        NombreParamTamano       VARCHAR(100)                 NULL,  -- ej: pageSize, PageSize, $top
        TamanoPagina            INT                          NULL,
        JSONPath_NodosDatos     VARCHAR(150)                 NULL CONSTRAINT DF_Ep_Nodos DEFAULT '$.data',
        PaginaInicial           INT                          NOT NULL CONSTRAINT DF_Ep_PagIni DEFAULT 1,
        -- Descubrimiento incremental (checkpoint)
        CheckpointHabilitado    BIT                          NOT NULL CONSTRAINT DF_Ep_CkHabilitado DEFAULT 0,
        CheckpointCampo         VARCHAR(255)                 NULL,
        CheckpointTipo          VARCHAR(20)                  NULL,
        CheckpointOperador      VARCHAR(5)                   NULL,
        EsActivo                BIT                          NOT NULL CONSTRAINT DF_Ep_Activo DEFAULT 1,
        FechaCreacion           DATETIME                     NOT NULL CONSTRAINT DF_Ep_FCrea DEFAULT GETDATE(),
        CONSTRAINT PK_ConfigEndpoints PRIMARY KEY CLUSTERED (EndpointID),
        CONSTRAINT FK_Endpoints_Auth  FOREIGN KEY (AuthID)
            REFERENCES dbo.Config_Authentication(AuthID)
    );
    PRINT '[OK] Config_Endpoints';
END
GO

-- ============================================================================
-- Config_EndpointHeaders
-- ============================================================================
IF OBJECT_ID('dbo.Config_EndpointHeaders','U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_EndpointHeaders (
        HeaderID        INT            IDENTITY(1,1) NOT NULL,
        EndpointID      INT                          NOT NULL,
        HeaderNombre    VARCHAR(100)                 NOT NULL,
        HeaderValor     VARCHAR(500)                 NOT NULL,
        EsDinamico      BIT                          NOT NULL CONSTRAINT DF_Hdr_Dyn DEFAULT 0,
        EsActivo        BIT                          NOT NULL CONSTRAINT DF_Hdr_Activo DEFAULT 1,
        CONSTRAINT PK_ConfigEndpointHeaders PRIMARY KEY CLUSTERED (HeaderID),
        CONSTRAINT UQ_Endpoint_Header       UNIQUE (EndpointID, HeaderNombre),
        CONSTRAINT FK_Headers_Endpoint      FOREIGN KEY (EndpointID)
            REFERENCES dbo.Config_Endpoints(EndpointID) ON DELETE CASCADE
    );
    PRINT '[OK] Config_EndpointHeaders';
END
GO

-- ============================================================================
-- Config_EndpointParams  (query/body params; ej: $format, Page extra, etc.)
-- ============================================================================
IF OBJECT_ID('dbo.Config_EndpointParams','U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_EndpointParams (
        ParamID             INT            IDENTITY(1,1) NOT NULL,
        EndpointID          INT                          NOT NULL,
        NombreParametro     VARCHAR(100)                 NOT NULL,
        ValorParametro      NVARCHAR(500)                NOT NULL,
        EsDinamico          BIT                          NOT NULL CONSTRAINT DF_Prm_Dyn DEFAULT 0,
        EsActivo            BIT                          NOT NULL CONSTRAINT DF_Prm_Activo DEFAULT 1,
        CONSTRAINT PK_ConfigEndpointParams PRIMARY KEY CLUSTERED (ParamID),
        CONSTRAINT FK_Params_Endpoint      FOREIGN KEY (EndpointID)
            REFERENCES dbo.Config_Endpoints(EndpointID)
    );
    PRINT '[OK] Config_EndpointParams';
END
GO

-- ============================================================================
-- Config_FieldMappings
--   Mapeo JSON path -> columna staging. EsClaveNegocio marca los campos que
--   forman la clave de negocio para la detección incremental.
--   El auto-configurador (comando 'autoconfig') puede poblar esta tabla.
-- ============================================================================
IF OBJECT_ID('dbo.Config_FieldMappings','U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_FieldMappings (
        MappingID           INT            IDENTITY(1,1) NOT NULL,
        EndpointID          INT                          NOT NULL,
        JSON_Path           VARCHAR(255)                 NOT NULL,  -- ej: $.personNav.personalInfoNav.results[0].firstName
        ColumnaStaging      VARCHAR(50)                  NOT NULL,  -- ej: Value007
        TipoDato            VARCHAR(30)                  NOT NULL CONSTRAINT DF_Map_Tipo DEFAULT 'TEXT',
        NombreCampoDestino  VARCHAR(100)                 NOT NULL,
        EsClaveNegocio      BIT                          NOT NULL CONSTRAINT DF_Map_Clave DEFAULT 0,
        EsActivo            BIT                          NOT NULL CONSTRAINT DF_Map_Activo DEFAULT 1,
        CONSTRAINT PK_ConfigFieldMappings PRIMARY KEY CLUSTERED (MappingID),
        CONSTRAINT FK_Mappings_Endpoint   FOREIGN KEY (EndpointID)
            REFERENCES dbo.Config_Endpoints(EndpointID)
    );
    PRINT '[OK] Config_FieldMappings';
END
GO

-- ============================================================================
-- Config_InterfaceTipos
--   Diccionario configurable de tipos de interfaz + flags de capacidad que el
--   motor lee (nunca por el string del nombre). Config_Interfaces.TipoInterfaceID
--   referencia un tipo (FK lógica, nullable). Flags: SoloLectura, EsSistema,
--   RequiereResguardoReal, ModoCatalogo.
-- ============================================================================
IF OBJECT_ID('dbo.Config_InterfaceTipos','U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_InterfaceTipos (
        TipoInterfaceID         INT            IDENTITY(1,1) NOT NULL,
        Codigo                  VARCHAR(30)                  NOT NULL,
        Nombre                  VARCHAR(100)                 NOT NULL,
        Descripcion             VARCHAR(255)                 NULL,
        SoloLectura             BIT                          NOT NULL CONSTRAINT DF_IfTipo_SoloLectura DEFAULT 0,
        EsSistema               BIT                          NOT NULL CONSTRAINT DF_IfTipo_EsSistema DEFAULT 0,
        RequiereResguardoReal   BIT                          NOT NULL CONSTRAINT DF_IfTipo_Resguardo DEFAULT 0,
        ModoCatalogo            BIT                          NOT NULL CONSTRAINT DF_IfTipo_Catalogo DEFAULT 0,
        CONSTRAINT PK_ConfigInterfaceTipos PRIMARY KEY CLUSTERED (TipoInterfaceID),
        CONSTRAINT UQ_InterfaceTipo_Codigo UNIQUE (Codigo)
    );
    PRINT '[OK] Config_InterfaceTipos';
END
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
-- Config_Interfaces
--   Unidad de integración ejecutable + scheduling.
-- ============================================================================
IF OBJECT_ID('dbo.Config_Interfaces','U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_Interfaces (
        InterfaceID             INT            IDENTITY(1,1) NOT NULL,
        NombreInterface         VARCHAR(100)                 NOT NULL,
        Descripcion             VARCHAR(255)                 NULL,
        TipoInterfaceID         INT                          NULL,  -- FK lógica a Config_InterfaceTipos; NULL = sin clasificar
        TipoUnidadTiempo        VARCHAR(20)                  NOT NULL CONSTRAINT DF_If_Unidad DEFAULT 'MINUTOS',
        IntervaloTiempo         INT                          NOT NULL CONSTRAINT DF_If_Interv DEFAULT 60,
        HoraInicio              TIME(0)                      NULL CONSTRAINT DF_If_HIni DEFAULT '00:00:00',
        HoraFinPermitida        TIME(0)                      NULL CONSTRAINT DF_If_HFin DEFAULT '23:59:59',
        UltimaEjecucion         DATETIME                     NULL,
        ProximaEjecucion        DATETIME                     NULL,
        EsActivo                BIT                          NOT NULL CONSTRAINT DF_If_Activo DEFAULT 1,
        FechaCreacion           DATETIME                     NOT NULL CONSTRAINT DF_If_FCrea DEFAULT GETDATE(),
        CONSTRAINT PK_ConfigInterfaces PRIMARY KEY CLUSTERED (InterfaceID),
        CONSTRAINT UQ_Interface_Nombre UNIQUE (NombreInterface)
    );
    PRINT '[OK] Config_Interfaces';
END
GO

-- ============================================================================
-- Config_InterfaceSteps
--   Pasos ordenados del pipeline. TipoPaso:
--     INBOUND_API           extrae de una API -> staging
--     CONSOLIDATE_TRANSFORM lógica C# (ITransformStep) -> Outbound/destino
--     OUTBOUND_API          envía desde Outbound_PayloadQueue al destino
--     SYNC_TENANTS          sincroniza Config_Tenants (usa EndpointID_Inbound)
--     AUTH_REFRESH          renueva tokens OAuth próximos a vencer
--   TenantId: tenant con el que corre este paso (header X-Tenant-Id).
--   ModoIncremental: 1 = solo registra novedades (nuevo+modificado).
-- ============================================================================
IF OBJECT_ID('dbo.Config_InterfaceSteps','U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_InterfaceSteps (
        StepID                  INT            IDENTITY(1,1) NOT NULL,
        InterfaceID             INT                          NOT NULL,
        OrdenPaso               INT                          NOT NULL,
        TipoPaso                VARCHAR(30)                  NOT NULL,
        EndpointID_Inbound      INT                          NULL,
        EndpointID_Outbound     INT                          NULL,
        TransformHandler        VARCHAR(255)                 NULL,
        TenantId                VARCHAR(100)                 NULL,  -- multi-tenant (ej: Visma). Null = no multi-tenant
        ModoIncremental         BIT                          NOT NULL CONSTRAINT DF_Step_Incr DEFAULT 0,
        EsActivo                BIT                          NOT NULL CONSTRAINT DF_Step_Activo DEFAULT 1,
        CONSTRAINT PK_ConfigInterfaceSteps PRIMARY KEY CLUSTERED (StepID),
        CONSTRAINT UQ_Interface_Orden      UNIQUE (InterfaceID, OrdenPaso),
        CONSTRAINT FK_Steps_Interface      FOREIGN KEY (InterfaceID)
            REFERENCES dbo.Config_Interfaces(InterfaceID),
        CONSTRAINT FK_Steps_Inbound        FOREIGN KEY (EndpointID_Inbound)
            REFERENCES dbo.Config_Endpoints(EndpointID),
        CONSTRAINT FK_Steps_Outbound       FOREIGN KEY (EndpointID_Outbound)
            REFERENCES dbo.Config_Endpoints(EndpointID)
    );
    PRINT '[OK] Config_InterfaceSteps';
END
GO

-- ============================================================================
-- Staging_GenericData
--   Tabla staging genérica (Value001..Value200). TenantId: origen multi-tenant.
--   TipoNovedad: NUEVO/MODIFICADO en modo incremental; NULL en modo full.
-- ============================================================================
IF OBJECT_ID('dbo.Staging_GenericData','U') IS NULL
BEGIN
    CREATE TABLE dbo.Staging_GenericData (
        StagingID           BIGINT         IDENTITY(1,1) NOT NULL,
        EndpointID          INT                          NOT NULL,
        LoteID              BIGINT                       NOT NULL,
        TenantId            VARCHAR(100)                 NULL,
        TipoNovedad         VARCHAR(20)                  NULL,
        FechaProcesamiento  DATETIME                     NOT NULL CONSTRAINT DF_Stg_FProc DEFAULT GETDATE(),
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
        CONSTRAINT PK_StagingGenericData PRIMARY KEY CLUSTERED (StagingID)
    );
    CREATE NONCLUSTERED INDEX IX_Staging_LoteID ON dbo.Staging_GenericData (LoteID, EndpointID);
    CREATE NONCLUSTERED INDEX IX_Staging_Novedad ON dbo.Staging_GenericData (EndpointID, TipoNovedad);
    PRINT '[OK] Staging_GenericData';
END
GO

-- ============================================================================
-- Staging_Catalogo
--   Catálogo persistente por (endpoint, tenant): versión única (sin LoteID), delta por
--   diferencias, provenance AUTO/MANUAL y baja lógica (EsVigente). Fuera de la purga
--   histórica. Mismo layout Value001..Value200 que Staging_GenericData.
-- ============================================================================
IF OBJECT_ID('dbo.Staging_Catalogo','U') IS NULL
BEGIN
    CREATE TABLE dbo.Staging_Catalogo (
        CatalogoID          BIGINT         IDENTITY(1,1) NOT NULL,
        EndpointID          INT                          NOT NULL,
        TenantId            VARCHAR(100)                 NOT NULL CONSTRAINT DF_Cat_Tenant DEFAULT '',
        ClaveNegocio        NVARCHAR(255)                NOT NULL,
        HashContenido       VARCHAR(64)                  NULL,
        Origen              VARCHAR(10)                  NOT NULL CONSTRAINT DF_Cat_Origen DEFAULT 'AUTO',
        EsVigente           BIT                          NOT NULL CONSTRAINT DF_Cat_Vigente DEFAULT 1,
        UltimoLoteID        BIGINT                       NULL,
        ModificadoPor       NVARCHAR(100)                NULL,
        FechaPrimera        DATETIME                     NOT NULL CONSTRAINT DF_Cat_FPrimera DEFAULT GETDATE(),
        FechaUltima         DATETIME                     NOT NULL CONSTRAINT DF_Cat_FUltima DEFAULT GETDATE(),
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
        CONSTRAINT PK_StagingCatalogo PRIMARY KEY CLUSTERED (CatalogoID),
        CONSTRAINT UQ_Catalogo_Clave UNIQUE (EndpointID, TenantId, ClaveNegocio)
    );
    CREATE NONCLUSTERED INDEX IX_Catalogo_Endpoint ON dbo.Staging_Catalogo (EndpointID, TenantId, EsVigente);
    PRINT '[OK] Staging_Catalogo';
END
GO

-- ============================================================================
-- Config_CatalogoDominios
--   Diccionario configurable de dominios de traducción de códigos (token xlate:).
--   Agregar un dominio nuevo es una fila, no código; el motor ramifica sobre datos.
-- ============================================================================
IF OBJECT_ID('dbo.Config_CatalogoDominios','U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_CatalogoDominios (
        DominioID           INT            IDENTITY(1,1) NOT NULL,
        Codigo              VARCHAR(50)                  NOT NULL,
        Nombre              VARCHAR(100)                 NOT NULL,
        Descripcion         VARCHAR(255)                 NULL,
        CONSTRAINT PK_ConfigCatalogoDominios PRIMARY KEY CLUSTERED (DominioID),
        CONSTRAINT UQ_CatalogoDominio_Codigo UNIQUE (Codigo)
    );
    PRINT '[OK] Config_CatalogoDominios';
END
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
-- Config_CodigoEquivalencias
--   Crosswalk de traducción de códigos: CodigoOrigen crudo → ValorDestino (Visma),
--   tenant-scoped y referenciado a Config_CatalogoDominios. Clave de resolución
--   (TenantId, DominioID, CampoLogico, CodigoOrigen); el caso bidimensional (documento)
--   usa dos filas (idType/idCountry) desde el mismo CodigoOrigen. Provenance AUTO/MANUAL.
-- ============================================================================
IF OBJECT_ID('dbo.Config_CodigoEquivalencias','U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_CodigoEquivalencias (
        EquivalenciaID      INT            IDENTITY(1,1) NOT NULL,
        TenantId            VARCHAR(100)                 NOT NULL CONSTRAINT DF_CodEq_Tenant DEFAULT '',
        DominioID           INT                          NOT NULL,
        CampoLogico         VARCHAR(100)                 NOT NULL,
        CodigoOrigen        NVARCHAR(255)                NOT NULL CONSTRAINT DF_CodEq_CodOrig DEFAULT '',
        ValorDestino        NVARCHAR(255)                NOT NULL,
        EndpointIDDestino   INT                          NULL,
        Origen              VARCHAR(10)                  NOT NULL CONSTRAINT DF_CodEq_Origen DEFAULT 'MANUAL',
        EsVigente           BIT                          NOT NULL CONSTRAINT DF_CodEq_Vigente DEFAULT 1,
        ModificadoPor       NVARCHAR(100)                NULL,
        FechaCreacion       DATETIME                     NOT NULL CONSTRAINT DF_CodEq_FCreacion DEFAULT GETDATE(),
        FechaModificacion   DATETIME                     NOT NULL CONSTRAINT DF_CodEq_FModif DEFAULT GETDATE(),
        CONSTRAINT PK_ConfigCodigoEquivalencias PRIMARY KEY CLUSTERED (EquivalenciaID),
        CONSTRAINT UQ_CodigoEquivalencia_Clave UNIQUE (TenantId, DominioID, CampoLogico, CodigoOrigen)
    );
    CREATE NONCLUSTERED INDEX IX_CodigoEquivalencias_Tenant ON dbo.Config_CodigoEquivalencias (TenantId, DominioID, EsVigente);
    PRINT '[OK] Config_CodigoEquivalencias';
END
GO

-- ============================================================================
-- Config_TransformMappings
--   Define el payload de salida del paso CONSOLIDATE_TRANSFORM (handler
--   genérico 'StagingToJson'). Cada fila es un campo del JSON de salida que toma
--   su valor de un endpoint inbound. La consolidación agrupa por el/los campos
--   EsClaveConsolidacion. RutaDestino permite anidación (ej: 'person.name').
-- ============================================================================
IF OBJECT_ID('dbo.Config_TransformMappings','U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_TransformMappings (
        TransformMappingID   INT            IDENTITY(1,1) NOT NULL,
        InterfaceID          INT                          NOT NULL,
        CampoDestino         VARCHAR(150)                 NOT NULL,
        EndpointIDOrigen     INT                          NOT NULL,
        NombreCampoOrigen    VARCHAR(150)                 NOT NULL,
        EsClaveConsolidacion BIT                          NOT NULL CONSTRAINT DF_TMap_Clave DEFAULT 0,
        RutaDestino          VARCHAR(255)                 NULL,
        Orden                INT                          NOT NULL CONSTRAINT DF_TMap_Orden DEFAULT 0,
        EsActivo             BIT                          NOT NULL CONSTRAINT DF_TMap_Activo DEFAULT 1,
        CONSTRAINT PK_ConfigTransformMappings PRIMARY KEY CLUSTERED (TransformMappingID),
        CONSTRAINT FK_TMap_Interface FOREIGN KEY (InterfaceID)
            REFERENCES dbo.Config_Interfaces(InterfaceID),
        CONSTRAINT FK_TMap_Endpoint  FOREIGN KEY (EndpointIDOrigen)
            REFERENCES dbo.Config_Endpoints(EndpointID)
    );
    PRINT '[OK] Config_TransformMappings';
END
GO

-- ============================================================================
-- Staging_RecordState
--   Estado del último registro visto por (EndpointID, TenantId, ClaveNegocio).
--   Base de la detección incremental: compara HashContenido entre ejecuciones.
--   TenantId se guarda como '' (no NULL) para que el UNIQUE agrupe bien.
-- ============================================================================
IF OBJECT_ID('dbo.Staging_RecordState','U') IS NULL
BEGIN
    CREATE TABLE dbo.Staging_RecordState (
        RecordStateID   BIGINT         IDENTITY(1,1) NOT NULL,
        EndpointID      INT                          NOT NULL,
        TenantId        VARCHAR(100)                 NOT NULL CONSTRAINT DF_RS_Tenant DEFAULT '',
        ClaveNegocio    NVARCHAR(900)                NOT NULL,
        HashContenido   VARCHAR(64)                  NOT NULL,  -- SHA-256 hex
        UltimoLoteID    BIGINT                       NULL,
        FechaPrimera    DATETIME                     NOT NULL CONSTRAINT DF_RS_FPrim DEFAULT GETDATE(),
        FechaUltima     DATETIME                     NOT NULL CONSTRAINT DF_RS_FUlt DEFAULT GETDATE(),
        CONSTRAINT PK_StagingRecordState PRIMARY KEY CLUSTERED (RecordStateID),
        CONSTRAINT UQ_RecordState        UNIQUE (EndpointID, TenantId, ClaveNegocio)
    );
    PRINT '[OK] Staging_RecordState';
END
GO

-- ============================================================================
-- Outbound_PayloadQueue
-- ============================================================================
IF OBJECT_ID('dbo.Outbound_PayloadQueue','U') IS NULL
BEGIN
    CREATE TABLE dbo.Outbound_PayloadQueue (
        OutboundID          BIGINT         IDENTITY(1,1) NOT NULL,
        LoteID              BIGINT                       NOT NULL,
        InterfaceID         INT                          NOT NULL,
        EndpointID_Destino  INT                          NOT NULL,
        PayloadJSON         NVARCHAR(MAX)                NOT NULL,
        Estado              VARCHAR(30)                  NOT NULL CONSTRAINT DF_Out_Estado DEFAULT 'PENDIENTE',
        Intentos            INT                          NOT NULL CONSTRAINT DF_Out_Intentos DEFAULT 0,
        HTTP_StatusCode     INT                          NULL,
        RespuestaDestino    NVARCHAR(MAX)                NULL,
        DetalleError        NVARCHAR(MAX)                NULL,
        FechaCreacion       DATETIME                     NOT NULL CONSTRAINT DF_Out_FCrea DEFAULT GETDATE(),
        FechaEnvio          DATETIME                     NULL,
        CONSTRAINT PK_OutboundPayloadQueue PRIMARY KEY CLUSTERED (OutboundID),
        CONSTRAINT FK_Outbound_Endpoint    FOREIGN KEY (EndpointID_Destino)
            REFERENCES dbo.Config_Endpoints(EndpointID),
        CONSTRAINT FK_Outbound_Interface   FOREIGN KEY (InterfaceID)
            REFERENCES dbo.Config_Interfaces(InterfaceID)
    );
    CREATE NONCLUSTERED INDEX IX_Outbound_Estado ON dbo.Outbound_PayloadQueue (Estado, FechaCreacion);
    PRINT '[OK] Outbound_PayloadQueue';
END
GO

-- ============================================================================
-- Log_ExecutionBatches
-- ============================================================================
IF OBJECT_ID('dbo.Log_ExecutionBatches','U') IS NULL
BEGIN
    CREATE TABLE dbo.Log_ExecutionBatches (
        LoteID                   BIGINT        IDENTITY(10001,1) NOT NULL,
        InterfaceID              INT                             NULL,
        EndpointID               INT                             NULL,
        SistemaOrigen            VARCHAR(100)                    NOT NULL,
        NombreInterface          VARCHAR(100)                    NOT NULL,
        Estado                   VARCHAR(30)                     NOT NULL CONSTRAINT DF_Batch_Estado DEFAULT 'EN_PROCESO',
        FechaInicio              DATETIME                        NOT NULL CONSTRAINT DF_Batch_FIni DEFAULT GETDATE(),
        FechaFin                 DATETIME                        NULL,
        TiempoTotal_Ms           INT                             NULL,
        TotalRegistrosProcesados INT                             NOT NULL CONSTRAINT DF_Batch_Total DEFAULT 0,
        -- Desglose de auditoría de ingesta (agregado del lote)
        RegistrosRecibidos       INT                             NOT NULL CONSTRAINT DF_Batch_Recib   DEFAULT 0,
        RegistrosNuevos          INT                             NOT NULL CONSTRAINT DF_Batch_Nuev    DEFAULT 0,
        RegistrosModificados     INT                             NOT NULL CONSTRAINT DF_Batch_Mod     DEFAULT 0,
        RegistrosSinCambios      INT                             NOT NULL CONSTRAINT DF_Batch_Sin     DEFAULT 0,
        RegistrosError           INT                             NOT NULL CONSTRAINT DF_Batch_Err     DEFAULT 0,
        HostEjecucion            VARCHAR(100)                    NULL,
        UsuarioEjecucion         VARCHAR(100)                    NULL,
        MensajeErrorGeneral      NVARCHAR(MAX)                   NULL,
        CONSTRAINT PK_LogExecutionBatches PRIMARY KEY CLUSTERED (LoteID),
        CONSTRAINT FK_Batch_Interface     FOREIGN KEY (InterfaceID)
            REFERENCES dbo.Config_Interfaces(InterfaceID),
        CONSTRAINT FK_Batch_Endpoint      FOREIGN KEY (EndpointID)
            REFERENCES dbo.Config_Endpoints(EndpointID)
    );
    PRINT '[OK] Log_ExecutionBatches';
END
GO

-- ============================================================================
-- Log_ExecutionSteps
-- ============================================================================
IF OBJECT_ID('dbo.Log_ExecutionSteps','U') IS NULL
BEGIN
    CREATE TABLE dbo.Log_ExecutionSteps (
        StepID              BIGINT         IDENTITY(1,1) NOT NULL,
        LoteID              BIGINT                       NOT NULL,
        PasoNumero          INT                          NOT NULL,
        NombrePaso          VARCHAR(100)                 NOT NULL,
        EstadoPaso          VARCHAR(30)                  NOT NULL CONSTRAINT DF_LStep_Estado DEFAULT 'INICIADO',
        FechaInicio         DATETIME                     NOT NULL CONSTRAINT DF_LStep_FIni DEFAULT GETDATE(),
        FechaFin            DATETIME                     NULL,
        Duracion_Ms         INT                          NULL,
        RegistrosAfectados  INT                          NOT NULL CONSTRAINT DF_LStep_Regs DEFAULT 0,
        -- Desglose de auditoría de ingesta (del paso)
        RegistrosRecibidos   INT                         NOT NULL CONSTRAINT DF_LStep_Recib DEFAULT 0,
        RegistrosNuevos      INT                         NOT NULL CONSTRAINT DF_LStep_Nuev  DEFAULT 0,
        RegistrosModificados INT                         NOT NULL CONSTRAINT DF_LStep_Mod   DEFAULT 0,
        RegistrosSinCambios  INT                         NOT NULL CONSTRAINT DF_LStep_Sin   DEFAULT 0,
        HTTP_StatusCode     INT                          NULL,
        ContextoPayload     NVARCHAR(MAX)                NULL,
        DetalleError        NVARCHAR(MAX)                NULL,
        FechaCreacion       DATETIME                     NOT NULL CONSTRAINT DF_LStep_FCrea DEFAULT GETDATE(),
        CONSTRAINT PK_LogExecutionSteps PRIMARY KEY CLUSTERED (StepID),
        CONSTRAINT FK_LSteps_Batch      FOREIGN KEY (LoteID)
            REFERENCES dbo.Log_ExecutionBatches(LoteID)
    );
    CREATE NONCLUSTERED INDEX IX_LogSteps_LoteID ON dbo.Log_ExecutionSteps (LoteID, PasoNumero);
    PRINT '[OK] Log_ExecutionSteps';
END
GO

-- ============================================================================
-- Log_PaginacionInbound
-- ============================================================================
IF OBJECT_ID('dbo.Log_PaginacionInbound','U') IS NULL
BEGIN
    CREATE TABLE dbo.Log_PaginacionInbound (
        PaginacionID        BIGINT         IDENTITY(1,1) NOT NULL,
        LoteID              BIGINT                       NOT NULL,
        EndpointID          INT                          NOT NULL,
        NumeroPagina        INT                          NOT NULL,
        TotalPaginas        INT                          NULL,
        TotalRegistros      INT                          NULL,
        RegistrosPagina     INT                          NOT NULL CONSTRAINT DF_LPag_Regs DEFAULT 0,
        -- Desglose de auditoría de ingesta (de la página)
        RegistrosRecibidos   INT                         NOT NULL CONSTRAINT DF_LPag_Recib DEFAULT 0,
        RegistrosNuevos      INT                         NOT NULL CONSTRAINT DF_LPag_Nuev  DEFAULT 0,
        RegistrosModificados INT                         NOT NULL CONSTRAINT DF_LPag_Mod   DEFAULT 0,
        RegistrosSinCambios  INT                         NOT NULL CONSTRAINT DF_LPag_Sin   DEFAULT 0,
        Estado              VARCHAR(30)                  NOT NULL CONSTRAINT DF_LPag_Estado DEFAULT 'EN_PROCESO',
        HTTP_StatusCode     INT                          NULL,
        DetalleError        NVARCHAR(MAX)                NULL,
        FechaInicio         DATETIME                     NULL,
        FechaFin            DATETIME                     NULL,
        Duracion_Ms         INT                          NULL,
        CONSTRAINT PK_LogPaginacion       PRIMARY KEY CLUSTERED (PaginacionID),
        CONSTRAINT FK_Paginacion_Lote     FOREIGN KEY (LoteID)
            REFERENCES dbo.Log_ExecutionBatches(LoteID),
        CONSTRAINT FK_Paginacion_Endpoint FOREIGN KEY (EndpointID)
            REFERENCES dbo.Config_Endpoints(EndpointID)
    );
    CREATE NONCLUSTERED INDEX IX_LogPaginacion_LoteID
        ON dbo.Log_PaginacionInbound (LoteID, NumeroPagina) INCLUDE (Estado, RegistrosPagina);
    PRINT '[OK] Log_PaginacionInbound';
END
GO

-- ============================================================================
-- Schema_Version
-- ============================================================================
IF OBJECT_ID('dbo.Schema_Version','U') IS NULL
BEGIN
    CREATE TABLE dbo.Schema_Version (
        VersionID       INT           IDENTITY(1,1) NOT NULL,
        Version         VARCHAR(20)                 NOT NULL,
        Descripcion     VARCHAR(255)                NULL,
        FechaAplicacion DATETIME                    NOT NULL CONSTRAINT DF_SV_Fecha DEFAULT GETDATE(),
        CONSTRAINT PK_SchemaVersion PRIMARY KEY CLUSTERED (VersionID)
    );
    PRINT '[OK] Schema_Version';
END
GO

PRINT '--- Tablas creadas. Creando vistas y SPs. ---';
GO

-- ============================================================================
-- VISTAS DE APOYO
-- ============================================================================

-- Interfaces pendientes de ejecución (misma lógica que usa el motor para elegir).
IF OBJECT_ID('dbo.vw_InterfacesPendientes','V') IS NOT NULL DROP VIEW dbo.vw_InterfacesPendientes;
GO
CREATE VIEW dbo.vw_InterfacesPendientes AS
    SELECT  i.InterfaceID, i.NombreInterface, i.Descripcion,
            i.TipoUnidadTiempo, i.IntervaloTiempo,
            i.UltimaEjecucion, i.ProximaEjecucion,
            i.HoraInicio, i.HoraFinPermitida
    FROM    dbo.Config_Interfaces i
    WHERE   i.EsActivo = 1
      AND  (i.ProximaEjecucion IS NULL OR i.ProximaEjecucion <= GETDATE())
      AND   CAST(GETDATE() AS TIME) BETWEEN ISNULL(i.HoraInicio,'00:00:00')
                                        AND ISNULL(i.HoraFinPermitida,'23:59:59');
GO
PRINT '[OK] vw_InterfacesPendientes';
GO

-- Resumen de lotes: estado, duración y conteos.
IF OBJECT_ID('dbo.vw_ResumenLotes','V') IS NOT NULL DROP VIEW dbo.vw_ResumenLotes;
GO
CREATE VIEW dbo.vw_ResumenLotes AS
    SELECT  b.LoteID, b.NombreInterface, b.SistemaOrigen, b.Estado,
            b.FechaInicio, b.FechaFin,
            DATEDIFF(SECOND, b.FechaInicio, ISNULL(b.FechaFin, GETDATE())) AS DuracionSeg,
            b.TotalRegistrosProcesados,
            (SELECT COUNT(*) FROM dbo.Staging_GenericData s WHERE s.LoteID = b.LoteID) AS FilasStaging,
            b.MensajeErrorGeneral
    FROM    dbo.Log_ExecutionBatches b;
GO
PRINT '[OK] vw_ResumenLotes';
GO

-- Detalle de interfaces con sus pasos (para revisar configuración de un vistazo).
IF OBJECT_ID('dbo.vw_InterfacesDetalle','V') IS NOT NULL DROP VIEW dbo.vw_InterfacesDetalle;
GO
CREATE VIEW dbo.vw_InterfacesDetalle AS
    SELECT  i.InterfaceID, i.NombreInterface, i.EsActivo AS InterfazActiva,
            s.OrdenPaso, s.TipoPaso, s.TenantId, s.ModoIncremental,
            s.EndpointID_Inbound, ei.NombreEndpoint AS EndpointInbound,
            s.EndpointID_Outbound, eo.NombreEndpoint AS EndpointOutbound,
            s.TransformHandler, s.EsActivo AS PasoActivo
    FROM    dbo.Config_Interfaces i
    JOIN    dbo.Config_InterfaceSteps s ON s.InterfaceID = i.InterfaceID
    LEFT JOIN dbo.Config_Endpoints ei ON ei.EndpointID = s.EndpointID_Inbound
    LEFT JOIN dbo.Config_Endpoints eo ON eo.EndpointID = s.EndpointID_Outbound;
GO
PRINT '[OK] vw_InterfacesDetalle';
GO

-- Tenants por sistema (resultado del paso SYNC_TENANTS).
IF OBJECT_ID('dbo.vw_TenantsPorSistema','V') IS NOT NULL DROP VIEW dbo.vw_TenantsPorSistema;
GO
CREATE VIEW dbo.vw_TenantsPorSistema AS
    SELECT  a.SistemaOrigen, t.AuthID, t.TenantID, t.TenantCode, t.NombreTenant,
            t.EsActivo, t.FechaSincronizacion
    FROM    dbo.Config_Tenants t
    JOIN    dbo.Config_Authentication a ON a.AuthID = t.AuthID;
GO
PRINT '[OK] vw_TenantsPorSistema';
GO

-- ============================================================================
-- STORED PROCEDURES DE CONFIGURACIÓN (usp_Cfg_*)
--   Helpers para dar de alta configuración sin escribir INSERTs a mano.
--   NO ejecutan procesamiento (eso lo hace IntegraRH.Engine.exe).
-- ============================================================================

-- Alta/actualización de un field mapping (upsert por EndpointID + ColumnaStaging).
IF OBJECT_ID('dbo.usp_Cfg_UpsertFieldMapping','P') IS NOT NULL DROP PROCEDURE dbo.usp_Cfg_UpsertFieldMapping;
GO
CREATE PROCEDURE dbo.usp_Cfg_UpsertFieldMapping
    @EndpointID         INT,
    @JSON_Path          VARCHAR(255),
    @ColumnaStaging     VARCHAR(50),
    @NombreCampoDestino VARCHAR(100),
    @TipoDato           VARCHAR(30)  = 'TEXT',
    @EsClaveNegocio     BIT          = 0,
    @EsActivo           BIT          = 1
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM dbo.Config_FieldMappings
               WHERE EndpointID = @EndpointID AND ColumnaStaging = @ColumnaStaging)
        UPDATE dbo.Config_FieldMappings
           SET JSON_Path = @JSON_Path, NombreCampoDestino = @NombreCampoDestino,
               TipoDato = @TipoDato, EsClaveNegocio = @EsClaveNegocio, EsActivo = @EsActivo
         WHERE EndpointID = @EndpointID AND ColumnaStaging = @ColumnaStaging;
    ELSE
        INSERT INTO dbo.Config_FieldMappings
            (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsClaveNegocio, EsActivo)
        VALUES (@EndpointID, @JSON_Path, @ColumnaStaging, @TipoDato, @NombreCampoDestino, @EsClaveNegocio, @EsActivo);
END
GO
PRINT '[OK] usp_Cfg_UpsertFieldMapping';
GO

-- Marca cuáles columnas de staging son clave de negocio para un endpoint.
IF OBJECT_ID('dbo.usp_Cfg_SetClaveNegocio','P') IS NOT NULL DROP PROCEDURE dbo.usp_Cfg_SetClaveNegocio;
GO
CREATE PROCEDURE dbo.usp_Cfg_SetClaveNegocio
    @EndpointID     INT,
    @ColumnasCsv    VARCHAR(500)   -- lista separada por comas, ej: 'Value001,Value003'
AS
BEGIN
    SET NOCOUNT ON;
    UPDATE dbo.Config_FieldMappings SET EsClaveNegocio = 0 WHERE EndpointID = @EndpointID;
    UPDATE m SET m.EsClaveNegocio = 1
    FROM dbo.Config_FieldMappings m
    JOIN STRING_SPLIT(@ColumnasCsv, ',') s ON LTRIM(RTRIM(s.value)) = m.ColumnaStaging
    WHERE m.EndpointID = @EndpointID;
END
GO
PRINT '[OK] usp_Cfg_SetClaveNegocio';
GO

-- Agrega un paso a una interfaz (resuelve el próximo OrdenPaso automáticamente).
IF OBJECT_ID('dbo.usp_Cfg_AgregarPaso','P') IS NOT NULL DROP PROCEDURE dbo.usp_Cfg_AgregarPaso;
GO
CREATE PROCEDURE dbo.usp_Cfg_AgregarPaso
    @InterfaceID        INT,
    @TipoPaso           VARCHAR(30),           -- INBOUND_API | CONSOLIDATE_TRANSFORM | OUTBOUND_API | SYNC_TENANTS | AUTH_REFRESH
    @EndpointID_Inbound INT          = NULL,
    @EndpointID_Outbound INT         = NULL,
    @TransformHandler   VARCHAR(255) = NULL,
    @TenantId           VARCHAR(100) = NULL,
    @ModoIncremental    BIT          = 0
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @Orden INT = ISNULL((SELECT MAX(OrdenPaso) FROM dbo.Config_InterfaceSteps
                                 WHERE InterfaceID = @InterfaceID), 0) + 1;
    INSERT INTO dbo.Config_InterfaceSteps
        (InterfaceID, OrdenPaso, TipoPaso, EndpointID_Inbound, EndpointID_Outbound,
         TransformHandler, TenantId, ModoIncremental, EsActivo)
    VALUES
        (@InterfaceID, @Orden, @TipoPaso, @EndpointID_Inbound, @EndpointID_Outbound,
         @TransformHandler, @TenantId, @ModoIncremental, 1);
    SELECT @Orden AS OrdenPasoAsignado;
END
GO
PRINT '[OK] usp_Cfg_AgregarPaso';
GO

-- ============================================================================
-- STORED PROCEDURES DE CONSULTA (usp_Qry_*)  -- solo lectura
-- ============================================================================

-- Estado de un lote: cabecera + pasos + paginación.
IF OBJECT_ID('dbo.usp_Qry_EstadoLote','P') IS NOT NULL DROP PROCEDURE dbo.usp_Qry_EstadoLote;
GO
CREATE PROCEDURE dbo.usp_Qry_EstadoLote
    @LoteID BIGINT
AS
BEGIN
    SET NOCOUNT ON;
    SELECT * FROM dbo.vw_ResumenLotes WHERE LoteID = @LoteID;
    SELECT PasoNumero, NombrePaso, EstadoPaso, RegistrosAfectados, HTTP_StatusCode, DetalleError
      FROM dbo.Log_ExecutionSteps WHERE LoteID = @LoteID ORDER BY PasoNumero;
    SELECT NumeroPagina, TotalPaginas, TotalRegistros, RegistrosPagina, Estado, HTTP_StatusCode
      FROM dbo.Log_PaginacionInbound WHERE LoteID = @LoteID ORDER BY NumeroPagina;
END
GO
PRINT '[OK] usp_Qry_EstadoLote';
GO

-- Novedades de un lote (modo incremental): registros NUEVO/MODIFICADO.
IF OBJECT_ID('dbo.usp_Qry_NovedadesLote','P') IS NOT NULL DROP PROCEDURE dbo.usp_Qry_NovedadesLote;
GO
CREATE PROCEDURE dbo.usp_Qry_NovedadesLote
    @LoteID BIGINT
AS
BEGIN
    SET NOCOUNT ON;
    SELECT TipoNovedad, COUNT(*) AS Cantidad
      FROM dbo.Staging_GenericData WHERE LoteID = @LoteID
     GROUP BY TipoNovedad;
    SELECT TOP (200) StagingID, TenantId, TipoNovedad, Value001, Value002, Value003
      FROM dbo.Staging_GenericData WHERE LoteID = @LoteID
     ORDER BY StagingID;
END
GO
PRINT '[OK] usp_Qry_NovedadesLote';
GO

-- Estado de tokens cacheados (sin exponer el token completo).
IF OBJECT_ID('dbo.usp_Qry_EstadoTokens','P') IS NOT NULL DROP PROCEDURE dbo.usp_Qry_EstadoTokens;
GO
CREATE PROCEDURE dbo.usp_Qry_EstadoTokens
AS
BEGIN
    SET NOCOUNT ON;
    SELECT  AuthID, SistemaOrigen, TipoAuth,
            CASE WHEN TokenActual IS NULL THEN 'NULL'
                 ELSE 'SET(' + CAST(LEN(TokenActual) AS VARCHAR(10)) + ' chars)' END AS Token,
            FechaExpiracionToken,
            CASE WHEN FechaExpiracionToken IS NULL THEN NULL
                 WHEN FechaExpiracionToken <= GETDATE() THEN 'VENCIDO'
                 WHEN FechaExpiracionToken <= DATEADD(MINUTE, 15, GETDATE()) THEN 'POR_VENCER'
                 ELSE 'VIGENTE' END AS EstadoToken,
            EsActivo
      FROM dbo.Config_Authentication
     ORDER BY AuthID;
END
GO
PRINT '[OK] usp_Qry_EstadoTokens';
GO

PRINT '--- Vistas y SPs creados. Insertando datos de configuración. ---';
GO

-- ============================================================================
-- DATOS DE CONFIGURACIÓN DE EJEMPLO
--
--   IMPORTANTE sobre credenciales:
--   Los valores sensibles (ApiKey, Password, SubscriptionKey, passphrases) van
--   como PLACEHOLDERS en MAYÚSCULAS (ej: 'REEMPLAZAR_...'). Reemplazarlos por los
--   reales en tu entorno antes de exportar a SQLite. No se versionan secretos.
--
--   Se usa MERGE/IF para que el script sea idempotente (no duplica si ya existe).
-- ============================================================================

-- ── GeoVictoria CL (OAuth login password + paginación PAGE_NUMBER por POST) ──
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Authentication WHERE SistemaOrigen = 'GeoVictoria_CL')
BEGIN
    INSERT INTO dbo.Config_Authentication
        (SistemaOrigen, TipoAuth, AuthURL, MetodoHTTP, Username, Password, OAuthGrantType, JSON_Path_Token, EsActivo)
    VALUES
        ('GeoVictoria_CL', 'OAUTH_CLIENT_CRED',
         'https://customerapi.geovictoria.com/api/v1/Login', 'POST',
         'REEMPLAZAR_USUARIO_GV', 'REEMPLAZAR_PASSWORD_GV', 'password', '$.token', 1);
    PRINT '[DATA] Auth GeoVictoria_CL';
END
GO
DECLARE @AuthGV INT = (SELECT AuthID FROM dbo.Config_Authentication WHERE SistemaOrigen = 'GeoVictoria_CL');

IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen='GeoVictoria_CL' AND NombreEndpoint='GeoVictoria CL')
BEGIN
    INSERT INTO dbo.Config_Endpoints
        (SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP,
         TablaStagingDestino, TipoBody, BodyTemplate,
         SoportaPaginacion, TipoPaginacion,
         JSONPath_PaginaActual, JSONPath_TotalPaginas, JSONPath_EsUltimaPagina,
         JSONPath_NodosDatos, TamanoPagina, PaginaInicial, EsActivo)
    VALUES
        ('GeoVictoria_CL', @AuthGV, 'GeoVictoria CL',
         'https://customerapi.geovictoria.com', '/api/v1/Punch/PaginatedListByDate', 'POST',
         'Staging_GenericData', 'JSON',
         '{"startDate":"{{startDate}}","endDate":"{{endDate}}","page":{{page}},"pageSize":{{pageSize}}}',
         1, 'PAGE_NUMBER',
         '$.CurrentPage', '$.TotalOfPages', '$.IsLastPage',
         '$.Punches', 100, 1, 1);
    PRINT '[DATA] Endpoint GeoVictoria CL';
END
GO
DECLARE @EpGV INT = (SELECT EndpointID FROM dbo.Config_Endpoints WHERE SistemaOrigen='GeoVictoria_CL' AND NombreEndpoint='GeoVictoria CL');

IF NOT EXISTS (SELECT 1 FROM dbo.Config_FieldMappings WHERE EndpointID=@EpGV)
BEGIN
    INSERT INTO dbo.Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsClaveNegocio, EsActivo) VALUES
    (@EpGV, '$.Type',             'Value001', 'TEXT', 'Type',             0, 1),
    (@EpGV, '$.Date',             'Value002', 'TEXT', 'Date',             0, 1),
    (@EpGV, '$.Origin',           'Value003', 'TEXT', 'Origin',           0, 1),
    (@EpGV, '$.GroupDescription', 'Value004', 'TEXT', 'GroupDescription', 0, 1),
    (@EpGV, '$.UploadDate',       'Value005', 'TEXT', 'UploadDate',       0, 1),
    (@EpGV, '$.ShiftPunchType',   'Value006', 'TEXT', 'ShiftPunchType',   0, 1),
    (@EpGV, '$.UserIdentifier',   'Value007', 'TEXT', 'UserIdentifier',   0, 1),
    (@EpGV, '$.AssignedInBook',   'Value008', 'TEXT', 'AssignedInBook',   0, 1),
    (@EpGV, '$.BoxSn',            'Value009', 'TEXT', 'BoxSn',            0, 1),
    (@EpGV, '$.IdTask',           'Value010', 'TEXT', 'IdTask',           0, 1),
    (@EpGV, '$.IdProject',        'Value011', 'TEXT', 'IdProject',        0, 1),
    (@EpGV, '$.PunchId',          'Value012', 'TEXT', 'PunchId',          1, 1);  -- clave de negocio
    PRINT '[DATA] Mappings GeoVictoria';
END
GO
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Interfaces WHERE NombreInterface='GeoVictoria_Punches')
BEGIN
    INSERT INTO dbo.Config_Interfaces (NombreInterface, Descripcion, TipoUnidadTiempo, IntervaloTiempo, EsActivo)
    VALUES ('GeoVictoria_Punches', 'Marcaciones desde GeoVictoria CL', 'HORAS', 1, 1);
    DECLARE @IfGV INT = SCOPE_IDENTITY();
    DECLARE @EpGV2 INT = (SELECT EndpointID FROM dbo.Config_Endpoints WHERE SistemaOrigen='GeoVictoria_CL' AND NombreEndpoint='GeoVictoria CL');
    INSERT INTO dbo.Config_InterfaceSteps (InterfaceID, OrdenPaso, TipoPaso, EndpointID_Inbound, ModoIncremental, EsActivo)
    VALUES (@IfGV, 1, 'INBOUND_API', @EpGV2, 0, 1);
    PRINT '[DATA] Interfaz GeoVictoria_Punches';
END
GO

-- ── SAP SuccessFactors Sandbox (BASIC + OData OFFSET) ──
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Authentication WHERE SistemaOrigen = 'SAP_SF_SBX')
BEGIN
    INSERT INTO dbo.Config_Authentication
        (SistemaOrigen, TipoAuth, MetodoHTTP, Username, Password, EsActivo)
    VALUES
        ('SAP_SF_SBX', 'BASIC', 'GET', 'REEMPLAZAR_USUARIO_SF', 'REEMPLAZAR_PASSWORD_SF', 1);
    PRINT '[DATA] Auth SAP_SF_SBX';
END
GO
DECLARE @AuthSF INT = (SELECT AuthID FROM dbo.Config_Authentication WHERE SistemaOrigen = 'SAP_SF_SBX');

IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen='SAP_SF_SBX' AND NombreEndpoint='EmpEmployment')
BEGIN
    INSERT INTO dbo.Config_Endpoints
        (SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP,
         TablaStagingDestino, TipoBody,
         SoportaPaginacion, TipoPaginacion,
         JSONPath_NodosDatos, JSONPath_TotalRegistros,
         NombreParamPagina, NombreParamTamano, TamanoPagina, PaginaInicial, EsActivo)
    VALUES
        ('SAP_SF_SBX', @AuthSF, 'EmpEmployment',
         'https://apisalesdemo8.successfactors.com', '/odata/v2/EmpEmployment', 'GET',
         'Staging_GenericData', 'NONE',
         1, 'OFFSET',
         '$.d.results', '$.d.__count',
         '$skip', '$top', 100, 0, 1);
    PRINT '[DATA] Endpoint SF EmpEmployment';
END
GO
DECLARE @EpSF INT = (SELECT EndpointID FROM dbo.Config_Endpoints WHERE SistemaOrigen='SAP_SF_SBX' AND NombreEndpoint='EmpEmployment');

IF NOT EXISTS (SELECT 1 FROM dbo.Config_EndpointParams WHERE EndpointID=@EpSF)
BEGIN
    INSERT INTO dbo.Config_EndpointParams (EndpointID, NombreParametro, ValorParametro, EsDinamico, EsActivo) VALUES
    (@EpSF, '$format', 'json', 0, 1),
    (@EpSF, '$inlinecount', 'allpages', 0, 1),
    (@EpSF, '$expand', 'personNav/personalInfoNav,personNav/nationalIdNav,personNav/homeAddressNavDEFLT,jobInfoNav', 0, 1);
    PRINT '[DATA] Params SF';
END
GO
DECLARE @EpSF2 INT = (SELECT EndpointID FROM dbo.Config_Endpoints WHERE SistemaOrigen='SAP_SF_SBX' AND NombreEndpoint='EmpEmployment');
IF NOT EXISTS (SELECT 1 FROM dbo.Config_FieldMappings WHERE EndpointID=@EpSF2)
BEGIN
    INSERT INTO dbo.Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsClaveNegocio, EsActivo) VALUES
    (@EpSF2, '$.userId',               'Value001', 'TEXT', 'userId',               1, 1),  -- clave de negocio
    (@EpSF2, '$.personIdExternal',     'Value002', 'TEXT', 'personIdExternal',     0, 1),
    (@EpSF2, '$.assignmentIdExternal', 'Value003', 'TEXT', 'assignmentIdExternal', 0, 1),
    (@EpSF2, '$.employmentId',         'Value004', 'TEXT', 'employmentId',         0, 1),
    (@EpSF2, '$.startDate',            'Value005', 'TEXT', 'startDate',            0, 1),
    (@EpSF2, '$.personNav.personalInfoNav.results[0].firstName', 'Value016', 'TEXT', 'firstName', 0, 1),
    (@EpSF2, '$.personNav.personalInfoNav.results[0].lastName',  'Value017', 'TEXT', 'lastName',  0, 1),
    (@EpSF2, '$.jobInfoNav.results[0].emplStatusNav.externalCode', 'Value025', 'TEXT', 'employeeStatus', 0, 1);
    PRINT '[DATA] Mappings SF (subconjunto; usar autoconfig para el set completo)';
END
GO
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Interfaces WHERE NombreInterface='SF_EmpEmployment_SBX')
BEGIN
    INSERT INTO dbo.Config_Interfaces (NombreInterface, Descripcion, TipoUnidadTiempo, IntervaloTiempo, EsActivo)
    VALUES ('SF_EmpEmployment_SBX', 'Empleo desde SF Sandbox', 'HORAS', 4, 1);
    DECLARE @IfSF INT = SCOPE_IDENTITY();
    DECLARE @EpSF3 INT = (SELECT EndpointID FROM dbo.Config_Endpoints WHERE SistemaOrigen='SAP_SF_SBX' AND NombreEndpoint='EmpEmployment');
    INSERT INTO dbo.Config_InterfaceSteps (InterfaceID, OrdenPaso, TipoPaso, EndpointID_Inbound, ModoIncremental, EsActivo)
    VALUES (@IfSF, 1, 'INBOUND_API', @EpSF3, 0, 1);
    PRINT '[DATA] Interfaz SF_EmpEmployment_SBX';
END
GO

-- ── Visma (OAuth login password + Azure APIM + multi-tenant X-Tenant-Id) ──
--    Login en /vlwebapiadmin; datos en /search (requiere SubscriptionKey).
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Authentication WHERE SistemaOrigen = 'Visma_AR')
BEGIN
    INSERT INTO dbo.Config_Authentication
        (SistemaOrigen, TipoAuth, AuthURL, MetodoHTTP, Username, Password, OAuthGrantType, JSON_Path_Token, EsActivo)
    VALUES
        ('Visma_AR', 'OAUTH_CLIENT_CRED',
         'https://apim.vismalatam.com/vlwebapiadmin/authentication/login', 'POST',
         'REEMPLAZAR_USUARIO_VISMA', 'REEMPLAZAR_PASSWORD_VISMA', 'password', '$.access_token', 1);
    PRINT '[DATA] Auth Visma_AR';
END
GO
DECLARE @AuthVisma INT = (SELECT AuthID FROM dbo.Config_Authentication WHERE SistemaOrigen = 'Visma_AR');

-- AuthParams de Visma: subscription key (APIM) + paths de tenants para SYNC_TENANTS
IF NOT EXISTS (SELECT 1 FROM dbo.Config_AuthParams WHERE AuthID=@AuthVisma)
BEGIN
    INSERT INTO dbo.Config_AuthParams (AuthID, ParamNombre, ParamValor, EsSensible, EsActivo) VALUES
    (@AuthVisma, 'SubscriptionKey',       'REEMPLAZAR_SUBSCRIPTION_KEY', 1, 1),
    (@AuthVisma, 'SubscriptionKeyHeader', 'Ocp-Apim-Subscription-Key',   0, 1),
    (@AuthVisma, 'TenantHeader',          'X-Tenant-Id',                 0, 1),
    (@AuthVisma, 'TenantCodePath',        '$.Id',                        0, 1),
    (@AuthVisma, 'TenantNamePath',        '$.TenantName',                0, 1);
    PRINT '[DATA] AuthParams Visma';
END
GO
DECLARE @AuthVisma2 INT = (SELECT AuthID FROM dbo.Config_Authentication WHERE SistemaOrigen = 'Visma_AR');

-- Endpoint de tenants (array en raíz; usado por el paso SYNC_TENANTS)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen='Visma_AR' AND NombreEndpoint='Visma_Tenants')
BEGIN
    INSERT INTO dbo.Config_Endpoints
        (SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP,
         TablaStagingDestino, TipoBody, SoportaPaginacion, JSONPath_NodosDatos, EsActivo)
    VALUES
        ('Visma_AR', @AuthVisma2, 'Visma_Tenants',
         'https://apim.vismalatam.com/vlwebapiadmin', '/account/tenants', 'GET',
         'Staging_GenericData', 'NONE', 0, '$', 1);
    PRINT '[DATA] Endpoint Visma_Tenants';
END
GO
DECLARE @AuthVisma3 INT = (SELECT AuthID FROM dbo.Config_Authentication WHERE SistemaOrigen = 'Visma_AR');

-- Endpoint de empleados (PAGE_NUMBER: Page/PageSize, nodo $.paginationList, total $.quantity)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen='Visma_AR' AND NombreEndpoint='Visma_Employees')
BEGIN
    INSERT INTO dbo.Config_Endpoints
        (SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP,
         TablaStagingDestino, TipoBody,
         SoportaPaginacion, TipoPaginacion,
         JSONPath_NodosDatos, JSONPath_TotalRegistros,
         NombreParamPagina, NombreParamTamano, TamanoPagina, PaginaInicial, EsActivo)
    VALUES
        ('Visma_AR', @AuthVisma3, 'Visma_Employees',
         'https://apim.vismalatam.com/search', '/api/search-engines/employees', 'GET',
         'Staging_GenericData', 'NONE',
         1, 'PAGE_NUMBER',
         '$.paginationList', '$.quantity',
         'Page', 'PageSize', 100, 1, 1);
    PRINT '[DATA] Endpoint Visma_Employees';
END
GO
DECLARE @EpVE INT = (SELECT EndpointID FROM dbo.Config_Endpoints WHERE SistemaOrigen='Visma_AR' AND NombreEndpoint='Visma_Employees');
IF NOT EXISTS (SELECT 1 FROM dbo.Config_FieldMappings WHERE EndpointID=@EpVE)
BEGIN
    INSERT INTO dbo.Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsClaveNegocio, EsActivo) VALUES
    (@EpVE, '$.fileNumber',     'Value001', 'TEXT', 'fileNumber',     1, 1),  -- clave de negocio
    (@EpVE, '$.name',           'Value002', 'TEXT', 'name',           0, 1),
    (@EpVE, '$.secondName',     'Value003', 'TEXT', 'secondName',     0, 1),
    (@EpVE, '$.lastName',       'Value004', 'TEXT', 'lastName',       0, 1),
    (@EpVE, '$.secondLastName', 'Value005', 'TEXT', 'secondLastName', 0, 1),
    (@EpVE, '$.document',       'Value006', 'TEXT', 'document',       0, 1),
    (@EpVE, '$.active',         'Value007', 'TEXT', 'active',         0, 1),
    (@EpVE, '$.idPerson',       'Value008', 'TEXT', 'idPerson',       0, 1),
    (@EpVE, '$.hireDate',       'Value009', 'TEXT', 'hireDate',       0, 1);
    PRINT '[DATA] Mappings Visma_Employees';
END
GO

-- Interfaz Bootstrap: refresca tokens y sincroniza tenants (correr primero/más seguido).
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Interfaces WHERE NombreInterface='00_Bootstrap')
BEGIN
    INSERT INTO dbo.Config_Interfaces (NombreInterface, Descripcion, TipoUnidadTiempo, IntervaloTiempo, EsActivo)
    VALUES ('00_Bootstrap', 'Bootstrap: refresh de tokens + sync de tenants', 'MINUTOS', 30, 1);
    DECLARE @IfBoot INT = SCOPE_IDENTITY();
    DECLARE @EpVT INT = (SELECT EndpointID FROM dbo.Config_Endpoints WHERE SistemaOrigen='Visma_AR' AND NombreEndpoint='Visma_Tenants');
    -- Paso 1: AUTH_REFRESH (TenantId se usa como umbral en minutos para este tipo de paso)
    INSERT INTO dbo.Config_InterfaceSteps (InterfaceID, OrdenPaso, TipoPaso, TenantId, EsActivo)
    VALUES (@IfBoot, 1, 'AUTH_REFRESH', '20', 1);
    -- Paso 2: SYNC_TENANTS usando el endpoint de tenants de Visma
    INSERT INTO dbo.Config_InterfaceSteps (InterfaceID, OrdenPaso, TipoPaso, EndpointID_Inbound, EsActivo)
    VALUES (@IfBoot, 2, 'SYNC_TENANTS', @EpVT, 1);
    PRINT '[DATA] Interfaz 00_Bootstrap';
END
GO

-- Interfaz de empleados Visma de un tenant (incremental). TenantId se completa
-- con el TenantCode real que devuelve SYNC_TENANTS (ver vw_TenantsPorSistema).
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Interfaces WHERE NombreInterface='Visma_Employees_Tenant')
BEGIN
    INSERT INTO dbo.Config_Interfaces (NombreInterface, Descripcion, TipoUnidadTiempo, IntervaloTiempo, EsActivo)
    VALUES ('Visma_Employees_Tenant', 'Empleados Visma de un tenant (incremental)', 'HORAS', 6, 1);
    DECLARE @IfVE INT = SCOPE_IDENTITY();
    DECLARE @EpVE2 INT = (SELECT EndpointID FROM dbo.Config_Endpoints WHERE SistemaOrigen='Visma_AR' AND NombreEndpoint='Visma_Employees');
    -- ModoIncremental=1; TenantId='REEMPLAZAR_TENANTCODE' (ej: 252). Un step por tenant que se quiera traer.
    INSERT INTO dbo.Config_InterfaceSteps (InterfaceID, OrdenPaso, TipoPaso, EndpointID_Inbound, TenantId, ModoIncremental, EsActivo)
    VALUES (@IfVE, 1, 'INBOUND_API', @EpVE2, 'REEMPLAZAR_TENANTCODE', 1, 1);
    PRINT '[DATA] Interfaz Visma_Employees_Tenant';
END
GO

-- ── Ejemplo de consolidación (CONSOLIDATE_TRANSFORM con handler StagingToJson) ──
--    Interfaz plantilla que ilustra el patrón Visma → SSFF:
--      Paso 1: INBOUND empleados (tenant)   → staging (clave fileNumber)
--      Paso 2: CONSOLIDATE_TRANSFORM        → arma JSON por empleado → outbound
--      Paso 3: OUTBOUND_API                 → envía a SSFF (endpoint a definir)
--    Config_TransformMappings define el JSON de salida. Ajustar según el contrato
--    real de la API destino (SSFF) cuando esté disponible.
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Interfaces WHERE NombreInterface='Visma_To_SSFF_Ejemplo')
BEGIN
    DECLARE @EpVE3 INT = (SELECT EndpointID FROM dbo.Config_Endpoints WHERE SistemaOrigen='Visma_AR' AND NombreEndpoint='Visma_Employees');
    IF @EpVE3 IS NOT NULL
    BEGIN
        INSERT INTO dbo.Config_Interfaces (NombreInterface, Descripcion, TipoUnidadTiempo, IntervaloTiempo, EsActivo)
        VALUES ('Visma_To_SSFF_Ejemplo', 'Plantilla consolidación Visma → SSFF', 'HORAS', 6, 0); -- EsActivo=0 (plantilla)
        DECLARE @IfVS INT = SCOPE_IDENTITY();

        -- Paso 1: inbound empleados del tenant (incremental). Reemplazar TenantId.
        INSERT INTO dbo.Config_InterfaceSteps (InterfaceID, OrdenPaso, TipoPaso, EndpointID_Inbound, TenantId, ModoIncremental, EsActivo)
        VALUES (@IfVS, 1, 'INBOUND_API', @EpVE3, 'REEMPLAZAR_TENANTCODE', 1, 1);

        -- Paso 2: transform de consolidación (handler genérico). EndpointID_Outbound = destino SSFF (crear aparte).
        INSERT INTO dbo.Config_InterfaceSteps (InterfaceID, OrdenPaso, TipoPaso, TransformHandler, EsActivo)
        VALUES (@IfVS, 2, 'CONSOLIDATE_TRANSFORM', 'StagingToJson', 1);

        -- Mapeo del JSON de salida (ejemplo plano; ajustar a la estructura real de SSFF)
        INSERT INTO dbo.Config_TransformMappings (InterfaceID, CampoDestino, EndpointIDOrigen, NombreCampoOrigen, EsClaveConsolidacion, RutaDestino, Orden, EsActivo) VALUES
        (@IfVS, 'fileNumber', @EpVE3, 'fileNumber', 1, NULL,     1, 1),  -- clave de consolidación
        (@IfVS, 'firstName',  @EpVE3, 'name',       0, 'person', 2, 1),  -- → person.firstName
        (@IfVS, 'lastName',   @EpVE3, 'lastName',   0, 'person', 3, 1),  -- → person.lastName
        (@IfVS, 'document',   @EpVE3, 'document',   0, 'person', 4, 1),  -- → person.document
        (@IfVS, 'hireDate',   @EpVE3, 'hireDate',   0, 'job',    5, 1);  -- → job.hireDate
        PRINT '[DATA] Interfaz Visma_To_SSFF_Ejemplo (plantilla, EsActivo=0)';
    END
END
GO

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
IF COL_LENGTH('dbo.Config_TransformMappings','ExigirEquivalencia') IS NULL
    ALTER TABLE dbo.Config_TransformMappings ADD ExigirEquivalencia BIT NOT NULL DEFAULT 0;
IF COL_LENGTH('dbo.Config_TransformMappings','TratamientoVacio') IS NULL
    ALTER TABLE dbo.Config_TransformMappings ADD TratamientoVacio VARCHAR(10) NOT NULL DEFAULT 'LEGACY';
GO

-- Validación y auditoría de despachos (idempotente para bases existentes).
IF COL_LENGTH('dbo.Config_TransformMappings','EsObligatorio') IS NULL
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

-- Versión del schema
IF NOT EXISTS (SELECT 1 FROM dbo.Schema_Version WHERE Version='2.0')
    INSERT INTO dbo.Schema_Version (Version, Descripcion)
    VALUES ('2.0', 'Tenants, incremental (RecordState+hash), auto-mapeo, SYNC_TENANTS, AUTH_REFRESH, bootstrap, transform consolidacion');
GO

PRINT '=======================================================================';
PRINT ' IntegraRH v2.0 - schema + datos de ejemplo listos.';
PRINT ' Recordá reemplazar los placeholders REEMPLAZAR_* por credenciales reales.';
PRINT ' Fin: ' + CONVERT(VARCHAR(30), GETDATE(), 120);
PRINT '=======================================================================';
GO
