-- Capturas a demanda de los ocho maestros Visma existentes (tenant 3710).
-- Incremental: NO reaplicar siembras históricas ni modificar la migración F2/F2.5.
-- Ejecutar dentro de BEGIN IMMEDIATE/COMMIT, con Engine/Web detenidos y respaldo.
-- Las guardas hacen ROLLBACK ante configuración ambigua o fuera del alcance.
-- Primero ensayar en copia y verificar identidad/completitud con el motor actualizado.
-- Nacionalidad/nacimiento NO se migran: falta SIN DATOS en nacionalidades (203 filas verificadas).

CREATE TEMP TABLE _maestros_guard (Ok INTEGER NOT NULL);
CREATE TEMP TRIGGER _maestros_abort BEFORE INSERT ON _maestros_guard WHEN NEW.Ok <> 1
BEGIN SELECT RAISE(ROLLBACK, 'Precondición de maestros incumplida: revisar configuración y no continuar.'); END;
CREATE TEMP TABLE _maestros_rutas (Ruta TEXT PRIMARY KEY, Grupo TEXT NOT NULL, Orden INTEGER NOT NULL);
INSERT INTO _maestros_rutas VALUES
 ('/api/countries','general',1),('/api/address-types','general',2),
 ('/api/relationship-types','general',3),('/api/document-types','general',4),
 ('/api/nationalities','general',5),('/api/marital-status','general',6),
 ('/api/states/3','geo',1),('/api/cities/3','geo',2);

INSERT INTO _maestros_guard SELECT NOT EXISTS(SELECT 1 FROM Log_ExecutionBatches WHERE Estado='EN_PROCESO');
INSERT INTO _maestros_guard SELECT NOT EXISTS(SELECT 1 FROM Config_Interfaces WHERE EjecutandoPor IS NOT NULL OR LeaseHasta IS NOT NULL);
INSERT INTO _maestros_guard SELECT COUNT(*)=1 FROM Config_InterfaceTipos
 WHERE Codigo='CATALOGO' AND SoloLectura=1 AND ModoCatalogo=1;
INSERT INTO _maestros_guard SELECT NOT EXISTS (
 SELECT r.Ruta FROM _maestros_rutas r LEFT JOIN Config_Endpoints e ON e.RutaEndpoint=r.Ruta
 GROUP BY r.Ruta HAVING COUNT(e.EndpointID)<>1);
CREATE TEMP TABLE _maestros_eps AS
 SELECT e.EndpointID,r.Grupo,r.Orden FROM Config_Endpoints e JOIN _maestros_rutas r ON r.Ruta=e.RutaEndpoint;
INSERT INTO _maestros_guard SELECT COUNT(*)=8 FROM Config_Endpoints e JOIN _maestros_eps m USING(EndpointID)
 WHERE e.EsActivo=1 AND e.SinApi=0 AND e.MetodoHTTP='GET' AND e.AuthID IS NOT NULL
 AND e.CheckpointHabilitado=0 AND COALESCE(e.BodyTemplate,'')=''
 AND COALESCE(e.PreRequestScript,'')='' AND COALESCE(e.PostRequestScript,'')='';
-- No aceptar filtros/overrides que conviertan una captura parcial en catálogo completo.
INSERT INTO _maestros_guard SELECT NOT EXISTS(SELECT 1 FROM Config_EndpointParams p JOIN _maestros_eps m USING(EndpointID) WHERE p.EsActivo=1);
INSERT INTO _maestros_guard SELECT NOT EXISTS (
 SELECT m.EndpointID FROM _maestros_eps m LEFT JOIN Config_FieldMappings f
 ON f.EndpointID=m.EndpointID AND f.EsActivo=1 AND f.JSON_Path='$.id' AND f.ColumnaStaging='Value001'
 GROUP BY m.EndpointID HAVING COUNT(f.MappingID)<>1);
INSERT INTO _maestros_guard SELECT NOT EXISTS (
 SELECT 1 FROM Config_FieldMappings f JOIN _maestros_eps m USING(EndpointID)
 WHERE f.EsActivo=1 AND f.EsClaveNegocio=1 AND (f.JSON_Path<>'$.id' OR f.ColumnaStaging<>'Value001'));

CREATE TEMP TABLE _maestros_general AS SELECT InterfaceID FROM Config_Interfaces
 WHERE NombreInterface IN ('CATALOGO Estados Civiles (Visma)','CATALOGO Maestros generales (Visma)');
