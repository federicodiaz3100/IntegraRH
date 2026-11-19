-- Actualización incremental de IF16 instalada. No recrea interfaces ni cambia la agenda.
-- Ejecutar dentro de la transacción del helper tools/aplicar-validacion-if16.ps1,
-- después de las migraciones de columnas. Las guardas admiten repetir esta actualización.
CREATE TEMP TABLE IF16_Guardas (Identidad INTEGER CONSTRAINT Identidad_IF16 CHECK(Identidad=1));
INSERT OR ROLLBACK INTO IF16_Guardas SELECT COUNT(*) FROM Config_Interfaces
 WHERE InterfaceID=16 AND NombreInterface='IF_LEGAJO' AND EjecutandoPor IS NULL AND LeaseHasta IS NULL AND ParametrosEjecucion IS NULL;
INSERT OR ROLLBACK INTO IF16_Guardas SELECT COUNT(*)=4 FROM Config_Reconciliaciones
 WHERE InterfaceID=16 AND ReconciliacionID IN (3,4,5,6);
INSERT OR ROLLBACK INTO IF16_Guardas SELECT COUNT(*) FROM Config_Reconciliaciones
 WHERE ReconciliacionID=3 AND CampoClave_Izquierda='personIdExternal' AND CampoClave_Derecha='fileNumber';
INSERT OR ROLLBACK INTO IF16_Guardas SELECT COUNT(*) FROM Config_Reconciliaciones
 WHERE ReconciliacionID=6 AND CampoClave_Izquierda='nationalId' AND CampoClave_Derecha='documentIdentifier';

CREATE TEMP TABLE IF16_PasosEsperados (OrdenPaso INTEGER, TipoPaso TEXT, Entrada INTEGER, Salida INTEGER, Reconciliacion INTEGER);
INSERT INTO IF16_PasosEsperados VALUES
 (1,'INBOUND_API',16,NULL,NULL),(2,'INBOUND_API',46,NULL,NULL),
 (3,'INBOUND_API',47,NULL,NULL),(4,'INBOUND_API',48,NULL,NULL),(5,'INBOUND_API',49,NULL,NULL),
 (6,'CONSOLIDATE_TRANSFORM',NULL,NULL,3),
 (7,'OUTBOUND_API',NULL,21,NULL),(8,'OUTBOUND_API',NULL,39,NULL),
 (9,'INBOUND_API',36,NULL,NULL),(10,'INBOUND_API',40,NULL,NULL),
 (11,'INBOUND_API',43,NULL,NULL),(12,'INBOUND_API',50,NULL,NULL),
 (13,'INBOUND_API',30,NULL,NULL),(14,'INBOUND_API',34,NULL,NULL),
 (15,'CONSOLIDATE_TRANSFORM',NULL,NULL,4),(16,'CONSOLIDATE_TRANSFORM',NULL,NULL,5),(17,'CONSOLIDATE_TRANSFORM',NULL,NULL,6),
 (18,'OUTBOUND_API',NULL,37,NULL),(19,'OUTBOUND_API',NULL,38,NULL),
 (20,'OUTBOUND_API',NULL,41,NULL),(21,'OUTBOUND_API',NULL,42,NULL),
 (22,'OUTBOUND_API',NULL,44,NULL),(23,'OUTBOUND_API',NULL,45,NULL);
INSERT OR ROLLBACK INTO IF16_Guardas SELECT COUNT(*)=23 FROM Config_InterfaceSteps WHERE InterfaceID=16;
INSERT OR ROLLBACK INTO IF16_Guardas SELECT COUNT(*)=23
 FROM Config_InterfaceSteps s JOIN IF16_PasosEsperados e ON s.OrdenPaso=e.OrdenPaso
 WHERE s.InterfaceID=16 AND s.TipoPaso=e.TipoPaso
 AND s.EndpointID_Inbound IS e.Entrada AND s.EndpointID_Outbound IS e.Salida
 AND s.ReconciliacionID IS e.Reconciliacion
 AND (e.Reconciliacion IS NULL OR s.TransformHandler='Reconcile')
 AND (s.RequiereReconciliacionID IS NULL OR (s.OrdenPaso>=9 AND s.RequiereReconciliacionID=3));

CREATE TEMP TABLE IF16_Obligatorios (Campo TEXT, Ruta TEXT, Origen INTEGER, NombreOrigen TEXT, Transformacion TEXT, Constante TEXT);
INSERT INTO IF16_Obligatorios VALUES
 ('fileNumber',NULL,46,'personIdExternal',NULL,NULL),
 ('name',NULL,47,'firstName',NULL,NULL),('lastName',NULL,47,'lastName',NULL,NULL),
 ('gender',NULL,47,'gender','int',NULL),('dateOfBirth',NULL,46,'dateOfBirth','sfdate_mdyyyy_iso',NULL),
 ('hireDate',NULL,49,'startDate','sfdate_mdyyyy_iso',NULL),
 ('active',NULL,0,'','bool','true'),('residesAbroad',NULL,0,'','bool','false'),('disabilityPension',NULL,0,'','bool','false'),
 ('idOrganizationModel',NULL,0,'','int','3'),('idCountryOfBirth',NULL,0,'','int','1'),('idNationality',NULL,0,'','int','1'),
 -- idType se traduce del cardType de SSFF (Visma: 1=DNI, 10=CUIL, 5=Pasaporte) y el número
 -- conserva los guiones que el patrón del CUIL exige; antes iban constantes (5) y 'digits'.
 ('idType','documents[]',48,'cardType','map:DNI=1,cuil=10',NULL),('number','documents[]',48,'nationalId','digits_dash',NULL),
 ('main','documents[]',0,'','bool','true'),('idCountry','documents[]',0,'','int','1');
