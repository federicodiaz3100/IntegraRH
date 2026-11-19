USE [INTEGRARH_DEV];
GO

SET NOCOUNT ON;

PRINT '=== Insertando datos de configuración de prueba ===';

-- ============================================================================
-- GEOVICTORIA — Auth + Endpoint + FieldMappings + Interface
-- ============================================================================

-- 1. Autenticación GeoVictoria (API_KEY)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Authentication WHERE SistemaOrigen = 'GeoVictoria')
BEGIN
    INSERT INTO dbo.Config_Authentication
        (SistemaOrigen, TipoAuth, ApiKey, MetodoHTTP, EsActivo)
    VALUES
        ('GeoVictoria', 'API_KEY', 'REEMPLAZAR_CON_API_KEY_REAL', 'GET', 1);
    PRINT '[OK] Auth GeoVictoria insertada. AuthID = ' + CAST(SCOPE_IDENTITY() AS VARCHAR);
END
ELSE PRINT '[SKIP] Auth GeoVictoria ya existe.';

DECLARE @AuthID_GV INT = (SELECT AuthID FROM dbo.Config_Authentication WHERE SistemaOrigen = 'GeoVictoria');

-- Parámetros del header de API Key
IF NOT EXISTS (SELECT 1 FROM dbo.Config_AuthParams WHERE AuthID = @AuthID_GV AND ParamNombre = 'KeyHeaderName')
BEGIN
    INSERT INTO dbo.Config_AuthParams (AuthID, ParamNombre, ParamValor, EsSensible) VALUES
        (@AuthID_GV, 'KeyHeaderName', 'Authorization', 0),
        (@AuthID_GV, 'KeyPrefix',     'Bearer ',       0);
    PRINT '[OK] AuthParams GeoVictoria insertados.';
END

-- 2. Endpoint GeoVictoria Punches
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen = 'GeoVictoria' AND NombreEndpoint = 'Punches')
BEGIN
    INSERT INTO dbo.Config_Endpoints (
        SistemaOrigen, AuthID, NombreEndpoint,
        URL_Base, RutaEndpoint, MetodoHTTP,
        TablaStagingDestino, TipoBody,
        SoportaPaginacion, TipoPaginacion,
        JSONPath_PaginaActual, JSONPath_TotalPaginas, JSONPath_EsUltimaPagina,
        JSONPath_NodosDatos, NombreParamPagina, NombreParamTamano,
        TamanoPagina, PaginaInicial, EsActivo
    ) VALUES (
        'GeoVictoria', @AuthID_GV, 'Punches',
        'https://api.geovictoria.com', '/api/v1/punch/getpunches', 'GET',
        'dbo.Staging_GenericData', 'NONE',
        1, 'PAGE_NUMBER',
        '$.CurrentPage', '$.TotalOfPages', '$.IsLastPage',
        '$.Punches', 'page', 'pageSize', 100, 1, 1
    );
    PRINT '[OK] Endpoint GeoVictoria Punches insertado. EndpointID = ' + CAST(SCOPE_IDENTITY() AS VARCHAR);
END
ELSE PRINT '[SKIP] Endpoint GeoVictoria ya existe.';

DECLARE @EndpointID_GV INT = (
    SELECT EndpointID FROM dbo.Config_Endpoints
    WHERE SistemaOrigen = 'GeoVictoria' AND NombreEndpoint = 'Punches'
);

-- 3. Field Mappings GeoVictoria (JSON de ejemplo analizado en sesión anterior)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_FieldMappings WHERE EndpointID = @EndpointID_GV)
BEGIN
    INSERT INTO dbo.Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo)
    VALUES
        (@EndpointID_GV, '$.Type',             'Value001', 'NVARCHAR(MAX)', 'Type',             1),
        (@EndpointID_GV, '$.Date',             'Value002', 'NVARCHAR(MAX)', 'Date',             1),
        (@EndpointID_GV, '$.Origin',           'Value003', 'NVARCHAR(MAX)', 'Origin',           1),
        (@EndpointID_GV, '$.GroupDescription', 'Value004', 'NVARCHAR(MAX)', 'GroupDescription', 1),
        (@EndpointID_GV, '$.UploadDate',       'Value005', 'NVARCHAR(MAX)', 'UploadDate',       1),
        (@EndpointID_GV, '$.ShiftPunchType',   'Value006', 'NVARCHAR(MAX)', 'ShiftPunchType',   1),
        (@EndpointID_GV, '$.UserIdentifier',   'Value007', 'NVARCHAR(MAX)', 'UserIdentifier',   1),
        (@EndpointID_GV, '$.AssignedInBook',   'Value008', 'NVARCHAR(MAX)', 'AssignedInBook',   1),
        (@EndpointID_GV, '$.BoxSn',            'Value009', 'NVARCHAR(MAX)', 'BoxSn',            1),
        (@EndpointID_GV, '$.IdTask',           'Value010', 'NVARCHAR(MAX)', 'IdTask',           1),
        (@EndpointID_GV, '$.IdProject',        'Value011', 'NVARCHAR(MAX)', 'IdProject',        1),
        (@EndpointID_GV, '$.PunchId',          'Value012', 'NVARCHAR(MAX)', 'PunchId',          1),
        (@EndpointID_GV, '$.Checksum',         'Value013', 'NVARCHAR(MAX)', 'Checksum',         1);
    PRINT '[OK] FieldMappings GeoVictoria insertados (13 campos).';
