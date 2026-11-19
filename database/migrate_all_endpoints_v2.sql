USE [INTEGRARH_DEV];
GO
SET NOCOUNT ON;

DECLARE @SubKey  VARCHAR(50) = '9c1427b7ee214ab8b824ff7f6f5f6072';
DECLARE @EID     INT;
DECLARE @AuthID  INT;

-- ============================================================================
-- AUTH: Visma Latam AR
-- ============================================================================
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Authentication WHERE SistemaOrigen = 'Visma_Latam_AR')
    INSERT INTO dbo.Config_Authentication
        (SistemaOrigen, TipoAuth, AuthURL, MetodoHTTP, Username, Password, OAuthGrantType, JSON_Path_Token, EsActivo)
    VALUES
        ('Visma_Latam_AR','OAUTH_CLIENT_CRED',
         'https://apim.vismalatam.com/vlwebapiadmin/authentication/login',
         'POST','Ggimenezblatorh','1234567','password','$.token',1);

SET @AuthID = (SELECT AuthID FROM dbo.Config_Authentication WHERE SistemaOrigen = 'Visma_Latam_AR');
PRINT 'Visma_Latam_AR AuthID=' + CAST(@AuthID AS VARCHAR);

-- Endpoint: Laboratorios Raffo Test (Tenant 252)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen='Visma_Latam_AR' AND NombreEndpoint='Laboratorios Raffo Test')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen,AuthID,NombreEndpoint,URL_Base,RutaEndpoint,MetodoHTTP,TablaStagingDestino,TipoBody,TenantCode,EsActivo)
    VALUES ('Visma_Latam_AR',@AuthID,'Laboratorios Raffo Test','https://apim.vismalatam.com','/vlwebapiadmin/','GET','dbo.Staging_GenericData','NONE','252',1);
    SET @EID = SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID,HeaderNombre,HeaderValor,EsDinamico,EsActivo)
    VALUES (@EID,'Tenant','252',0,1);
    PRINT '  [OK] Laboratorios Raffo Test  EID=' + CAST(@EID AS VARCHAR);
END

-- Endpoint: RaffoNL (Tenant 428) + field mappings
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen='Visma_Latam_AR' AND NombreEndpoint='RaffoNL')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen,AuthID,NombreEndpoint,URL_Base,RutaEndpoint,MetodoHTTP,TablaStagingDestino,TipoBody,TenantCode,EsActivo)
    VALUES ('Visma_Latam_AR',@AuthID,'RaffoNL','https://apim.vismalatam.com','/vlwebapiadmin/','GET','dbo.Staging_GenericData','NONE','428',1);
    SET @EID = SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID,HeaderNombre,HeaderValor,EsDinamico,EsActivo)
    VALUES (@EID,'Tenant','428',0,1);
    INSERT INTO dbo.Config_FieldMappings (EndpointID,JSON_Path,ColumnaStaging,TipoDato,NombreCampoDestino,EsActivo) VALUES
        (@EID,'$.d.results[*].userId',                                                   'Value001','NVARCHAR(MAX)','userId',1),
        (@EID,'$.d.results[*].personNav.personalInfoNav.results[*].firstName',           'Value002','NVARCHAR(MAX)','firstName',1),
        (@EID,'$.d.results[*].personNav.personalInfoNav.results[*].lastName',            'Value003','NVARCHAR(MAX)','lastName',1),
        (@EID,'$.d.results[*].personNav.nationalIdNav.results[*].cardType',              'Value004','NVARCHAR(MAX)','cardType',1),
        (@EID,'$.d.results[*].personNav.nationalIdNav.results[*].nationalId',            'Value005','NVARCHAR(MAX)','nationalId',1),
        (@EID,'$.d.results[*].personNav.homeAddressNavDEFLT.results[*].city',            'Value006','NVARCHAR(MAX)','city',1),
        (@EID,'$.d.results[*].jobInfoNav.results[*].eventReason',                        'Value007','NVARCHAR(MAX)','eventReason',1);
    PRINT '  [OK] RaffoNL  EID=' + CAST(@EID AS VARCHAR) + ' + 7 mappings';
END

