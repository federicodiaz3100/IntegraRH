USE [INTEGRARH_DEV];
GO
SET NOCOUNT ON;
PRINT '=== Migracion completa desde API_SOLUTION_INTEGRATOR ===';
PRINT '';

-- ============================================================================
-- BLOQUE 1: VISMA LATAM AR (AuthID original = 1)
-- TipoAuth: Bearer Token Tenant (OAuth password grant hacia AuthURL)
-- Credenciales: Username/Password → POST AuthURL → token
-- La subscription key va como header en todos los endpoints de Logistica Milo
-- ============================================================================

IF NOT EXISTS (SELECT 1 FROM dbo.Config_Authentication WHERE SistemaOrigen = 'Visma_Latam_AR')
BEGIN
    INSERT INTO dbo.Config_Authentication (
        SistemaOrigen, TipoAuth, AuthURL, MetodoHTTP,
        Username, Password, OAuthGrantType, JSON_Path_Token, EsActivo
    ) VALUES (
        'Visma_Latam_AR',
        'OAUTH_CLIENT_CRED',
        'https://apim.vismalatam.com/vlwebapiadmin/authentication/login',
        'POST',
        'Ggimenezblatorh',
        '1234567',
        'password',
        '$.token',
        1
    );
    PRINT '[OK] Auth Visma_Latam_AR insertada. AuthID = ' + CAST(SCOPE_IDENTITY() AS VARCHAR);
END
ELSE PRINT '[SKIP] Auth Visma_Latam_AR ya existe.';

DECLARE @AuthID_Visma_AR INT = (SELECT AuthID FROM dbo.Config_Authentication WHERE SistemaOrigen = 'Visma_Latam_AR');

-- ============================================================================
-- BLOQUE 2: LOGISTICA MILO / VISMA (AuthID original = 3)
-- Misma plataforma Visma pero credenciales diferentes (cuenta de Logistica Milo)
-- ============================================================================

IF NOT EXISTS (SELECT 1 FROM dbo.Config_Authentication WHERE SistemaOrigen = 'Visma_Logistica_Milo')
BEGIN
    INSERT INTO dbo.Config_Authentication (
        SistemaOrigen, TipoAuth, AuthURL, MetodoHTTP,
        Username, Password, OAuthGrantType, JSON_Path_Token, EsActivo
    ) VALUES (
        'Visma_Logistica_Milo',
        'OAUTH_CLIENT_CRED',
        'https://apim.vismalatam.com/vlwebapiadmin/authentication/login',
        'POST',
        'carina.pinto@blatorh.com',
        'Racing_2026',
        'password',
        '$.token',
        1
    );
    PRINT '[OK] Auth Visma_Logistica_Milo insertada. AuthID = ' + CAST(SCOPE_IDENTITY() AS VARCHAR);
END
ELSE PRINT '[SKIP] Auth Visma_Logistica_Milo ya existe.';

DECLARE @AuthID_Milo INT = (SELECT AuthID FROM dbo.Config_Authentication WHERE SistemaOrigen = 'Visma_Logistica_Milo');

-- ============================================================================
-- BLOQUE 3: GEOVICTORIA CL (AuthID original = 2)
-- TipoAuth: Bearer Token → POST AuthURL con Username/Password → token
-- ============================================================================

IF NOT EXISTS (SELECT 1 FROM dbo.Config_Authentication WHERE SistemaOrigen = 'GeoVictoria_CL')
BEGIN
    INSERT INTO dbo.Config_Authentication (
        SistemaOrigen, TipoAuth, AuthURL, MetodoHTTP,
        Username, Password, OAuthGrantType, JSON_Path_Token, EsActivo
    ) VALUES (
        'GeoVictoria_CL',
        'OAUTH_CLIENT_CRED',
        'https://customerapi.geovictoria.com/api/v1/Login',
        'POST',
        'bf2d9e',
        'db385a5d',
        'password',
        '$.token',
        1
    );
    PRINT '[OK] Auth GeoVictoria_CL insertada. AuthID = ' + CAST(SCOPE_IDENTITY() AS VARCHAR);