END
ELSE PRINT '[SKIP] FieldMappings GeoVictoria ya existen.';

-- 4. Interfaz GeoVictoria — scheduling cada 1 hora entre 06:00 y 22:00
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Interfaces WHERE NombreInterface = 'GeoVictoria_Punches')
BEGIN
    INSERT INTO dbo.Config_Interfaces
        (NombreInterface, Descripcion, TipoUnidadTiempo, IntervaloTiempo,
         HoraInicio, HoraFinPermitida, EsActivo)
    VALUES
        ('GeoVictoria_Punches', 'Sincronización de marcaciones desde GeoVictoria',
         'HORAS', 1, '06:00:00', '22:00:00', 1);
    PRINT '[OK] Interfaz GeoVictoria_Punches insertada. InterfaceID = ' + CAST(SCOPE_IDENTITY() AS VARCHAR);
END
ELSE PRINT '[SKIP] Interfaz GeoVictoria_Punches ya existe.';

DECLARE @InterfaceID_GV INT = (SELECT InterfaceID FROM dbo.Config_Interfaces WHERE NombreInterface = 'GeoVictoria_Punches');

-- 5. Step inbound para GeoVictoria
IF NOT EXISTS (SELECT 1 FROM dbo.Config_InterfaceSteps WHERE InterfaceID = @InterfaceID_GV AND OrdenPaso = 1)
BEGIN
    INSERT INTO dbo.Config_InterfaceSteps
        (InterfaceID, OrdenPaso, TipoPaso, EndpointID_Inbound, EsActivo)
    VALUES
        (@InterfaceID_GV, 1, 'INBOUND_API', @EndpointID_GV, 1);
    PRINT '[OK] Step INBOUND GeoVictoria insertado.';
END

-- ============================================================================
-- SAP SUCCESSFACTORS SANDBOX — Auth + Endpoint + FieldMappings + Interface
-- ============================================================================

-- 1. Autenticación SF Sandbox (BASIC)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Authentication WHERE SistemaOrigen = 'SAP_SF_SBX')
BEGIN
    INSERT INTO dbo.Config_Authentication
        (SistemaOrigen, TipoAuth, Username, Password, MetodoHTTP, EsActivo)
    VALUES
        ('SAP_SF_SBX', 'BASIC', 'REEMPLAZAR_CON_USUARIO_SF', 'REEMPLAZAR_CON_PASSWORD_SF', 'GET', 1);
    PRINT '[OK] Auth SF Sandbox insertada. AuthID = ' + CAST(SCOPE_IDENTITY() AS VARCHAR);
END
ELSE PRINT '[SKIP] Auth SF Sandbox ya existe.';

DECLARE @AuthID_SF INT = (SELECT AuthID FROM dbo.Config_Authentication WHERE SistemaOrigen = 'SAP_SF_SBX');

-- 2. Endpoint SF Sandbox — entidad User OData v2
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen = 'SAP_SF_SBX' AND NombreEndpoint = 'User')
BEGIN
    INSERT INTO dbo.Config_Endpoints (
        SistemaOrigen, AuthID, NombreEndpoint,
        URL_Base, RutaEndpoint, MetodoHTTP,
        TablaStagingDestino, TipoBody,
        SoportaPaginacion, TipoPaginacion,
        JSONPath_NodosDatos,
        JSONPath_TotalRegistros,
        NombreParamPagina, NombreParamTamano,
        TamanoPagina, PaginaInicial, EsActivo
    ) VALUES (
        'SAP_SF_SBX', @AuthID_SF, 'User',
        'https://apisalesdemo8.successfactors.com', '/odata/v2/User?$format=json', 'GET',
        'dbo.Staging_GenericData', 'NONE',
        1, 'OFFSET',
        '$.d.results',
        '$.d.__count',
        '$skip', '$top', 100, 0, 1
    );
    PRINT '[OK] Endpoint SF Sandbox User insertado. EndpointID = ' + CAST(SCOPE_IDENTITY() AS VARCHAR);
END
ELSE PRINT '[SKIP] Endpoint SF Sandbox User ya existe.';

DECLARE @EndpointID_SF INT = (
    SELECT EndpointID FROM dbo.Config_Endpoints
    WHERE SistemaOrigen = 'SAP_SF_SBX' AND NombreEndpoint = 'User'
);

