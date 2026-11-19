USE [INTEGRARH_DEV];
GO
SET NOCOUNT ON;

PRINT '=== Migrando configuración SSFF Sandbox desde API_SOLUTION_INTEGRATOR ===';
PRINT '';

-- ============================================================================
-- 1. ACTUALIZAR CREDENCIALES REALES EN Config_Authentication
-- ============================================================================
UPDATE dbo.Config_Authentication SET
    Username           = 'ddeagustini@SFCPART000511',
    Password           = '#B25nQtB&PXXj9Ah',
    FechaActualizacion = GETDATE()
WHERE SistemaOrigen = 'SAP_SF_SBX';

PRINT '[OK] Credenciales SF Sandbox actualizadas (AuthID = ' +
      CAST((SELECT AuthID FROM dbo.Config_Authentication WHERE SistemaOrigen = 'SAP_SF_SBX') AS VARCHAR) + ').';

-- ============================================================================
-- 2. ACTUALIZAR ENDPOINT — EmpEmployment con $expand para campos anidados
--    El $expand le dice a SF que incluya las navegaciones en la misma respuesta,
--    evitando llamadas adicionales para obtener nombre, apellido, etc.
-- ============================================================================
UPDATE dbo.Config_Endpoints SET
    NombreEndpoint      = 'EmpEmployment',
    RutaEndpoint        = '/odata/v2/EmpEmployment',
    -- $expand trae personNav con sus sub-navegaciones en la misma respuesta
    -- $select limita los campos para no recibir un JSON innecesariamente grande
    -- Estos parámetros se cargan como Config_EndpointParams a continuación
    SoportaPaginacion   = 1,
    TipoPaginacion      = 'OFFSET',
    JSONPath_NodosDatos = '$.d.results',
    JSONPath_TotalRegistros = '$.d.__count',
    NombreParamPagina   = '$skip',
    NombreParamTamano   = '$top',
    TamanoPagina        = 100,
    PaginaInicial       = 0
WHERE SistemaOrigen = 'SAP_SF_SBX' AND NombreEndpoint = 'User';

DECLARE @EndpointID_SF INT = (
    SELECT EndpointID FROM dbo.Config_Endpoints
    WHERE SistemaOrigen = 'SAP_SF_SBX' AND NombreEndpoint = 'EmpEmployment'
);

PRINT '[OK] Endpoint actualizado a EmpEmployment. EndpointID = ' + CAST(@EndpointID_SF AS VARCHAR);

-- ============================================================================
-- 3. PARÁMETROS DEL ENDPOINT — $format, $expand, $inlinecount
--    Estos van como query params en la URL, no como headers
-- ============================================================================
-- Limpiar params anteriores si existieran
DELETE FROM dbo.Config_EndpointParams WHERE EndpointID = @EndpointID_SF;

INSERT INTO dbo.Config_EndpointParams (EndpointID, NombreParametro, ValorParametro, EsDinamico, EsActivo)
VALUES
    -- Forzar respuesta en JSON (SF default es XML en OData v2)
    (@EndpointID_SF, '$format',      'json',    0, 1),
    -- Incluir conteo total para saber cuántas páginas hay
    (@EndpointID_SF, '$inlinecount', 'allpages', 0, 1),
    -- Traer navegaciones relacionadas en la misma respuesta
    -- personNav trae datos de la persona (nombre, apellido, fecha nac., documentos)
    -- jobInfoNav trae datos del puesto actual
    (@EndpointID_SF, '$expand',
     'personNav/personalInfoNav,personNav/nationalIdNav,personNav/homeAddressNavDEFLT,personNav/dateOfBirthNav,jobInfoNav',
     0, 1);

PRINT '[OK] Parámetros de endpoint insertados ($format, $inlinecount, $expand).';

-- ============================================================================
-- 4. FIELD MAPPINGS — Reemplazar con los 25 campos reales de la base original
--    Incluye los paths anidados con results[0] que serán resueltos por
--    el nuevo JsonExtractor mejorado en IntegraRH.Engine
-- ============================================================================
DELETE FROM dbo.Config_FieldMappings WHERE EndpointID = @EndpointID_SF;

INSERT INTO dbo.Config_FieldMappings
    (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo)