-- Endpoint: Laboratorios Raffo Test 2 (Tenant 4390)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen='Visma_Latam_AR' AND NombreEndpoint='Laboratorios Raffo Test 2')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen,AuthID,NombreEndpoint,URL_Base,RutaEndpoint,MetodoHTTP,TablaStagingDestino,TipoBody,TenantCode,EsActivo)
    VALUES ('Visma_Latam_AR',@AuthID,'Laboratorios Raffo Test 2','https://apim.vismalatam.com','/vlwebapiadmin/','GET','dbo.Staging_GenericData','NONE','4390',1);
    SET @EID = SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID,HeaderNombre,HeaderValor,EsDinamico,EsActivo)
    VALUES (@EID,'Tenant','4390',0,1);
    PRINT '  [OK] Laboratorios Raffo Test 2  EID=' + CAST(@EID AS VARCHAR);
END
GO

-- ============================================================================
-- AUTH: Visma Logistica Milo
-- ============================================================================
DECLARE @SubKey  VARCHAR(50) = '9c1427b7ee214ab8b824ff7f6f5f6072';
DECLARE @EID     INT;
DECLARE @AuthID  INT;

IF NOT EXISTS (SELECT 1 FROM dbo.Config_Authentication WHERE SistemaOrigen = 'Visma_Logistica_Milo')
    INSERT INTO dbo.Config_Authentication
        (SistemaOrigen,TipoAuth,AuthURL,MetodoHTTP,Username,Password,OAuthGrantType,JSON_Path_Token,EsActivo)
    VALUES
        ('Visma_Logistica_Milo','OAUTH_CLIENT_CRED',
         'https://apim.vismalatam.com/vlwebapiadmin/authentication/login',
         'POST','carina.pinto@blatorh.com','Racing_2026','password','$.token',1);

SET @AuthID = (SELECT AuthID FROM dbo.Config_Authentication WHERE SistemaOrigen='Visma_Logistica_Milo');
PRINT 'Visma_Logistica_Milo AuthID=' + CAST(@AuthID AS VARCHAR);

-- OSDEPYM (Tenant 1861)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen='Visma_Logistica_Milo' AND NombreEndpoint='OSDEPYM')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen,AuthID,NombreEndpoint,URL_Base,RutaEndpoint,MetodoHTTP,TablaStagingDestino,TipoBody,TenantCode,EsActivo)
    VALUES ('Visma_Logistica_Milo',@AuthID,'OSDEPYM','https://apim.vismalatam.com','/vlwebapiadmin/','GET','dbo.Staging_GenericData','NONE','1861',1);
    SET @EID=SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID,HeaderNombre,HeaderValor,EsDinamico,EsActivo) VALUES
        (@EID,'Ocp-Apim-Subscription-Key',@SubKey,0,1),(@EID,'Tenant','1861',0,1);
    PRINT '  [OK] OSDEPYM EID='+CAST(@EID AS VARCHAR);
END

-- DINATECNICA (Tenant 335)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen='Visma_Logistica_Milo' AND NombreEndpoint='DINATECNICA')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen,AuthID,NombreEndpoint,URL_Base,RutaEndpoint,MetodoHTTP,TablaStagingDestino,TipoBody,TenantCode,EsActivo)
    VALUES ('Visma_Logistica_Milo',@AuthID,'DINATECNICA','https://apim.vismalatam.com','/vlwebapiadmin/','GET','dbo.Staging_GenericData','NONE','335',1);
    SET @EID=SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID,HeaderNombre,HeaderValor,EsDinamico,EsActivo) VALUES
        (@EID,'Ocp-Apim-Subscription-Key',@SubKey,0,1),(@EID,'Tenant','335',0,1);
    PRINT '  [OK] DINATECNICA EID='+CAST(@EID AS VARCHAR);
END

-- JetSmart Argentina (Tenant 3355)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen='Visma_Logistica_Milo' AND NombreEndpoint='JetSmart Argentina')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen,AuthID,NombreEndpoint,URL_Base,RutaEndpoint,MetodoHTTP,TablaStagingDestino,TipoBody,TenantCode,EsActivo)
    VALUES ('Visma_Logistica_Milo',@AuthID,'JetSmart Argentina','https://apim.vismalatam.com','/vlwebapiadmin/','GET','dbo.Staging_GenericData','NONE','3355',1);
    SET @EID=SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID,HeaderNombre,HeaderValor,EsDinamico,EsActivo) VALUES
        (@EID,'Ocp-Apim-Subscription-Key',@SubKey,0,1),(@EID,'Tenant','3355',0,1);
    PRINT '  [OK] JetSmart Argentina EID='+CAST(@EID AS VARCHAR);