INSERT OR ROLLBACK INTO IF16_Guardas SELECT NOT EXISTS (
 SELECT 1 FROM IF16_Obligatorios o WHERE (SELECT COUNT(*) FROM Config_TransformMappings m
 WHERE m.InterfaceID=16 AND m.ReconciliacionID=3 AND m.EsActivo=1
 AND (m.EndpointID_Destino=21 OR (o.Campo='fileNumber' AND m.EndpointID_Destino IS NULL))
 AND m.CampoDestino=o.Campo AND m.RutaDestino IS o.Ruta AND m.EndpointIDOrigen=o.Origen
 AND m.NombreCampoOrigen=o.NombreOrigen AND m.Transformacion IS o.Transformacion AND m.ValorConstante IS o.Constante)!=1);
INSERT OR ROLLBACK INTO IF16_Guardas SELECT COUNT(*) FROM Config_TransformMappings
 WHERE InterfaceID=16 AND ReconciliacionID=3 AND CampoDestino='fileNumber' AND RutaDestino IS NULL
 AND EndpointID_Destino=39 AND EndpointIDOrigen=46 AND NombreCampoOrigen='personIdExternal' AND EsActivo=1;

UPDATE Config_TransformMappings SET EndpointID_Destino=21
 WHERE InterfaceID=16 AND ReconciliacionID=3 AND CampoDestino='fileNumber' AND RutaDestino IS NULL AND EndpointID_Destino IS NULL;
UPDATE Config_TransformMappings SET EsObligatorio=1
 WHERE InterfaceID=16 AND ReconciliacionID=3 AND EndpointID_Destino=21 AND EsActivo=1
 AND EXISTS (SELECT 1 FROM IF16_Obligatorios o WHERE o.Campo=CampoDestino AND o.Ruta IS RutaDestino);
INSERT OR ROLLBACK INTO IF16_Guardas SELECT COUNT(*)=16 FROM Config_TransformMappings
 WHERE InterfaceID=16 AND ReconciliacionID=3 AND EndpointID_Destino=21 AND EsActivo=1 AND EsObligatorio=1;

INSERT OR ROLLBACK INTO IF16_Guardas SELECT COUNT(*)=2 FROM Config_ReconciliacionCampos
 WHERE EsActivo=1 AND CampoIzquierda='nationalId' AND (Normalizacion IS NULL OR Normalizacion='digits')
 AND ((ReconciliacionID=3 AND CampoDerecha='document') OR (ReconciliacionID=6 AND CampoDerecha='documentIdentifier'));
UPDATE Config_ReconciliacionCampos SET Normalizacion='digits'
 WHERE EsActivo=1 AND CampoIzquierda='nationalId'
 AND ((ReconciliacionID=3 AND CampoDerecha='document') OR (ReconciliacionID=6 AND CampoDerecha='documentIdentifier'));
INSERT OR ROLLBACK INTO IF16_Guardas SELECT COUNT(*) FROM Config_TransformMappings
 WHERE InterfaceID=16 AND ReconciliacionID=6 AND CampoDestino='documentIdentifier' AND EsActivo=1
 AND EndpointIDOrigen=48 AND NombreCampoOrigen='nationalId' AND EndpointID_Destino IS NULL
 AND (Transformacion IS NULL OR Transformacion='digits');
UPDATE Config_TransformMappings SET Transformacion='digits'
 WHERE InterfaceID=16 AND ReconciliacionID=6 AND CampoDestino='documentIdentifier' AND EsActivo=1;
UPDATE Config_InterfaceSteps SET RequiereReconciliacionID=3 WHERE InterfaceID=16 AND OrdenPaso BETWEEN 9 AND 23;

-- Único histórico autorizado. No se modifica payload, intentos, HTTP ni respuesta previa.
INSERT OR ROLLBACK INTO IF16_Guardas SELECT COUNT(*) FROM Outbound_PayloadQueue
 WHERE OutboundID=1152 AND InterfaceID=16 AND LoteID=752 AND EndpointID_Destino=21
 AND CAST(json_extract(PayloadJSON,'$.fileNumber') AS TEXT)='103298'
 AND json_type(PayloadJSON,'$.documents[0].number')='text'
 AND trim(json_extract(PayloadJSON,'$.documents[0].number'))=''
 AND Intentos=2 AND HTTP_StatusCode=400
 AND (Estado IN ('PENDIENTE','REINTENTO','ERROR') OR
 (Estado='BLOQUEADO' AND MotivoBloqueo='Validación local: documents[0].number vacío; corregir origen y preparar un nuevo payload.' AND FechaBloqueo IS NOT NULL));
UPDATE Outbound_PayloadQueue
 SET Estado='BLOQUEADO', MotivoBloqueo='Validación local: documents[0].number vacío; corregir origen y preparar un nuevo payload.', FechaBloqueo=strftime('%Y-%m-%d %H:%M:%f','now')
 WHERE OutboundID=1152 AND Estado IN ('PENDIENTE','REINTENTO','ERROR');
DROP TABLE IF16_Obligatorios;
DROP TABLE IF16_PasosEsperados;
DROP TABLE IF16_Guardas;