VALUES
    -- Campos planos directos de EmpEmployment
    (@EndpointID_SF, '$.userId',                 'Value001', 'NVARCHAR(MAX)', 'userId',                 1),
    (@EndpointID_SF, '$.personIdExternal',        'Value002', 'NVARCHAR(MAX)', 'personIdExternal',        1),
    (@EndpointID_SF, '$.assignmentIdExternal',    'Value003', 'NVARCHAR(MAX)', 'assignmentIdExternal',    1),
    (@EndpointID_SF, '$.employmentId',            'Value004', 'NVARCHAR(MAX)', 'employmentId',            1),
    (@EndpointID_SF, '$.startDate',               'Value005', 'NVARCHAR(MAX)', 'startDate',               1),
    (@EndpointID_SF, '$.originalStartDate',       'Value006', 'NVARCHAR(MAX)', 'originalStartDate',       1),
    (@EndpointID_SF, '$.seniorityDate',           'Value007', 'NVARCHAR(MAX)', 'seniorityDate',           1),
    (@EndpointID_SF, '$.firstDateWorked',         'Value008', 'NVARCHAR(MAX)', 'firstDateWorked',         1),
    (@EndpointID_SF, '$.benefitsEligibilityStartDate', 'Value009', 'NVARCHAR(MAX)', 'benefitsEligibilityStartDate', 1),
    (@EndpointID_SF, '$.endDate',                 'Value010', 'NVARCHAR(MAX)', 'endDate',                 1),
    (@EndpointID_SF, '$.assignmentClass',         'Value011', 'NVARCHAR(MAX)', 'assignmentClass',         1),
    (@EndpointID_SF, '$.isContingentWorker',      'Value012', 'NVARCHAR(MAX)', 'isContingentWorker',      1),
    (@EndpointID_SF, '$.isECRecord',              'Value013', 'NVARCHAR(MAX)', 'isECRecord',              1),
    (@EndpointID_SF, '$.createdBy',               'Value014', 'NVARCHAR(MAX)', 'createdBy',               1),
    (@EndpointID_SF, '$.lastModifiedBy',          'Value015', 'NVARCHAR(MAX)', 'lastModifiedBy',          1),
    -- Campos anidados via personNav — requieren JsonExtractor con soporte de results[N]
    (@EndpointID_SF, '$.personNav.personalInfoNav.results[0].firstName',  'Value016', 'NVARCHAR(MAX)', 'firstName',  1),
    (@EndpointID_SF, '$.personNav.personalInfoNav.results[0].lastName',   'Value017', 'NVARCHAR(MAX)', 'lastName',   1),
    (@EndpointID_SF, '$.personNav.personalInfoNav.results[0].gender',     'Value018', 'NVARCHAR(MAX)', 'gender',     1),
    (@EndpointID_SF, '$.personNav.dateOfBirth',                           'Value019', 'NVARCHAR(MAX)', 'dateOfBirth', 1),
    (@EndpointID_SF, '$.personNav.nationalIdNav.results[0].cardType',     'Value020', 'NVARCHAR(MAX)', 'cardType',   1),
    (@EndpointID_SF, '$.personNav.nationalIdNav.results[0].nationalId',   'Value021', 'NVARCHAR(MAX)', 'nationalId', 1),
    (@EndpointID_SF, '$.personNav.homeAddressNavDEFLT.results[0].address1', 'Value022', 'NVARCHAR(MAX)', 'address1', 1),
    (@EndpointID_SF, '$.personNav.homeAddressNavDEFLT.results[0].city',   'Value023', 'NVARCHAR(MAX)', 'city',       1),
    (@EndpointID_SF, '$.jobInfoNav.results[0].eventReason',               'Value024', 'NVARCHAR(MAX)', 'eventReason', 1),
    (@EndpointID_SF, '$.jobInfoNav.results[0].emplStatusNav.externalCode', 'Value025', 'NVARCHAR(MAX)', 'employeeStatus', 1);

PRINT '[OK] FieldMappings migrados: 25 campos (15 planos + 10 anidados).';

-- ============================================================================
-- 5. ACTUALIZAR NOMBRE DE LA INTERFAZ para reflejar la entidad real
-- ============================================================================
UPDATE dbo.Config_Interfaces SET
    NombreInterface = 'SF_EmpEmployment_SBX',
    Descripcion     = 'Sincronización de registros de empleo (EmpEmployment) desde SF Sandbox'
WHERE NombreInterface = 'SF_User_Sync_SBX';

PRINT '[OK] Interfaz renombrada a SF_EmpEmployment_SBX.';

-- ============================================================================
-- 6. RESUMEN FINAL
-- ============================================================================
PRINT '';
PRINT '=== Resumen post-migración ===';

SELECT 'Auth'           AS Objeto, SistemaOrigen AS Detalle, TipoAuth AS Info
FROM dbo.Config_Authentication WHERE SistemaOrigen = 'SAP_SF_SBX'
UNION ALL
SELECT 'Endpoint', NombreEndpoint, URL_Base + RutaEndpoint
FROM dbo.Config_Endpoints WHERE SistemaOrigen = 'SAP_SF_SBX'
UNION ALL
SELECT 'Params (' + CAST(COUNT(*) AS VARCHAR) + ')', '$format/$inlinecount/$expand', 'ver Config_EndpointParams'
FROM dbo.Config_EndpointParams
WHERE EndpointID = (SELECT EndpointID FROM dbo.Config_Endpoints WHERE SistemaOrigen = 'SAP_SF_SBX' AND NombreEndpoint = 'EmpEmployment')
UNION ALL
SELECT 'FieldMappings (' + CAST(COUNT(*) AS VARCHAR) + ')', 'Value001..Value025', '15 planos + 10 anidados'
FROM dbo.Config_FieldMappings
WHERE EndpointID = (SELECT EndpointID FROM dbo.Config_Endpoints WHERE SistemaOrigen = 'SAP_SF_SBX' AND NombreEndpoint = 'EmpEmployment')
UNION ALL
SELECT 'Interfaz', NombreInterface, TipoUnidadTiempo + ' / cada ' + CAST(IntervaloTiempo AS VARCHAR) + ' hs'
FROM dbo.Config_Interfaces WHERE NombreInterface = 'SF_EmpEmployment_SBX';

GO
