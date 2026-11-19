USE [INTEGRARH_DEV];
SET NOCOUNT ON;

DECLARE @EID INT = 2; -- EndpointID SAP_SF_SBX

-- Params
DELETE FROM dbo.Config_EndpointParams WHERE EndpointID = @EID;
INSERT INTO dbo.Config_EndpointParams (EndpointID, NombreParametro, ValorParametro, EsDinamico, EsActivo)
VALUES
    (@EID, '$format',      'json',     0, 1),
    (@EID, '$inlinecount', 'allpages', 0, 1),
    (@EID, '$expand', 'personNav/personalInfoNav,personNav/nationalIdNav,personNav/homeAddressNavDEFLT,personNav/dateOfBirthNav,jobInfoNav', 0, 1);
PRINT 'Params: ' + CAST(@@ROWCOUNT AS VARCHAR) + ' filas insertadas.';

-- Field Mappings
DELETE FROM dbo.Config_FieldMappings WHERE EndpointID = @EID;
INSERT INTO dbo.Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo)
VALUES
    (@EID, '$.userId',                 'Value001', 'NVARCHAR(MAX)', 'userId',                 1),
    (@EID, '$.personIdExternal',       'Value002', 'NVARCHAR(MAX)', 'personIdExternal',        1),
    (@EID, '$.assignmentIdExternal',   'Value003', 'NVARCHAR(MAX)', 'assignmentIdExternal',    1),
    (@EID, '$.employmentId',           'Value004', 'NVARCHAR(MAX)', 'employmentId',            1),
    (@EID, '$.startDate',              'Value005', 'NVARCHAR(MAX)', 'startDate',               1),
    (@EID, '$.originalStartDate',      'Value006', 'NVARCHAR(MAX)', 'originalStartDate',       1),
    (@EID, '$.seniorityDate',          'Value007', 'NVARCHAR(MAX)', 'seniorityDate',           1),
    (@EID, '$.firstDateWorked',        'Value008', 'NVARCHAR(MAX)', 'firstDateWorked',         1),
    (@EID, '$.benefitsEligibilityStartDate', 'Value009', 'NVARCHAR(MAX)', 'benefitsEligibilityStartDate', 1),
    (@EID, '$.endDate',                'Value010', 'NVARCHAR(MAX)', 'endDate',                 1),
    (@EID, '$.assignmentClass',        'Value011', 'NVARCHAR(MAX)', 'assignmentClass',         1),
    (@EID, '$.isContingentWorker',     'Value012', 'NVARCHAR(MAX)', 'isContingentWorker',      1),
    (@EID, '$.isECRecord',             'Value013', 'NVARCHAR(MAX)', 'isECRecord',              1),
    (@EID, '$.createdBy',              'Value014', 'NVARCHAR(MAX)', 'createdBy',               1),
    (@EID, '$.lastModifiedBy',         'Value015', 'NVARCHAR(MAX)', 'lastModifiedBy',          1),
    (@EID, '$.personNav.personalInfoNav.results[0].firstName',       'Value016', 'NVARCHAR(MAX)', 'firstName',      1),
    (@EID, '$.personNav.personalInfoNav.results[0].lastName',        'Value017', 'NVARCHAR(MAX)', 'lastName',       1),
    (@EID, '$.personNav.personalInfoNav.results[0].gender',          'Value018', 'NVARCHAR(MAX)', 'gender',         1),
    (@EID, '$.personNav.dateOfBirth',                                'Value019', 'NVARCHAR(MAX)', 'dateOfBirth',    1),
    (@EID, '$.personNav.nationalIdNav.results[0].cardType',          'Value020', 'NVARCHAR(MAX)', 'cardType',       1),
    (@EID, '$.personNav.nationalIdNav.results[0].nationalId',        'Value021', 'NVARCHAR(MAX)', 'nationalId',     1),
    (@EID, '$.personNav.homeAddressNavDEFLT.results[0].address1',    'Value022', 'NVARCHAR(MAX)', 'address1',       1),
    (@EID, '$.personNav.homeAddressNavDEFLT.results[0].city',        'Value023', 'NVARCHAR(MAX)', 'city',           1),
    (@EID, '$.jobInfoNav.results[0].eventReason',                    'Value024', 'NVARCHAR(MAX)', 'eventReason',    1),
    (@EID, '$.jobInfoNav.results[0].emplStatusNav.externalCode',     'Value025', 'NVARCHAR(MAX)', 'employeeStatus', 1);
PRINT 'FieldMappings: ' + CAST(@@ROWCOUNT AS VARCHAR) + ' filas insertadas.';

-- Interfaz
UPDATE dbo.Config_Interfaces
SET NombreInterface = 'SF_EmpEmployment_SBX',
    Descripcion = 'Sincronizacion de registros de empleo desde SF Sandbox'
WHERE NombreInterface = 'SF_User_Sync_SBX';
PRINT 'Interfaz renombrada: ' + CAST(@@ROWCOUNT AS VARCHAR) + ' fila.';

-- Verificacion final
SELECT
    e.EndpointID,
    e.NombreEndpoint,
    e.RutaEndpoint,
    e.SoportaPaginacion,
    e.TipoPaginacion,
    e.JSONPath_NodosDatos,
    e.NombreParamPagina,
    e.NombreParamTamano,
    e.TamanoPagina,
    e.PaginaInicial,
    (SELECT COUNT(*) FROM dbo.Config_EndpointParams  WHERE EndpointID = e.EndpointID) AS Params,
    (SELECT COUNT(*) FROM dbo.Config_FieldMappings   WHERE EndpointID = e.EndpointID) AS Mappings
FROM dbo.Config_Endpoints e WHERE e.EndpointID = @EID;
GO