END
ELSE PRINT '[SKIP] Auth GeoVictoria_CL ya existe.';

DECLARE @AuthID_GV_CL INT = (SELECT AuthID FROM dbo.Config_Authentication WHERE SistemaOrigen = 'GeoVictoria_CL');

-- ============================================================================
-- BLOQUE 4: ENDPOINTS VISMA LATAM AR (3 tenants — AuthID_Visma_AR)
-- Todos apuntan a la misma URL base, diferenciados por el header Tenant
-- El TenantCode es el identificador del cliente dentro de Visma
-- ============================================================================

-- Endpoint: Laboratorios Raffo Test (Tenant 252)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen = 'Visma_Latam_AR' AND NombreEndpoint = 'Laboratorios Raffo Test')
BEGIN
    INSERT INTO dbo.Config_Endpoints (
        SistemaOrigen, AuthID, NombreEndpoint,
        URL_Base, RutaEndpoint, MetodoHTTP,
        TablaStagingDestino, TipoBody, TenantCode, EsActivo
    ) VALUES (
        'Visma_Latam_AR', @AuthID_Visma_AR, 'Laboratorios Raffo Test',
        'https://apim.vismalatam.com', '/vlwebapiadmin/',
        'GET', 'dbo.Staging_GenericData', 'NONE', '252', 1
    );
    DECLARE @EID_Raffo INT = SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID, HeaderNombre, HeaderValor, EsDinamico, EsActivo)
    VALUES (@EID_Raffo, 'Tenant', '252', 0, 1);
    PRINT '[OK] Endpoint Laboratorios Raffo Test (Tenant 252).';
END

-- Endpoint: RaffoNL (Tenant 428)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen = 'Visma_Latam_AR' AND NombreEndpoint = 'RaffoNL')
BEGIN
    INSERT INTO dbo.Config_Endpoints (
        SistemaOrigen, AuthID, NombreEndpoint,
        URL_Base, RutaEndpoint, MetodoHTTP,
        TablaStagingDestino, TipoBody, TenantCode, EsActivo
    ) VALUES (
        'Visma_Latam_AR', @AuthID_Visma_AR, 'RaffoNL',
        'https://apim.vismalatam.com', '/vlwebapiadmin/',
        'GET', 'dbo.Staging_GenericData', 'NONE', '428', 1
    );
    DECLARE @EID_RaffoNL INT = SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID, HeaderNombre, HeaderValor, EsDinamico, EsActivo)
    VALUES (@EID_RaffoNL, 'Tenant', '428', 0, 1);
    -- Field mappings de RaffoNL (7 campos con paths anidados SF-style)
    INSERT INTO dbo.Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo)
    VALUES
        (@EID_RaffoNL, '$.d.results[*].userId',                                                    'Value001', 'NVARCHAR(MAX)', 'userId',      1),
        (@EID_RaffoNL, '$.d.results[*].personNav.personalInfoNav.results[*].firstName',             'Value002', 'NVARCHAR(MAX)', 'firstName',   1),
        (@EID_RaffoNL, '$.d.results[*].personNav.personalInfoNav.results[*].lastName',              'Value003', 'NVARCHAR(MAX)', 'lastName',    1),
        (@EID_RaffoNL, '$.d.results[*].personNav.nationalIdNav.results[*].cardType',                'Value004', 'NVARCHAR(MAX)', 'cardType',    1),
        (@EID_RaffoNL, '$.d.results[*].personNav.nationalIdNav.results[*].nationalId',              'Value005', 'NVARCHAR(MAX)', 'nationalId',  1),
        (@EID_RaffoNL, '$.d.results[*].personNav.homeAddressNavDEFLT.results[*].city',              'Value006', 'NVARCHAR(MAX)', 'city',        1),
        (@EID_RaffoNL, '$.d.results[*].jobInfoNav.results[*].eventReason',                          'Value007', 'NVARCHAR(MAX)', 'eventReason', 1);
    PRINT '[OK] Endpoint RaffoNL (Tenant 428) con 7 field mappings.';