-- 3. Field Mappings SF — campos típicos de la entidad User
IF NOT EXISTS (SELECT 1 FROM dbo.Config_FieldMappings WHERE EndpointID = @EndpointID_SF)
BEGIN
    INSERT INTO dbo.Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo)
    VALUES
        (@EndpointID_SF, '$.userId',          'Value001', 'NVARCHAR(MAX)', 'userId',          1),
        (@EndpointID_SF, '$.firstName',       'Value002', 'NVARCHAR(MAX)', 'firstName',       1),
        (@EndpointID_SF, '$.lastName',        'Value003', 'NVARCHAR(MAX)', 'lastName',        1),
        (@EndpointID_SF, '$.email',           'Value004', 'NVARCHAR(MAX)', 'email',           1),
        (@EndpointID_SF, '$.department',      'Value005', 'NVARCHAR(MAX)', 'department',      1),
        (@EndpointID_SF, '$.jobTitle',        'Value006', 'NVARCHAR(MAX)', 'jobTitle',        1),
        (@EndpointID_SF, '$.location',        'Value007', 'NVARCHAR(MAX)', 'location',        1),
        (@EndpointID_SF, '$.hireDate',        'Value008', 'NVARCHAR(MAX)', 'hireDate',        1),
        (@EndpointID_SF, '$.status',          'Value009', 'NVARCHAR(MAX)', 'status',          1),
        (@EndpointID_SF, '$.managerId',       'Value010', 'NVARCHAR(MAX)', 'managerId',       1),
        (@EndpointID_SF, '$.custom01',        'Value011', 'NVARCHAR(MAX)', 'custom01',        1),
        (@EndpointID_SF, '$.custom02',        'Value012', 'NVARCHAR(MAX)', 'custom02',        1);
    PRINT '[OK] FieldMappings SF Sandbox insertados (12 campos).';
END
ELSE PRINT '[SKIP] FieldMappings SF Sandbox ya existen.';

-- 4. Interfaz SF Sandbox — scheduling cada 4 horas
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Interfaces WHERE NombreInterface = 'SF_User_Sync_SBX')
BEGIN
    INSERT INTO dbo.Config_Interfaces
        (NombreInterface, Descripcion, TipoUnidadTiempo, IntervaloTiempo,
         HoraInicio, HoraFinPermitida, EsActivo)
    VALUES
        ('SF_User_Sync_SBX', 'Sincronización de empleados desde SF Sandbox',
         'HORAS', 4, '00:00:00', '23:59:59', 1);
    PRINT '[OK] Interfaz SF_User_Sync_SBX insertada. InterfaceID = ' + CAST(SCOPE_IDENTITY() AS VARCHAR);
END
ELSE PRINT '[SKIP] Interfaz SF_User_Sync_SBX ya existe.';

DECLARE @InterfaceID_SF INT = (SELECT InterfaceID FROM dbo.Config_Interfaces WHERE NombreInterface = 'SF_User_Sync_SBX');

-- 5. Step inbound para SF Sandbox
IF NOT EXISTS (SELECT 1 FROM dbo.Config_InterfaceSteps WHERE InterfaceID = @InterfaceID_SF AND OrdenPaso = 1)
BEGIN
    INSERT INTO dbo.Config_InterfaceSteps
        (InterfaceID, OrdenPaso, TipoPaso, EndpointID_Inbound, EsActivo)
    VALUES
        (@InterfaceID_SF, 1, 'INBOUND_API', @EndpointID_SF, 1);
    PRINT '[OK] Step INBOUND SF Sandbox insertado.';
END

-- ============================================================================
-- RESUMEN FINAL
-- ============================================================================
PRINT '';
PRINT '=== Resumen de configuración cargada ===';

SELECT 'Auth'          AS Tabla, COUNT(*) AS Filas FROM dbo.Config_Authentication UNION ALL
SELECT 'AuthParams',             COUNT(*)           FROM dbo.Config_AuthParams     UNION ALL
SELECT 'Endpoints',              COUNT(*)           FROM dbo.Config_Endpoints      UNION ALL
SELECT 'FieldMappings',          COUNT(*)           FROM dbo.Config_FieldMappings  UNION ALL
SELECT 'Interfaces',             COUNT(*)           FROM dbo.Config_Interfaces     UNION ALL
SELECT 'InterfaceSteps',         COUNT(*)           FROM dbo.Config_InterfaceSteps;

PRINT '';
PRINT 'IMPORTANTE: Actualizar credenciales reales antes de ejecutar:';
PRINT '  Config_Authentication WHERE SistemaOrigen = ''GeoVictoria'' → ApiKey';
PRINT '  Config_Authentication WHERE SistemaOrigen = ''SAP_SF_SBX''  → Username / Password';
GO