INSERT INTO _maestros_guard SELECT COUNT(*)=1 FROM _maestros_general;
INSERT INTO _maestros_guard SELECT NOT EXISTS(SELECT 1 FROM Config_Interfaces i JOIN _maestros_general g USING(InterfaceID) WHERE i.ParametrosEjecucion IS NOT NULL);
INSERT INTO _maestros_guard SELECT NOT EXISTS(SELECT 1 FROM Config_Reconciliaciones r JOIN _maestros_general g USING(InterfaceID));
INSERT INTO _maestros_guard SELECT NOT EXISTS (
 SELECT 1 FROM Config_InterfaceSteps s JOIN _maestros_general g USING(InterfaceID)
 WHERE s.TipoPaso<>'INBOUND_API' OR s.EndpointID_Inbound IS NULL OR s.EndpointID_Outbound IS NOT NULL
 OR s.RequiereReconciliacionID IS NOT NULL OR s.ReconciliacionID IS NOT NULL
 OR COALESCE(s.BodyTemplate,'')<>'' OR COALESCE(s.Filtro,'')<>''
 OR (s.EndpointID_Inbound NOT IN (SELECT EndpointID FROM _maestros_eps WHERE Grupo='general')
 AND s.EndpointID_Inbound NOT IN (SELECT EndpointID FROM Config_Endpoints
 WHERE NombreEndpoint='SSFF PerPersonal maritalStatusNav (catalogo)' AND SistemaOrigen='SAP SuccessFactors')));
INSERT INTO _maestros_guard SELECT COUNT(*)=1 FROM Config_InterfaceSteps s JOIN _maestros_general g USING(InterfaceID)
 JOIN Config_Endpoints e ON e.EndpointID=s.EndpointID_Inbound
 WHERE e.NombreEndpoint='SSFF PerPersonal maritalStatusNav (catalogo)' AND e.SistemaOrigen='SAP SuccessFactors';
INSERT INTO _maestros_guard SELECT NOT EXISTS (
 SELECT s.EndpointID_Inbound FROM Config_InterfaceSteps s JOIN _maestros_general g USING(InterfaceID)
 GROUP BY s.EndpointID_Inbound HAVING COUNT(*)<>1);
INSERT INTO _maestros_guard SELECT NOT EXISTS (
 SELECT 1 FROM Config_InterfaceSteps s JOIN _maestros_general g USING(InterfaceID)
 JOIN _maestros_eps m ON m.EndpointID=s.EndpointID_Inbound
 WHERE COALESCE(s.TenantId,'')<>'3710' OR s.ModoIncremental<>0);

UPDATE Config_Interfaces SET NombreInterface='CATALOGO Maestros generales (Visma)',
 TipoInterfaceID=(SELECT TipoInterfaceID FROM Config_InterfaceTipos WHERE Codigo='CATALOGO'),
 EsActivo=0,TipoUnidadTiempo='MINUTOS',IntervaloTiempo=525600,ProximaEjecucion='2099-01-01 00:00:00'
 WHERE InterfaceID IN (SELECT InterfaceID FROM _maestros_general);
-- Conservar paso, endpoint e historial de la sonda SSFF; no es un maestro completo.
UPDATE Config_InterfaceSteps SET EsActivo=0 WHERE InterfaceID IN (SELECT InterfaceID FROM _maestros_general)
 AND EndpointID_Inbound IN (SELECT EndpointID FROM Config_Endpoints
 WHERE NombreEndpoint='SSFF PerPersonal maritalStatusNav (catalogo)' AND SistemaOrigen='SAP SuccessFactors');
INSERT INTO Config_InterfaceSteps (InterfaceID,OrdenPaso,TipoPaso,EndpointID_Inbound,TenantId,ModoIncremental,EsActivo)
 SELECT g.InterfaceID, (SELECT COALESCE(MAX(OrdenPaso),0) FROM Config_InterfaceSteps WHERE InterfaceID=g.InterfaceID)+m.Orden,
 'INBOUND_API',m.EndpointID,'3710',0,1 FROM _maestros_general g CROSS JOIN _maestros_eps m
 WHERE m.Grupo='general' AND NOT EXISTS(SELECT 1 FROM Config_InterfaceSteps s
 WHERE s.InterfaceID=g.InterfaceID AND s.EndpointID_Inbound=m.EndpointID);
UPDATE Config_InterfaceSteps SET EsActivo=1 WHERE InterfaceID IN (SELECT InterfaceID FROM _maestros_general)
 AND EndpointID_Inbound IN (SELECT EndpointID FROM _maestros_eps WHERE Grupo='general');

INSERT INTO Config_Interfaces (NombreInterface,Descripcion,TipoInterfaceID,TipoUnidadTiempo,IntervaloTiempo,ProximaEjecucion,EsActivo)
 SELECT 'CATALOGO Geografía Argentina (Visma)','Estados y ciudades: conjunto fijo Argentina, captura a demanda.',
 TipoInterfaceID,'MINUTOS',525600,'2099-01-01 00:00:00',0 FROM Config_InterfaceTipos
 WHERE Codigo='CATALOGO' AND NOT EXISTS(SELECT 1 FROM Config_Interfaces WHERE NombreInterface='CATALOGO Geografía Argentina (Visma)');