END

-- Iplan (Tenant 3387)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen='Visma_Logistica_Milo' AND NombreEndpoint='Iplan')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen,AuthID,NombreEndpoint,URL_Base,RutaEndpoint,MetodoHTTP,TablaStagingDestino,TipoBody,TenantCode,EsActivo)
    VALUES ('Visma_Logistica_Milo',@AuthID,'Iplan','https://apim.vismalatam.com','/vlwebapiadmin/','GET','dbo.Staging_GenericData','NONE','3387',1);
    SET @EID=SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID,HeaderNombre,HeaderValor,EsDinamico,EsActivo) VALUES
        (@EID,'Ocp-Apim-Subscription-Key',@SubKey,0,1),(@EID,'Tenant','3387',0,1);
    PRINT '  [OK] Iplan EID='+CAST(@EID AS VARCHAR);
END

-- Blato RH Group Demo Arg (Tenant 3710)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen='Visma_Logistica_Milo' AND NombreEndpoint='Blato RH Group Demo Arg')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen,AuthID,NombreEndpoint,URL_Base,RutaEndpoint,MetodoHTTP,TablaStagingDestino,TipoBody,TenantCode,EsActivo)
    VALUES ('Visma_Logistica_Milo',@AuthID,'Blato RH Group Demo Arg','https://apim.vismalatam.com','/vlwebapiadmin/','GET','dbo.Staging_GenericData','NONE','3710',1);
    SET @EID=SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID,HeaderNombre,HeaderValor,EsDinamico,EsActivo) VALUES
        (@EID,'Ocp-Apim-Subscription-Key',@SubKey,0,1),(@EID,'Tenant','3710',0,1);
    PRINT '  [OK] Blato RH Group Demo Arg EID='+CAST(@EID AS VARCHAR);
END

-- LandMark (Tenant 4085)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen='Visma_Logistica_Milo' AND NombreEndpoint='LandMark')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen,AuthID,NombreEndpoint,URL_Base,RutaEndpoint,MetodoHTTP,TablaStagingDestino,TipoBody,TenantCode,EsActivo)
    VALUES ('Visma_Logistica_Milo',@AuthID,'LandMark','https://apim.vismalatam.com','/vlwebapiadmin/','GET','dbo.Staging_GenericData','NONE','4085',1);
    SET @EID=SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID,HeaderNombre,HeaderValor,EsDinamico,EsActivo) VALUES
        (@EID,'Ocp-Apim-Subscription-Key',@SubKey,0,1),(@EID,'Tenant','4085',0,1);
    PRINT '  [OK] LandMark EID='+CAST(@EID AS VARCHAR);
END

-- Sales Partners (Tenant 4241)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen='Visma_Logistica_Milo' AND NombreEndpoint='Sales Partners')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen,AuthID,NombreEndpoint,URL_Base,RutaEndpoint,MetodoHTTP,TablaStagingDestino,TipoBody,TenantCode,EsActivo)
    VALUES ('Visma_Logistica_Milo',@AuthID,'Sales Partners','https://apim.vismalatam.com','/vlwebapiadmin/','GET','dbo.Staging_GenericData','NONE','4241',1);
    SET @EID=SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID,HeaderNombre,HeaderValor,EsDinamico,EsActivo) VALUES
        (@EID,'Ocp-Apim-Subscription-Key',@SubKey,0,1),(@EID,'Tenant','4241',0,1);
    PRINT '  [OK] Sales Partners EID='+CAST(@EID AS VARCHAR);
END

