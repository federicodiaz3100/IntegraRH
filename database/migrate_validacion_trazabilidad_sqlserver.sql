-- Migración equivalente para SQL Server. Ejecutar después del schema base.
-- No modifica configuración de interfaces ni payloads históricos.
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.Config_TransformMappings','U') IS NOT NULL
    AND COL_LENGTH('dbo.Config_TransformMappings','EsObligatorio') IS NULL
    ALTER TABLE dbo.Config_TransformMappings ADD EsObligatorio BIT NOT NULL DEFAULT 0;
IF COL_LENGTH('dbo.Config_InterfaceSteps','RequiereReconciliacionID') IS NULL
    ALTER TABLE dbo.Config_InterfaceSteps ADD RequiereReconciliacionID INT NULL;
IF OBJECT_ID('dbo.Config_ReconciliacionCampos','U') IS NOT NULL
    AND COL_LENGTH('dbo.Config_ReconciliacionCampos','Normalizacion') IS NULL
    ALTER TABLE dbo.Config_ReconciliacionCampos ADD Normalizacion NVARCHAR(20) NULL;
IF COL_LENGTH('dbo.Outbound_PayloadQueue','MotivoBloqueo') IS NULL
    ALTER TABLE dbo.Outbound_PayloadQueue ADD MotivoBloqueo NVARCHAR(500) NULL;
IF COL_LENGTH('dbo.Outbound_PayloadQueue','FechaBloqueo') IS NULL
    ALTER TABLE dbo.Outbound_PayloadQueue ADD FechaBloqueo DATETIME2 NULL;
IF COL_LENGTH('dbo.Log_ExecutionSteps','BloqueosValidacion') IS NULL
    ALTER TABLE dbo.Log_ExecutionSteps ADD BloqueosValidacion INT NULL;

-- Sin FK a origen/cola: las referencias sobreviven a la retención del lote de origen.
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
COMMIT;
GO