CREATE TEMP TABLE _maestros_geo AS SELECT InterfaceID FROM Config_Interfaces WHERE NombreInterface='CATALOGO Geografía Argentina (Visma)';
INSERT INTO _maestros_guard SELECT COUNT(*)=1 FROM _maestros_geo;
INSERT INTO _maestros_guard SELECT NOT EXISTS(SELECT 1 FROM Config_Interfaces i JOIN _maestros_geo g USING(InterfaceID) WHERE i.ParametrosEjecucion IS NOT NULL);
INSERT INTO _maestros_guard SELECT NOT EXISTS(SELECT 1 FROM Config_Reconciliaciones r JOIN _maestros_geo g USING(InterfaceID));
INSERT INTO _maestros_guard SELECT NOT EXISTS (
 SELECT 1 FROM Config_InterfaceSteps s JOIN _maestros_geo g USING(InterfaceID)
 WHERE s.TipoPaso<>'INBOUND_API' OR s.EndpointID_Inbound IS NULL
 OR s.EndpointID_Inbound NOT IN (SELECT EndpointID FROM _maestros_eps WHERE Grupo='geo')
 OR s.EndpointID_Outbound IS NOT NULL OR s.RequiereReconciliacionID IS NOT NULL OR s.ReconciliacionID IS NOT NULL
 OR COALESCE(s.BodyTemplate,'')<>'' OR COALESCE(s.Filtro,'')<>'' OR COALESCE(s.TenantId,'')<>'3710' OR s.ModoIncremental<>0);
INSERT INTO _maestros_guard SELECT NOT EXISTS (
 SELECT s.EndpointID_Inbound FROM Config_InterfaceSteps s JOIN _maestros_geo g USING(InterfaceID)
 GROUP BY s.EndpointID_Inbound HAVING COUNT(*)<>1);
UPDATE Config_Interfaces SET EsActivo=0,TipoInterfaceID=(SELECT TipoInterfaceID FROM Config_InterfaceTipos WHERE Codigo='CATALOGO'),
 TipoUnidadTiempo='MINUTOS',IntervaloTiempo=525600,ProximaEjecucion='2099-01-01 00:00:00'
 WHERE InterfaceID IN (SELECT InterfaceID FROM _maestros_geo);
INSERT INTO Config_InterfaceSteps (InterfaceID,OrdenPaso,TipoPaso,EndpointID_Inbound,TenantId,ModoIncremental,EsActivo)
 SELECT g.InterfaceID,(SELECT COALESCE(MAX(OrdenPaso),0) FROM Config_InterfaceSteps WHERE InterfaceID=g.InterfaceID)+m.Orden,
 'INBOUND_API',m.EndpointID,'3710',0,1 FROM _maestros_geo g CROSS JOIN _maestros_eps m
 WHERE m.Grupo='geo' AND NOT EXISTS(SELECT 1 FROM Config_InterfaceSteps s WHERE s.InterfaceID=g.InterfaceID AND s.EndpointID_Inbound=m.EndpointID);
UPDATE Config_InterfaceSteps SET EsActivo=1 WHERE InterfaceID IN (SELECT InterfaceID FROM _maestros_geo);

UPDATE Config_Endpoints SET TablaStagingDestino='Staging_Catalogo'
 WHERE EndpointID IN (SELECT EndpointID FROM _maestros_eps WHERE Grupo='geo');
UPDATE Config_FieldMappings SET EsClaveNegocio=1 WHERE EndpointID IN (SELECT EndpointID FROM _maestros_eps WHERE Grupo='geo')
 AND JSON_Path='$.id' AND ColumnaStaging='Value001' AND EsActivo=1;
-- Evidencia: quantity=203, pageNumber=0..8, pageSize=25; 203 IDs únicos.
UPDATE Config_Endpoints SET SoportaPaginacion=1,TipoPaginacion='PAGE_NUMBER',PaginaInicial=0,TamanoPagina=25,
 NombreParamPagina='pageNumber',NombreParamTamano='pageSize',JSONPath_PaginaActual='$.pageNumber',
 JSONPath_TotalRegistros='$.quantity',JSONPath_TotalPaginas=NULL,JSONPath_EsUltimaPagina=NULL,
 JSONPath_CursorSiguiente=NULL,JSONPath_NodosDatos='$.paginatedList' WHERE RutaEndpoint='/api/nationalities';
INSERT INTO _maestros_guard SELECT COUNT(*)=8 FROM Config_Endpoints e JOIN _maestros_eps m USING(EndpointID)
 WHERE e.TablaStagingDestino='Staging_Catalogo' AND e.JSONPath_NodosDatos=CASE WHEN e.RutaEndpoint='/api/nationalities' THEN '$.paginatedList' ELSE '$' END;
INSERT INTO _maestros_guard SELECT COUNT(*)=8 FROM Config_InterfaceSteps s
 WHERE s.EsActivo=1 AND (s.InterfaceID IN (SELECT InterfaceID FROM _maestros_general) OR s.InterfaceID IN (SELECT InterfaceID FROM _maestros_geo));

INSERT INTO _maestros_guard SELECT COUNT(*)=8 FROM Config_FieldMappings f JOIN _maestros_eps m USING(EndpointID)
 WHERE f.EsActivo=1 AND f.EsClaveNegocio=1 AND f.JSON_Path='$.id' AND f.ColumnaStaging='Value001';

DROP TABLE _maestros_geo;
DROP TABLE _maestros_general;
DROP TABLE _maestros_eps;
DROP TABLE _maestros_rutas;
DROP TABLE _maestros_guard;