END

-- Endpoint: Laboratorios Raffo Test 2 (Tenant 4390)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen = 'Visma_Latam_AR' AND NombreEndpoint = 'Laboratorios Raffo Test 2')
BEGIN
    INSERT INTO dbo.Config_Endpoints (
        SistemaOrigen, AuthID, NombreEndpoint,
        URL_Base, RutaEndpoint, MetodoHTTP,
        TablaStagingDestino, TipoBody, TenantCode, EsActivo
    ) VALUES (
        'Visma_Latam_AR', @AuthID_Visma_AR, 'Laboratorios Raffo Test 2',
        'https://apim.vismalatam.com', '/vlwebapiadmin/',
        'GET', 'dbo.Staging_GenericData', 'NONE', '4390', 1
    );
    DECLARE @EID_Raffo2 INT = SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID, HeaderNombre, HeaderValor, EsDinamico, EsActivo)
    VALUES (@EID_Raffo2, 'Tenant', '4390', 0, 1);
    PRINT '[OK] Endpoint Laboratorios Raffo Test 2 (Tenant 4390).';
END

-- ============================================================================
-- BLOQUE 5: ENDPOINTS VISMA LOGISTICA MILO (AuthID_Milo)
-- Todos tienen header Tenant + Ocp-Apim-Subscription-Key
-- La subscription key es la misma para todos: 9c1427b7ee214ab8b824ff7f6f5f6072
-- ============================================================================

DECLARE @SubKey VARCHAR(50) = '9c1427b7ee214ab8b824ff7f6f5f6072';

-- Helper para insertar endpoint Visma + sus 2 headers estándar
-- Se repite el patrón para cada tenant

-- OSDEPYM (Tenant 1861)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen = 'Visma_Logistica_Milo' AND NombreEndpoint = 'OSDEPYM')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP, TablaStagingDestino, TipoBody, TenantCode, EsActivo)
    VALUES ('Visma_Logistica_Milo', @AuthID_Milo, 'OSDEPYM', 'https://apim.vismalatam.com', '/vlwebapiadmin/', 'GET', 'dbo.Staging_GenericData', 'NONE', '1861', 1);
    DECLARE @EID_OSDEPYM INT = SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID, HeaderNombre, HeaderValor, EsDinamico, EsActivo) VALUES
        (@EID_OSDEPYM, 'Ocp-Apim-Subscription-Key', @SubKey, 0, 1),
        (@EID_OSDEPYM, 'Tenant', '1861', 0, 1);
    PRINT '[OK] OSDEPYM (Tenant 1861).';
END

-- DINATECNICA (Tenant 335)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen = 'Visma_Logistica_Milo' AND NombreEndpoint = 'DINATECNICA')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP, TablaStagingDestino, TipoBody, TenantCode, EsActivo)
    VALUES ('Visma_Logistica_Milo', @AuthID_Milo, 'DINATECNICA', 'https://apim.vismalatam.com', '/vlwebapiadmin/', 'GET', 'dbo.Staging_GenericData', 'NONE', '335', 1);
    DECLARE @EID_DINA INT = SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID, HeaderNombre, HeaderValor, EsDinamico, EsActivo) VALUES
        (@EID_DINA, 'Ocp-Apim-Subscription-Key', @SubKey, 0, 1),
        (@EID_DINA, 'Tenant', '335', 0, 1);
    PRINT '[OK] DINATECNICA (Tenant 335).';
END

-- JetSmart Argentina (Tenant 3355)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen = 'Visma_Logistica_Milo' AND NombreEndpoint = 'JetSmart Argentina')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP, TablaStagingDestino, TipoBody, TenantCode, EsActivo)
    VALUES ('Visma_Logistica_Milo', @AuthID_Milo, 'JetSmart Argentina', 'https://apim.vismalatam.com', '/vlwebapiadmin/', 'GET', 'dbo.Staging_GenericData', 'NONE', '3355', 1);
    DECLARE @EID_Jet INT = SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID, HeaderNombre, HeaderValor, EsDinamico, EsActivo) VALUES
        (@EID_Jet, 'Ocp-Apim-Subscription-Key', @SubKey, 0, 1),
        (@EID_Jet, 'Tenant', '3355', 0, 1);
    PRINT '[OK] JetSmart Argentina (Tenant 3355).';