-- JetSmart Argentina Test (Tenant 4447)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen='Visma_Logistica_Milo' AND NombreEndpoint='JetSmart Argentina Test')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen,AuthID,NombreEndpoint,URL_Base,RutaEndpoint,MetodoHTTP,TablaStagingDestino,TipoBody,TenantCode,EsActivo)
    VALUES ('Visma_Logistica_Milo',@AuthID,'JetSmart Argentina Test','https://apim.vismalatam.com','/vlwebapiadmin/','GET','dbo.Staging_GenericData','NONE','4447',1);
    SET @EID=SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID,HeaderNombre,HeaderValor,EsDinamico,EsActivo) VALUES
        (@EID,'Ocp-Apim-Subscription-Key',@SubKey,0,1),(@EID,'Tenant','4447',0,1);
    PRINT '  [OK] JetSmart Argentina Test EID='+CAST(@EID AS VARCHAR);
END

-- ARAUCO (Tenant 4791)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen='Visma_Logistica_Milo' AND NombreEndpoint='ARAUCO')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen,AuthID,NombreEndpoint,URL_Base,RutaEndpoint,MetodoHTTP,TablaStagingDestino,TipoBody,TenantCode,EsActivo)
    VALUES ('Visma_Logistica_Milo',@AuthID,'ARAUCO','https://apim.vismalatam.com','/vlwebapiadmin/','GET','dbo.Staging_GenericData','NONE','4791',1);
    SET @EID=SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID,HeaderNombre,HeaderValor,EsDinamico,EsActivo) VALUES
        (@EID,'Ocp-Apim-Subscription-Key',@SubKey,0,1),(@EID,'Tenant','4791',0,1);
    PRINT '  [OK] ARAUCO EID='+CAST(@EID AS VARCHAR);
END

-- RSTAR (Tenant 4993)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen='Visma_Logistica_Milo' AND NombreEndpoint='RSTAR')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen,AuthID,NombreEndpoint,URL_Base,RutaEndpoint,MetodoHTTP,TablaStagingDestino,TipoBody,TenantCode,EsActivo)
    VALUES ('Visma_Logistica_Milo',@AuthID,'RSTAR','https://apim.vismalatam.com','/vlwebapiadmin/','GET','dbo.Staging_GenericData','NONE','4993',1);
    SET @EID=SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID,HeaderNombre,HeaderValor,EsDinamico,EsActivo) VALUES
        (@EID,'Ocp-Apim-Subscription-Key',@SubKey,0,1),(@EID,'Tenant','4993',0,1);
    PRINT '  [OK] RSTAR EID='+CAST(@EID AS VARCHAR);
END

-- LOGISTICA MILO (Tenant 5180) — header 'SubscriptionKey' (nombre original preservado)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen='Visma_Logistica_Milo' AND NombreEndpoint='LOGISTICA MILO')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen,AuthID,NombreEndpoint,URL_Base,RutaEndpoint,MetodoHTTP,TablaStagingDestino,TipoBody,TenantCode,EsActivo)
    VALUES ('Visma_Logistica_Milo',@AuthID,'LOGISTICA MILO','https://apim.vismalatam.com','/vlwebapiadmin/','GET','dbo.Staging_GenericData','NONE','5180',1);
    SET @EID=SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID,HeaderNombre,HeaderValor,EsDinamico,EsActivo) VALUES
        (@EID,'SubscriptionKey',@SubKey,0,1),(@EID,'Tenant','5180',0,1);
    PRINT '  [OK] LOGISTICA MILO EID='+CAST(@EID AS VARCHAR)+' (header: SubscriptionKey)';
END

-- LOGISTICA MILO Test (Tenant 5280)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen='Visma_Logistica_Milo' AND NombreEndpoint='LOGISTICA MILO Test')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen,AuthID,NombreEndpoint,URL_Base,RutaEndpoint,MetodoHTTP,TablaStagingDestino,TipoBody,TenantCode,EsActivo)
    VALUES ('Visma_Logistica_Milo',@AuthID,'LOGISTICA MILO Test','https://apim.vismalatam.com','/vlwebapiadmin/','GET','dbo.Staging_GenericData','NONE','5280',1);
    SET @EID=SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID,HeaderNombre,HeaderValor,EsDinamico,EsActivo) VALUES
        (@EID,'Ocp-Apim-Subscription-Key',@SubKey,0,1),(@EID,'Tenant','5280',0,1);
    PRINT '  [OK] LOGISTICA MILO Test EID='+CAST(@EID AS VARCHAR);
END

