USE [INTEGRARH_DEV];
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

-- Config_Interfaces
IF OBJECT_ID('dbo.Config_Interfaces', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_Interfaces (
        InterfaceID          INT          IDENTITY(1,1) NOT NULL,
        NombreInterface      VARCHAR(100)               NOT NULL,
        Descripcion          VARCHAR(255)               NULL,
        TipoUnidadTiempo     VARCHAR(20)                NOT NULL DEFAULT 'MINUTOS',
        IntervaloTiempo      INT                        NOT NULL DEFAULT 60,
        HoraInicio           TIME(0)                    NULL     DEFAULT '00:00:00',
        HoraFinPermitida     TIME(0)                    NULL     DEFAULT '23:59:59',
        UltimaEjecucion      DATETIME                   NULL,
        ProximaEjecucion     DATETIME                   NULL,
        EsActivo             BIT                        NOT NULL DEFAULT 1,
        FechaCreacion        DATETIME                   NOT NULL DEFAULT GETDATE(),
        CONSTRAINT PK_ConfigInterfaces  PRIMARY KEY CLUSTERED (InterfaceID),
        CONSTRAINT UQ_Interface_Nombre  UNIQUE (NombreInterface)
    );
    PRINT '[OK] Config_Interfaces creada.';
END
ELSE PRINT '[SKIP] Config_Interfaces ya existe.';
GO

-- Config_InterfaceTipos (diccionario de tipos + flags de capacidad)
IF OBJECT_ID('dbo.Config_InterfaceTipos', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_InterfaceTipos (
        TipoInterfaceID         INT          IDENTITY(1,1) NOT NULL,
        Codigo                  VARCHAR(30)                NOT NULL,
        Nombre                  VARCHAR(100)               NOT NULL,
        Descripcion             VARCHAR(255)               NULL,
        SoloLectura             BIT                        NOT NULL DEFAULT 0,
        EsSistema               BIT                        NOT NULL DEFAULT 0,
        RequiereResguardoReal   BIT                        NOT NULL DEFAULT 0,
        ModoCatalogo            BIT                        NOT NULL DEFAULT 0,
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

-- Columna de clasificación en Config_Interfaces (idempotente)
IF COL_LENGTH('dbo.Config_Interfaces', 'TipoInterfaceID') IS NULL
    ALTER TABLE dbo.Config_Interfaces ADD TipoInterfaceID INT NULL;
GO

-- Config_InterfaceSteps
IF OBJECT_ID('dbo.Config_InterfaceSteps', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_InterfaceSteps (
        StepID               INT          IDENTITY(1,1) NOT NULL,
        InterfaceID          INT                        NOT NULL,
        OrdenPaso            INT                        NOT NULL,
        TipoPaso             VARCHAR(30)                NOT NULL,
        EndpointID_Inbound   INT                        NULL,
        EndpointID_Outbound  INT                        NULL,
        TransformHandler     VARCHAR(255)               NULL,
        EsActivo             BIT                        NOT NULL DEFAULT 1,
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

-- Log_ExecutionBatches
IF OBJECT_ID('dbo.Log_ExecutionBatches', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Log_ExecutionBatches (
        LoteID                      BIGINT       IDENTITY(10001,1) NOT NULL,
        InterfaceID                 INT                            NULL,
        EndpointID                  INT                            NULL,
        SistemaOrigen               VARCHAR(100)                   NOT NULL,
        NombreInterface             VARCHAR(100)                   NOT NULL,
        Estado                      VARCHAR(30)                    NOT NULL DEFAULT 'EN_PROCESO',
        FechaInicio                 DATETIME                       NOT NULL DEFAULT GETDATE(),
        FechaFin                    DATETIME                       NULL,
        TiempoTotal_Ms              INT                            NULL,
        TotalRegistrosProcesados    INT                            NOT NULL DEFAULT 0,
        HostEjecucion               VARCHAR(100)                   NULL,
        UsuarioEjecucion            VARCHAR(100)                   NULL,
        ModoEjecucion               VARCHAR(30)                    NULL,
        MensajeErrorGeneral         NVARCHAR(MAX)                  NULL,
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

-- Log_ExecutionSteps
IF OBJECT_ID('dbo.Log_ExecutionSteps', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Log_ExecutionSteps (
        StepID              BIGINT       IDENTITY(1,1) NOT NULL,
        LoteID              BIGINT                     NOT NULL,
        PasoNumero          INT                        NOT NULL,
        NombrePaso          VARCHAR(100)               NOT NULL,
        EstadoPaso          VARCHAR(30)                NOT NULL DEFAULT 'INICIADO',
        FechaInicio         DATETIME                   NOT NULL DEFAULT GETDATE(),
        FechaFin            DATETIME                   NULL,
        Duracion_Ms         INT                        NULL,
        RegistrosAfectados  INT                        NOT NULL DEFAULT 0,
        HTTP_StatusCode     INT                        NULL,
        ContextoPayload     NVARCHAR(MAX)              NULL,
        DetalleError        NVARCHAR(MAX)              NULL,
        FechaCreacion       DATETIME                   NOT NULL DEFAULT GETDATE(),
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

-- Outbound_PayloadQueue
IF OBJECT_ID('dbo.Outbound_PayloadQueue', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Outbound_PayloadQueue (
        OutboundID          BIGINT       IDENTITY(1,1) NOT NULL,
        LoteID              BIGINT                     NOT NULL,
        InterfaceID         INT                        NOT NULL,
        EndpointID_Destino  INT                        NOT NULL,
        PayloadJSON         NVARCHAR(MAX)              NOT NULL,
        Estado              VARCHAR(30)                NOT NULL DEFAULT 'PENDIENTE',
        Intentos            INT                        NOT NULL DEFAULT 0,
        HTTP_StatusCode     INT                        NULL,
        RespuestaDestino    NVARCHAR(MAX)              NULL,
        DetalleError        NVARCHAR(MAX)              NULL,
        FechaCreacion       DATETIME                   NOT NULL DEFAULT GETDATE(),
        FechaEnvio          DATETIME                   NULL,
        PathVariables       NVARCHAR(MAX)              NULL,
        CONSTRAINT PK_OutboundPayloadQueue  PRIMARY KEY CLUSTERED (OutboundID),
        CONSTRAINT FK_Outbound_Endpoint     FOREIGN KEY (EndpointID_Destino)
            REFERENCES dbo.Config_Endpoints(EndpointID),
        CONSTRAINT FK_Outbound_Interface    FOREIGN KEY (InterfaceID)
            REFERENCES dbo.Config_Interfaces(InterfaceID),
        CONSTRAINT FK_Outbound_Lote         FOREIGN KEY (LoteID)
            REFERENCES dbo.Log_ExecutionBatches(LoteID)
    );
    CREATE NONCLUSTERED INDEX IX_Outbound_Estado
        ON dbo.Outbound_PayloadQueue (Estado, FechaCreacion);
    PRINT '[OK] Outbound_PayloadQueue creada.';
END
ELSE PRINT '[SKIP] Outbound_PayloadQueue ya existe.';
GO

-- Log_PaginacionInbound
IF OBJECT_ID('dbo.Log_PaginacionInbound', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Log_PaginacionInbound (
        PaginacionID        BIGINT       IDENTITY(1,1) NOT NULL,
        LoteID              BIGINT                     NOT NULL,
        EndpointID          INT                        NOT NULL,
        NumeroPagina        INT                        NOT NULL,
        TotalPaginas        INT                        NULL,
        TotalRegistros      INT                        NULL,
        RegistrosPagina     INT                        NOT NULL DEFAULT 0,
        Estado              VARCHAR(30)                NOT NULL DEFAULT 'EN_PROCESO',
        HTTP_StatusCode     INT                        NULL,
        DetalleError        NVARCHAR(MAX)              NULL,
        FechaInicio         DATETIME                   NULL,
        FechaFin            DATETIME                   NULL,
        Duracion_Ms         INT                        NULL,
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

-- Vista: interfaces pendientes de ejecución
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
  AND CAST(GETDATE() AS TIME)
      BETWEEN ISNULL(HoraInicio, '00:00:00')
          AND ISNULL(HoraFinPermitida, '23:59:59');
GO
PRINT '[OK] vw_InterfacesPendientes creada.';

-- Vista: monitor de ejecuciones
CREATE OR ALTER VIEW dbo.vw_Monitor_Ejecuciones AS
SELECT
    b.LoteID,
    b.NombreInterface,
    b.SistemaOrigen,
    b.Estado            AS EstadoLote,
    b.FechaInicio       AS InicioLote,
    b.TiempoTotal_Ms,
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
GO

-- Config_InterfaceCheckpoint (watermark del descubrimiento incremental por valor observado)
IF OBJECT_ID('dbo.Config_InterfaceCheckpoint', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Config_InterfaceCheckpoint (
        InterfaceID        INT          NOT NULL,
        EndpointID         INT          NOT NULL,
        UltimoCheckpoint   NVARCHAR(64) NOT NULL,   -- valor canonico segun CheckpointTipo
        UltimoLoteID       INT          NULL,
        FechaActualizacion DATETIME2    NOT NULL DEFAULT GETDATE(),
        CONSTRAINT PK_InterfaceCheckpoint PRIMARY KEY CLUSTERED (InterfaceID, EndpointID)
    );
    PRINT '[OK] Config_InterfaceCheckpoint creada.';
END
ELSE PRINT '[SKIP] Config_InterfaceCheckpoint ya existe.';
GO

-- Columnas de checkpoint en Config_Endpoints (idempotente)
IF COL_LENGTH('dbo.Config_Endpoints', 'CheckpointHabilitado') IS NULL
    ALTER TABLE dbo.Config_Endpoints ADD CheckpointHabilitado BIT NOT NULL DEFAULT 0;
IF COL_LENGTH('dbo.Config_Endpoints', 'CheckpointCampo') IS NULL
    ALTER TABLE dbo.Config_Endpoints ADD CheckpointCampo VARCHAR(255) NULL;
IF COL_LENGTH('dbo.Config_Endpoints', 'CheckpointTipo') IS NULL
    ALTER TABLE dbo.Config_Endpoints ADD CheckpointTipo VARCHAR(20) NULL;
IF COL_LENGTH('dbo.Config_Endpoints', 'CheckpointOperador') IS NULL
    ALTER TABLE dbo.Config_Endpoints ADD CheckpointOperador VARCHAR(5) NULL;
GO

-- Columna de endpoint virtual/sin API en Config_Endpoints (idempotente)
IF COL_LENGTH('dbo.Config_Endpoints', 'SinApi') IS NULL
    ALTER TABLE dbo.Config_Endpoints ADD SinApi BIT NOT NULL DEFAULT 0;
GO

-- Ensanchar Staging_GenericData a Value051..Value200 en bases SQL Server ya creadas
-- con el tope histórico de 50 (espejo del ALTER idempotente de EnsureSchemaAsync en SQLite).
IF OBJECT_ID('dbo.Staging_GenericData', 'U') IS NOT NULL
BEGIN
    DECLARE @i INT = 51, @col NVARCHAR(10);
    WHILE @i <= 200
    BEGIN
        SET @col = 'Value' + RIGHT('000' + CAST(@i AS VARCHAR(3)), 3);
        IF COL_LENGTH('dbo.Staging_GenericData', @col) IS NULL
            EXEC(N'ALTER TABLE dbo.Staging_GenericData ADD ' + @col + N' NVARCHAR(MAX) NULL;');
        SET @i = @i + 1;
    END
    PRINT '[OK] Staging_GenericData ensanchada a Value200.';
END
ELSE PRINT '[SKIP] Staging_GenericData no existe; se creará con Value001..Value200.';
GO

-- Staging_Catalogo (catálogo persistente por endpoint+tenant; versión única, sin LoteID,
-- provenance AUTO/MANUAL y baja lógica). Fuera de la purga histórica. Es nueva: se crea
-- directo con Value001..Value200 (no hay versión legacy que ensanchar).
IF OBJECT_ID('dbo.Staging_Catalogo', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Staging_Catalogo (
        CatalogoID          BIGINT       IDENTITY(1,1) NOT NULL,
        EndpointID          INT                        NOT NULL,
        TenantId            VARCHAR(100)               NOT NULL DEFAULT '',
        ClaveNegocio        NVARCHAR(255)              NOT NULL,
        HashContenido       VARCHAR(64)                NULL,
        Origen              VARCHAR(10)                NOT NULL DEFAULT 'AUTO',
        EsVigente           BIT                        NOT NULL DEFAULT 1,
        UltimoLoteID        BIGINT                     NULL,
        ModificadoPor       NVARCHAR(100)              NULL,
        FechaPrimera        DATETIME                   NOT NULL DEFAULT GETDATE(),
        FechaUltima         DATETIME                   NOT NULL DEFAULT GETDATE(),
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
        CONSTRAINT PK_StagingCatalogo  PRIMARY KEY CLUSTERED (CatalogoID),
        CONSTRAINT UQ_Catalogo_Clave   UNIQUE (EndpointID, TenantId, ClaveNegocio)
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

PRINT '';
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
PRINT '=== Schema INTEGRARH_DEV completo. ===';
GO