END

-- Iplan (Tenant 3387)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen = 'Visma_Logistica_Milo' AND NombreEndpoint = 'Iplan')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP, TablaStagingDestino, TipoBody, TenantCode, EsActivo)
    VALUES ('Visma_Logistica_Milo', @AuthID_Milo, 'Iplan', 'https://apim.vismalatam.com', '/vlwebapiadmin/', 'GET', 'dbo.Staging_GenericData', 'NONE', '3387', 1);
    DECLARE @EID_Iplan INT = SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID, HeaderNombre, HeaderValor, EsDinamico, EsActivo) VALUES
        (@EID_Iplan, 'Ocp-Apim-Subscription-Key', @SubKey, 0, 1),
        (@EID_Iplan, 'Tenant', '3387', 0, 1);
    PRINT '[OK] Iplan (Tenant 3387).';
END

-- Blato RH Group Demo Arg (Tenant 3710)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen = 'Visma_Logistica_Milo' AND NombreEndpoint = 'Blato RH Group Demo Arg')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP, TablaStagingDestino, TipoBody, TenantCode, EsActivo)
    VALUES ('Visma_Logistica_Milo', @AuthID_Milo, 'Blato RH Group Demo Arg', 'https://apim.vismalatam.com', '/vlwebapiadmin/', 'GET', 'dbo.Staging_GenericData', 'NONE', '3710', 1);
    DECLARE @EID_Blato INT = SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID, HeaderNombre, HeaderValor, EsDinamico, EsActivo) VALUES
        (@EID_Blato, 'Ocp-Apim-Subscription-Key', @SubKey, 0, 1),
        (@EID_Blato, 'Tenant', '3710', 0, 1);
    PRINT '[OK] Blato RH Group Demo Arg (Tenant 3710).';
END

-- LandMark (Tenant 4085)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen = 'Visma_Logistica_Milo' AND NombreEndpoint = 'LandMark')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP, TablaStagingDestino, TipoBody, TenantCode, EsActivo)
    VALUES ('Visma_Logistica_Milo', @AuthID_Milo, 'LandMark', 'https://apim.vismalatam.com', '/vlwebapiadmin/', 'GET', 'dbo.Staging_GenericData', 'NONE', '4085', 1);
    DECLARE @EID_Land INT = SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID, HeaderNombre, HeaderValor, EsDinamico, EsActivo) VALUES
        (@EID_Land, 'Ocp-Apim-Subscription-Key', @SubKey, 0, 1),
        (@EID_Land, 'Tenant', '4085', 0, 1);
    PRINT '[OK] LandMark (Tenant 4085).';
END

-- Sales Partners (Tenant 4241)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen = 'Visma_Logistica_Milo' AND NombreEndpoint = 'Sales Partners')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP, TablaStagingDestino, TipoBody, TenantCode, EsActivo)
    VALUES ('Visma_Logistica_Milo', @AuthID_Milo, 'Sales Partners', 'https://apim.vismalatam.com', '/vlwebapiadmin/', 'GET', 'dbo.Staging_GenericData', 'NONE', '4241', 1);
    DECLARE @EID_Sales INT = SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID, HeaderNombre, HeaderValor, EsDinamico, EsActivo) VALUES
        (@EID_Sales, 'Ocp-Apim-Subscription-Key', @SubKey, 0, 1),
        (@EID_Sales, 'Tenant', '4241', 0, 1);
    PRINT '[OK] Sales Partners (Tenant 4241).';
END