-- OSDEPYM Test (Tenant 5440)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen='Visma_Logistica_Milo' AND NombreEndpoint='OSDEPYM Test')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen,AuthID,NombreEndpoint,URL_Base,RutaEndpoint,MetodoHTTP,TablaStagingDestino,TipoBody,TenantCode,EsActivo)
    VALUES ('Visma_Logistica_Milo',@AuthID,'OSDEPYM Test','https://apim.vismalatam.com','/vlwebapiadmin/','GET','dbo.Staging_GenericData','NONE','5440',1);
    SET @EID=SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID,HeaderNombre,HeaderValor,EsDinamico,EsActivo) VALUES
        (@EID,'Ocp-Apim-Subscription-Key',@SubKey,0,1),(@EID,'Tenant','5440',0,1);
    PRINT '  [OK] OSDEPYM Test EID='+CAST(@EID AS VARCHAR);
END

-- LandMark Test (Tenant 5452)
IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen='Visma_Logistica_Milo' AND NombreEndpoint='LandMark Test')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen,AuthID,NombreEndpoint,URL_Base,RutaEndpoint,MetodoHTTP,TablaStagingDestino,TipoBody,TenantCode,EsActivo)
    VALUES ('Visma_Logistica_Milo',@AuthID,'LandMark Test','https://apim.vismalatam.com','/vlwebapiadmin/','GET','dbo.Staging_GenericData','NONE','5452',1);
    SET @EID=SCOPE_IDENTITY();
    INSERT INTO dbo.Config_EndpointHeaders (EndpointID,HeaderNombre,HeaderValor,EsDinamico,EsActivo) VALUES
        (@EID,'Ocp-Apim-Subscription-Key',@SubKey,0,1),(@EID,'Tenant','5452',0,1);
    PRINT '  [OK] LandMark Test EID='+CAST(@EID AS VARCHAR);
END
GO

-- ============================================================================
-- AUTH + ENDPOINT: GeoVictoria CL
-- ============================================================================
DECLARE @EID INT; DECLARE @AuthID INT;

IF NOT EXISTS (SELECT 1 FROM dbo.Config_Authentication WHERE SistemaOrigen='GeoVictoria_CL')
    INSERT INTO dbo.Config_Authentication
        (SistemaOrigen,TipoAuth,AuthURL,MetodoHTTP,Username,Password,OAuthGrantType,JSON_Path_Token,EsActivo)
    VALUES
        ('GeoVictoria_CL','OAUTH_CLIENT_CRED',
         'https://customerapi.geovictoria.com/api/v1/Login',
         'POST','bf2d9e','db385a5d','password','$.token',1);

SET @AuthID=(SELECT AuthID FROM dbo.Config_Authentication WHERE SistemaOrigen='GeoVictoria_CL');

IF NOT EXISTS (SELECT 1 FROM dbo.Config_Endpoints WHERE SistemaOrigen='GeoVictoria_CL' AND NombreEndpoint='GeoVictoria CL')
BEGIN
    INSERT INTO dbo.Config_Endpoints (SistemaOrigen,AuthID,NombreEndpoint,URL_Base,RutaEndpoint,MetodoHTTP,TablaStagingDestino,TipoBody,EsActivo)
    VALUES ('GeoVictoria_CL',@AuthID,'GeoVictoria CL','https://customerapi.geovictoria.com','/', 'GET','dbo.Staging_GenericData','NONE',1);
    SET @EID=SCOPE_IDENTITY();
    PRINT '[OK] GeoVictoria CL EID='+CAST(@EID AS VARCHAR);
END
GO

-- ============================================================================
-- RESUMEN FINAL
-- ============================================================================
SELECT
    a.SistemaOrigen,
    a.TipoAuth,
    COUNT(DISTINCT e.EndpointID)  AS Endpoints,
    SUM((SELECT COUNT(*) FROM dbo.Config_EndpointHeaders h WHERE h.EndpointID = e.EndpointID)) AS Headers,
    SUM((SELECT COUNT(*) FROM dbo.Config_FieldMappings   m WHERE m.EndpointID = e.EndpointID)) AS Mappings
FROM dbo.Config_Authentication a
LEFT JOIN dbo.Config_Endpoints e ON e.AuthID = a.AuthID
GROUP BY a.SistemaOrigen, a.TipoAuth
ORDER BY a.SistemaOrigen;
GO