-- JetSmart Argentina Test (Tenant 4447)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen = 'Visma_Logistica_Milo' AND NombreEndpoint = 'JetSmart Argentina Test')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP, TablaStagingDestino, TipoBody, TenantCode, EsActivo)
    VALUES ('Visma_Logistica_Milo', @AuthID_Milo, 'JetSmart Argentina Test', 'https://apim.vismalatam.com', '/vlwebapiadmin/', 'GET', 'dbo.Staging_GenericData', 'NONE', '4447', 1);
    DECLARE @EID_JetT INT = SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID, HeaderNombre, HeaderValor, EsDinamico, EsActivo) VALUES
        (@EID_JetT, 'Ocp-Apim-Subscription-Key', @SubKey, 0, 1),
        (@EID_JetT, 'Tenant', '4447', 0, 1);
    PRINT '[OK] JetSmart Argentina Test (Tenant 4447).';
END

-- ARAUCO (Tenant 4791)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen = 'Visma_Logistica_Milo' AND NombreEndpoint = 'ARAUCO')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP, TablaStagingDestino, TipoBody, TenantCode, EsActivo)
    VALUES ('Visma_Logistica_Milo', @AuthID_Milo, 'ARAUCO', 'https://apim.vismalatam.com', '/vlwebapiadmin/', 'GET', 'dbo.Staging_GenericData', 'NONE', '4791', 1);
    DECLARE @EID_Arauco INT = SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID, HeaderNombre, HeaderValor, EsDinamico, EsActivo) VALUES
        (@EID_Arauco, 'Ocp-Apim-Subscription-Key', @SubKey, 0, 1),
        (@EID_Arauco, 'Tenant', '4791', 0, 1);
    PRINT '[OK] ARAUCO (Tenant 4791).';
END

-- RSTAR (Tenant 4993)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen = 'Visma_Logistica_Milo' AND NombreEndpoint = 'RSTAR')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP, TablaStagingDestino, TipoBody, TenantCode, EsActivo)
    VALUES ('Visma_Logistica_Milo', @AuthID_Milo, 'RSTAR', 'https://apim.vismalatam.com', '/vlwebapiadmin/', 'GET', 'dbo.Staging_GenericData', 'NONE', '4993', 1);
    DECLARE @EID_RSTAR INT = SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID, HeaderNombre, HeaderValor, EsDinamico, EsActivo) VALUES
        (@EID_RSTAR, 'Ocp-Apim-Subscription-Key', @SubKey, 0, 1),
        (@EID_RSTAR, 'Tenant', '4993', 0, 1);
    PRINT '[OK] RSTAR (Tenant 4993).';
END

-- LOGISTICA MILO (Tenant 5180) — nota: header original era 'SubscriptionKey' no 'Ocp-Apim-...'
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen = 'Visma_Logistica_Milo' AND NombreEndpoint = 'LOGISTICA MILO')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP, TablaStagingDestino, TipoBody, TenantCode, EsActivo)
    VALUES ('Visma_Logistica_Milo', @AuthID_Milo, 'LOGISTICA MILO', 'https://apim.vismalatam.com', '/vlwebapiadmin/', 'GET', 'dbo.Staging_GenericData', 'NONE', '5180', 1);
    DECLARE @EID_LogMilo INT = SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID, HeaderNombre, HeaderValor, EsDinamico, EsActivo) VALUES
        (@EID_LogMilo, 'SubscriptionKey', @SubKey, 0, 1),   -- nombre original preservado
        (@EID_LogMilo, 'Tenant', '5180', 0, 1);
    PRINT '[OK] LOGISTICA MILO (Tenant 5180) — header SubscriptionKey (nombre original).';
END

-- LOGISTICA MILO Test (Tenant 5280)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen = 'Visma_Logistica_Milo' AND NombreEndpoint = 'LOGISTICA MILO Test')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP, TablaStagingDestino, TipoBody, TenantCode, EsActivo)
    VALUES ('Visma_Logistica_Milo', @AuthID_Milo, 'LOGISTICA MILO Test', 'https://apim.vismalatam.com', '/vlwebapiadmin/', 'GET', 'dbo.Staging_GenericData', 'NONE', '5280', 1);
    DECLARE @EID_LogMiloT INT = SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID, HeaderNombre, HeaderValor, EsDinamico, EsActivo) VALUES
        (@EID_LogMiloT, 'Ocp-Apim-Subscription-Key', @SubKey, 0, 1),
        (@EID_LogMiloT, 'Tenant', '5280', 0, 1);
    PRINT '[OK] LOGISTICA MILO Test (Tenant 5280).';
END

-- OSDEPYM Test (Tenant 5440)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen = 'Visma_Logistica_Milo' AND NombreEndpoint = 'OSDEPYM Test')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP, TablaStagingDestino, TipoBody, TenantCode, EsActivo)
    VALUES ('Visma_Logistica_Milo', @AuthID_Milo, 'OSDEPYM Test', 'https://apim.vismalatam.com', '/vlwebapiadmin/', 'GET', 'dbo.Staging_GenericData', 'NONE', '5440', 1);
    DECLARE @EID_OsdT INT = SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID, HeaderNombre, HeaderValor, EsDinamico, EsActivo) VALUES
        (@EID_OsdT, 'Ocp-Apim-Subscription-Key', @SubKey, 0, 1),
        (@EID_OsdT, 'Tenant', '5440', 0, 1);
    PRINT '[OK] OSDEPYM Test (Tenant 5440).';
END

-- LandMark Test (Tenant 5452)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen = 'Visma_Logistica_Milo' AND NombreEndpoint = 'LandMark Test')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP, TablaStagingDestino, TipoBody, TenantCode, EsActivo)
    VALUES ('Visma_Logistica_Milo', @AuthID_Milo, 'LandMark Test', 'https://apim.vismalatam.com', '/vlwebapiadmin/', 'GET', 'dbo.Staging_GenericData', 'NONE', '5452', 1);
    DECLARE @EID_LandT INT = SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID, HeaderNombre, HeaderValor, EsDinamico, EsActivo) VALUES
        (@EID_LandT, 'Ocp-Apim-Subscription-Key', @SubKey, 0, 1),
        (@EID_LandT, 'Tenant', '5452', 0, 1);
    PRINT '[OK] LandMark Test (Tenant 5452).';
END

-- ============================================================================
-- BLOQUE 6: GEOVICTORIA CL (AuthID_GV_CL)
-- ============================================================================

IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen = 'GeoVictoria_CL' AND NombreEndpoint = 'GeoVictoria CL')
BEGIN
    INSERT INTO dbo.Config_Endpoints (
        SistemaOrigen, AuthID, NombreEndpoint,
        URL_Base, RutaEndpoint, MetodoHTTP,
        TablaStagingDestino, TipoBody, EsActivo
    ) VALUES (
        'GeoVictoria_CL', @AuthID_GV_CL, 'GeoVictoria CL',
        'https://customerapi.geovictoria.com', '/', 'GET',
        'dbo.Staging_GenericData', 'NONE', 1
    );
    PRINT '[OK] Endpoint GeoVictoria CL insertado.';
END

-- ============================================================================
-- RESUMEN FINAL
-- ============================================================================
PRINT '';
PRINT '=== Resumen post-migración ===';

SELECT
    a.SistemaOrigen,
    a.TipoAuth,
    COUNT(e.EndpointID)  AS CantEndpoints,
    SUM((SELECT COUNT(*) FROM dbo.Config_EndpointHeaders h WHERE h.EndpointID = e.EndpointID)) AS TotalHeaders,
    SUM((SELECT COUNT(*) FROM dbo.Config_FieldMappings   m WHERE m.EndpointID = e.EndpointID)) AS TotalMappings
FROM dbo.Config_Authentication a
LEFT JOIN dbo.Config_Endpoints e ON e.AuthID = a.AuthID
WHERE a.SistemaOrigen NOT IN ('GeoVictoria', 'SAP_SF_SBX')
GROUP BY a.SistemaOrigen, a.TipoAuth
ORDER BY a.SistemaOrigen;
GO
