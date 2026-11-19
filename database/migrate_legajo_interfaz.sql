-- ============================================================================
-- WS2 — IF_LEGAJO (InterfaceID 16): una interfaz que procesa CUALQUIER legajo
--       ({{param:empleado}}) sobre 4 dominios: Empleado, Familiares, Domicilio,
--       Documento. Extensible: agregar un dominio = solo config.
--
-- Aplicar SOLO sobre la copia: deploy\engine-alta\integrarh-alta-test.db
--   .\sqlite3.exe "deploy\engine-alta\integrarh-alta-test.db" ".read database\migrate_legajo_interfaz.sql"
--
-- NO toca integrarh.db principal. IF8/IF15 quedan intactas (nada se mutac; se
-- crean filas NUEVAS con ids propios).
--
-- IDs usados (libres al momento de redactar: max iface 15, ep 35, rec 2):
--   InterfaceID 16 | Endpoints 36-45 | Reconciliaciones 3-6
--   Steps autoincrement | Acciones autoincrement | Mappings autoincrement
--
-- Mecanismo (WS1 ya implementado): {{param:empleado}} en rutas/filtros;
--   {{collect:16:IdEmployee@alta:21|fileNumber={{param:empleado}}}} en rutas de lectura
--   Visma de derecha; tokens {{idPerson}}/{{idEmployee}} en bodies de escritura
--   (derivados del snapshot + publicados como PathVariables para rutas {idEmployee}).
--
-- ----------------------------------------------------------------------------
-- DOS MODOS DE PROCESAR (no confundir; esta interfaz es el MODO A):
--
--   MODO A - legajo apuntado (a demanda, CON {{param:empleado}}): esta IF_LEGAJO.
--     Se procesa UN solo legajo por corrida. El chain "alta del empleado -> lectura
--     de sus hijos" exige que el OUTBOUND de alta (ep21) despACHE ANTES de los
--     INBOUND de familiares/domicilio/documento, y que esas rutas de lectura lleven
--     la directiva @alta:21: si el snapshot (ep16) aun no trae al legajo NUEVO
--     (recien creado en esta misma corrida), el id se toma de la RespuestaDestino
--     del alta. Ver seccion 4 (orden de pasos reordenado para este chain).
--
--   MODO B - automatizacion masiva (SIN legajo): NO es esta interfaz. Lo que decide
--     "que se procesa" no es {{param}} ni @alta, sino el CHECKPOINT request-side del
--     endpoint inbound (Config_Endpoints.CheckpointHabilitado/Campo/Tipo/Operador ->
--     el motor arma $filter=<campo> <op> <watermark> y pide solo lo nuevo desde la
--     ultima corrida COMPLETADA) + el ModoIncremental content-side (hash por clave de
--     negocio que marca NUEVO/MODIFICADO). Ahi Reconcile clasifica TODAS las novedades
--     (muchos empleados a la vez) y encola un alta/update por entidad; las lecturas de
--     hijos se hacen PARA EL CONJUNTO (collect sobre el snapshot), no por legajo, y el
--     id de un recien creado aparece en el snapshot en la corrida SIGUIENTE (o al
--     refrescar ep16 con filtro de checkpoint). Por eso el chain @alta de este archivo
--     NO aplica (ni hace falta) en el modo masivo.
-- ----------------------------------------------------------------------------
--
-- Estado por dominio:
--   Empleado    : lectura+alta+update CABLEADOS (outbound apagado p/ smoke).
--   Familiares  : lectura+alta+update CABLEADOS (outbound apagado p/ smoke).
--   Domicilio   : ALTA/UPDATE CABLEADOS y VALIDADOS en vivo. MISTERIO DEL VINCULO
--     RESUELTO: el POST/PUT exige idAddressType PLANO (no addressType{} objeto); con el
--     objeto Visma responde 200 pero deja el address HUÉRFANO (GET /{idEntity}/1 sigue
--     404; re-POST => 400 TypeAddressAlreadyExists). Con el plano, el alta linka y se
--     re-leé. PUT = POST + id (addressId). GEO nombre->id HARDCODEADO p/ candidato demo
--     (San Martin, BA); resolver de producción sigue pendiente (feature futura).
--   Documento   : CABLEADO POR COMPARACIÓN CONTRA API REAL. Contratos sondeados:
--     POST /document/api/entity-documents => 200 + id, lectura posterior OK.
--     AR: DNI(1) ^[1-9]\d{6,7}$; CUIL(10) ^[23][0347]-\d{7,8}-\d$ (con guiones). El
--     nationalId de SSFF llega en formato CUIL => idDocumentType=10 y cuerpo RAW
--     (sin transform 'digits' en el body; la clave compara ambas normalizaciones).
-- ============================================================================

-- Una IF16 instalada se actualiza con tools/aplicar-validacion-if16.ps1.
-- Este aprovisionador histórico no puede recrearla ni borrar su configuración.
.bail on
CREATE TEMP TABLE IF16_NoRecrear (Ausente INTEGER CONSTRAINT IF16_Instalada_Usar_Helper_Incremental CHECK(Ausente=1));
INSERT INTO IF16_NoRecrear SELECT NOT EXISTS (SELECT 1 FROM Config_Interfaces WHERE InterfaceID=16);
DROP TABLE IF16_NoRecrear;
.bail off
PRAGMA foreign_keys=OFF;

-- ── 0) Columnas del mecanismo WS1 (idempotentes; el engine tambien las agrega).
--     En re-ejecucion el ALTER falla con 'duplicate column'; sqlite3 lo tolera
--     (no se usa -bail) y continua. Se agregan aca para poder insertar en
--     EndpointID_Destino sin depender de que el engine haya arrancado antes.
ALTER TABLE Config_TransformMappings ADD COLUMN EndpointID_Destino INTEGER NULL;
ALTER TABLE Outbound_PayloadQueue   ADD COLUMN PathVariables       TEXT    NULL;

-- ── Reset idempotente de TODO lo de IF_LEGAJO (permite re-ejecutar) ──────────
DELETE FROM Config_TransformMappings   WHERE InterfaceID = 16;
DELETE FROM Config_InterfaceSteps      WHERE InterfaceID = 16;
DELETE FROM Config_ReconciliacionAcciones WHERE ReconciliacionID IN (3,4,5,6);
DELETE FROM Config_ReconciliacionCampos   WHERE ReconciliacionID IN (3,4,5,6);
DELETE FROM Config_Reconciliaciones       WHERE InterfaceID = 16;
DELETE FROM Config_FieldMappings     WHERE EndpointID IN (36,40,43,46,47,48,49,50);
DELETE FROM Config_EndpointParams    WHERE EndpointID IN (46,47,48,49,50);
DELETE FROM Config_Endpoints         WHERE EndpointID IN (36,37,38,39,40,41,42,43,44,45,46,47,48,49,50);
DELETE FROM Config_Interfaces        WHERE InterfaceID = 16;

-- ── 1) ENDPOINTS nuevos (clones legajo-agnósticos + recursos Visma) ──────────
-- Columnas: SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint,
--   MetodoHTTP, TablaStagingDestino, TipoBody, SoportaPaginacion,
--   JSONPath_NodosDatos, PaginaInicial, EsActivo
INSERT INTO Config_Endpoints
  (EndpointID, SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP,
   TablaStagingDestino, TipoBody, SoportaPaginacion, JSONPath_NodosDatos, PaginaInicial, EsActivo)
VALUES
  -- Familiares: lectura Visma por legajo (id derivado del snapshot ep16)
  (36, 'Visma Empleados', 6, 'LEGAJO Visma Consulta Familiares',
      'https://apim.vismalatam.com/person',
      '/api/employees/{{collect:16:IdEmployee@alta:21|fileNumber={{param:empleado}}}}/relatives',
      'GET', 'Staging_GenericData', 'NONE', 0, '$', 1, 1),
  -- Familiares: alta / update (ruta con {idEmployee} -> PathVariables)
  (37, 'Visma Empleados', 6, 'LEGAJO Visma Alta Familia',
      'https://apim.vismalatam.com/mediator',
      '/api/relative-mediator/employee/{idEmployee}/relative',
      'POST', 'Staging_GenericData', 'JSON', 0, '$.data', 1, 1),
  (38, 'Visma Empleados', 6, 'LEGAJO Visma Modificacion Familia',
      'https://apim.vismalatam.com/mediator',
      '/api/relative-mediator/employee/{idEmployee}/relative',
      'PUT', 'Staging_GenericData', 'JSON', 0, '$.data', 1, 1),
  -- Empleado: update (ruta estatica, ids en el cuerpo -> sin PathVariables)
  (39, 'Visma Empleados', 6, 'LEGAJO Visma Modificar Empleado',
      'https://apim.vismalatam.com/mediator',
      '/api/employee-mediator',
      'PUT', 'Staging_GenericData', 'JSON', 0, '$.data', 1, 1),
  -- Domicilio: lectura Visma por legajo (idPerson en la ruta)
  (40, 'Visma Empleados', 6, 'LEGAJO Visma Consulta Domicilio',
      'https://apim.vismalatam.com/contact',
      '/api/addresses/{{collect:16:idPerson@alta:21|fileNumber={{param:empleado}}}}/1',
      'GET', 'Staging_GenericData', 'NONE', 0, '$', 1, 1),
  -- Domicilio: alta / update (ruta estatica, ids en el cuerpo) [CONTRATO VALIDADO en vivo]
  (41, 'Visma Empleados', 6, 'LEGAJO Visma Alta Domicilio',
      'https://apim.vismalatam.com/contact', '/api/addresses',
      'POST', 'Staging_GenericData', 'JSON', 0, '$.data', 1, 1),
  (42, 'Visma Empleados', 6, 'LEGAJO Visma Modificar Domicilio',
      'https://apim.vismalatam.com/contact', '/api/addresses',
      'PUT', 'Staging_GenericData', 'JSON', 0, '$.data', 1, 1),
  -- Documento: lectura Visma por legajo (idPerson en query string; sin isDocumentExpired)
  (43, 'Visma Empleados', 6, 'LEGAJO Visma Consulta Documento',
      'https://apim.vismalatam.com/document',
      '/api/entity-documents?idEntity={{collect:16:idPerson@alta:21|fileNumber={{param:empleado}}}}&identityTypeId=1',
      'GET', 'Staging_GenericData', 'NONE', 0, '$', 1, 1),
  -- Documento: alta cableada por comparación contra API real / update diferido (PUT sin validar, requiere documentId)
  (44, 'Visma Empleados', 6, 'LEGAJO Visma Alta Documento',
      'https://apim.vismalatam.com/document', '/api/entity-documents',
      'POST', 'Staging_GenericData', 'JSON', 0, '$.data', 1, 1),
  (45, 'Visma Empleados', 6, 'LEGAJO Visma Modificar Documento',
      'https://apim.vismalatam.com/document', '/api/entity-documents',
      'PUT', 'Staging_GenericData', 'JSON', 0, '$.data', 1, 1);

-- ── 2) FIELD MAPPINGS de los endpoints de lectura nuevos (derecha) ───────────
-- ep36 (relatives): clon de ep31 (mismos paths relativos al nodo $ del array).
INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo, EsClaveNegocio) VALUES
 (36,'$.id',                      'Value001','TEXT','id',1,0),
 (36,'$.active',                  'Value002','TEXT','active',1,0),
 (36,'$.familyDependent',         'Value003','TEXT','familyDependent',1,0),
 (36,'$.relationshipType.id',     'Value004','TEXT','idRelationshipType',1,0),
 (36,'$.relationshipType.description','Value005','TEXT','relationshipType',1,0),
 (36,'$.physicalPerson.id',       'Value006','TEXT','idPhysicalPerson',1,0),
 (36,'$.physicalPerson.name',     'Value007','TEXT','name',1,0),
 (36,'$.physicalPerson.secondName','Value008','TEXT','secondName',1,0),
 (36,'$.physicalPerson.lastName', 'Value009','TEXT','lastName',1,0),
 (36,'$.physicalPerson.secondLastName','Value010','TEXT','secondLastName',1,0),
 (36,'$.physicalPerson.age',      'Value011','TEXT','age',1,0);

-- ep40 (domicilio): un objeto por array; el 404 (sin domicilio) => lado derecho vacio => C6.
INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo, EsClaveNegocio) VALUES
 (40,'$.id',            'Value001','TEXT','addressId',1,0),
 (40,'$.street',        'Value002','TEXT','street',1,1),          -- clave de correlacion (texto)
 (40,'$.streetNumber',  'Value003','TEXT','streetNumber',1,0),
 (40,'$.zipCode',       'Value004','TEXT','zipCode',1,0),
 (40,'$.betweenStreets','Value005','TEXT','betweenStreets',1,0),
 (40,'$.floor',         'Value006','TEXT','floor',1,0),
 (40,'$.department',    'Value007','TEXT','department',1,0),
 (40,'$.neighborhood',  'Value008','TEXT','neighborhood',1,0),
 (40,'$.idCountry',     'Value009','TEXT','idCountry',1,0),
 (40,'$.idState',       'Value010','TEXT','idState',1,0),
 (40,'$.idCity',        'Value011','TEXT','idCity',1,0),
 (40,'$.addressType.id','Value012','TEXT','idAddressType',1,0),
 (40,'$.default',       'Value013','TEXT','default',1,0);

-- ep43 (documento): array; id y documentType.id solo viven aqui (necesarios p/ update futuro).
INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo, EsClaveNegocio) VALUES
 (43,'$.id',                    'Value001','TEXT','documentId',1,0),
 (43,'$.idCountry',             'Value002','TEXT','idCountry',1,0),
 (43,'$.creationDate',          'Value003','TEXT','creationDate',1,0),
 (43,'$.expirationDate',        'Value004','TEXT','expirationDate',1,0),
 (43,'$.documentType.id',       'Value005','TEXT','idDocumentType',1,0),
 (43,'$.documentType.description','Value006','TEXT','documentTypeDesc',1,0),
 (43,'$.documentIdentifier',    'Value007','TEXT','documentIdentifier',1,1),   -- clave de correlacion
 (43,'$.idEntity',              'Value008','TEXT','idEntity',1,0),
 (43,'$.idEntityType',          'Value009','TEXT','idEntityType',1,0),
 (43,'$.mainDocument',          'Value010','TEXT','mainDocument',1,0),
 (43,'$.idEmployee',            'Value011','TEXT','idEmployee',1,0);

-- ── 3) INTERFAZ 16 (inactiva p/ que no la tome el scheduler; smoke manual) ───
INSERT INTO Config_Interfaces
  (InterfaceID, NombreInterface, Descripcion, TipoUnidadTiempo, IntervaloTiempo,
   HoraInicio, HoraFinPermitida, EsActivo, ParametrosEjecucion)
VALUES
  (16, 'IF_LEGAJO',
   'Interfaz legajo-agnostica: Empleado+Familiares+Domicilio+Documento para {{param:empleado}}',
   'MINUTOS', 999, '00:00:00', '23:59:59', 0, '{"empleado":"103310"}');
UPDATE Config_Interfaces SET ProximaEjecucion = NULL WHERE InterfaceID = 16;

-- ── 4) PASOS (orden = chain MODO A: alta empleado ANTES de leer hijos) ───────
-- Cadena para legajo NUEVO: snapshot + izquierda Empleado -> Reconcile Empleado
-- (encola alta) -> OUTBOUND alta (crea el empleado y deja el id en RespuestaDestino)
-- -> lectura hijos Visma (ruta @alta:21: toma ese id cuando el snapshot aun no trae
-- al recien creado) -> Reconciles de hijos -> OUTBOUND hijos. Para legajo EXISTENTE
-- el id sale del snapshot ep16 y @alta no interviene.
-- OUTBOUNDS EsActivo=0 por defecto (smoke enqueue-only, no entrega): para que el
-- chain @alta resuelva el id de un NUEVO hay que HABILITAR el outbound de alta (ep21),
-- que sea el que deje una fila ENVIADA con RespuestaDestino.
INSERT INTO Config_InterfaceSteps
  (InterfaceID, OrdenPaso, TipoPaso, EndpointID_Inbound, EndpointID_Outbound,
   TransformHandler, EsActivo, TenantId, ModoIncremental, Filtro, ReconciliacionID)
VALUES
 -- (a) foto (ids de legajos existentes) + izquierda de Empleado
 (16, 1, 'INBOUND_API',           16, NULL, NULL,        1, '3710', 0, NULL, NULL), -- snapshot ep16
 (16, 2, 'INBOUND_API',            9, NULL, NULL,        1, NULL,   0, NULL, NULL), -- ssff PerPerson
 (16, 3, 'INBOUND_API',            8, NULL, NULL,        1, NULL,   0, NULL, NULL), -- ssff PerPersonal
 (16, 4, 'INBOUND_API',           10, NULL, NULL,        1, NULL,   0, NULL, NULL), -- ssff PerNationalId
 (16, 5, 'INBOUND_API',            4, NULL, NULL,        1, NULL,   0, NULL, NULL), -- ssff EmpEmployment
 -- (b) Empleado: clasifica y encola; ALTA/UPDATE despachados ANTES de leer los hijos
 (16, 6, 'CONSOLIDATE_TRANSFORM', NULL, NULL, 'Reconcile',1,'3710', 0,
        'personIdExternal={{param:empleado}}', 3),                                    -- Empleado
 (16, 7, 'OUTBOUND_API',          NULL, 21, NULL,        0, '3710', 0, NULL, NULL),   -- empleado alta (alimenta @alta:21)
 (16, 8, 'OUTBOUND_API',          NULL, 39, NULL,        0, '3710', 0, NULL, NULL),   -- empleado update
 -- (c) derecha de hijos Visma (ruta con @alta:21) + izquierda de hijos
 (16, 9, 'INBOUND_API',           36, NULL, NULL,        1, '3710', 0, NULL, NULL), -- visma familiares
 (16,10, 'INBOUND_API',           40, NULL, NULL,        1, '3710', 0, NULL, NULL), -- visma domicilio
 (16,11, 'INBOUND_API',           43, NULL, NULL,        1, '3710', 0, NULL, NULL), -- visma documento
 (16,12, 'INBOUND_API',           11, NULL, NULL,        1, NULL,   0, NULL, NULL), -- ssff PerAddressDEFLT
 (16,13, 'INBOUND_API',           30, NULL, NULL,        1, NULL,   0, NULL, NULL), -- ssff relationship
 (16,14, 'INBOUND_API',           34, NULL, NULL,        1, NULL,   0, NULL, NULL), -- ssff familiar person
 -- (d) Reconciles de hijos -> OUTBOUND hijos
 (16,15, 'CONSOLIDATE_TRANSFORM', NULL, NULL, 'Reconcile',1,'3710', 0,
        'personIdExternal_personIdExternal={{param:empleado}}', 4),                   -- Familiares
 (16,16, 'CONSOLIDATE_TRANSFORM', NULL, NULL, 'Reconcile',1,'3710', 0,
        'personIdExternal={{param:empleado}}', 5),                                    -- Domicilio
 (16,17, 'CONSOLIDATE_TRANSFORM', NULL, NULL, 'Reconcile',1,'3710', 0,
        'personIdExternal={{param:empleado}}', 6),                                    -- Documento
 (16,18, 'OUTBOUND_API',          NULL, 37, NULL,        0, '3710', 0, NULL, NULL),   -- fam alta
 (16,19, 'OUTBOUND_API',          NULL, 38, NULL,        0, '3710', 0, NULL, NULL),   -- fam update
 (16,20, 'OUTBOUND_API',          NULL, 41, NULL,        0, '3710', 0, NULL, NULL),   -- dom alta (diferido)
 (16,21, 'OUTBOUND_API',          NULL, 42, NULL,        0, '3710', 0, NULL, NULL),   -- dom update (diferido)
 (16,22, 'OUTBOUND_API',          NULL, 44, NULL,        0, '3710', 0, NULL, NULL),   -- doc alta (diferido)
 (16,23, 'OUTBOUND_API',          NULL, 45, NULL,        0, '3710', 0, NULL, NULL);   -- doc update (diferido)

-- ── 5) RECONCILIACIONES (una por dominio) ────────────────────────────────────
INSERT INTO Config_Reconciliaciones
  (ReconciliacionID, InterfaceID, Nombre, EndpointID_Derecha,
   CampoClave_Izquierda, Normalizacion_Izquierda,
   CampoPreferencia_Izquierda, ValorPreferencia_Izquierda,
   CampoClave_Derecha, Normalizacion_Derecha, PoliticaNullClave, EsActivo, EndpointsIzquierda)
VALUES
 (3, 16, 'LEGAJO Empleado',  16, 'personIdExternal', 'trim', 'isPrimary', 'true',
        'fileNumber', 'trim', 'CUARENTENA', 1, '8,9,10,4'),
 (4, 16, 'LEGAJO Familiares',36, 'firstName;lastName', 'upper', NULL, NULL,
        'name;lastName', 'upper', 'CUARENTENA', 1, '30,34'),
 (5, 16, 'LEGAJO Domicilio', 40, 'addressType', 'map:home=2', NULL, NULL,
        'idAddressType', 'trim', 'CUARENTENA', 1, '11'),
 (6, 16, 'LEGAJO Documento', 43, 'nationalId', 'digits', 'isPrimary', 'true',
        'documentIdentifier', 'digits', 'CUARENTENA', 1, '10');
-- Empleado (rec3) empareja por LEGAJO: SSFF personIdExternal <-> Visma fileNumber (trim).
--   Es la clave natural de esta interfaz legajo-agnostica; evita el falso C1 (alta) cuando
--   el CUIL difiere en el digito verificador (SSFF ...-3 vs Visma ...-4 => FileNumberExists).
--   Con match por fileNumber, un legajo ya existente clasifica C3 (update) y el id se toma
--   del snapshot; los campos comparados (nationalId vs document) deciden C2 vs C3.
-- Documento (rec6) sigue emparejando por DIGITS (compara el numero de documento en si):
--   izquierda '20-25856562-3' y derecha '20258565623' colisionan bien; el cuerpo lleva RAW.
-- Domicilio (rec5) empareja por TIPO de address, NO por calle: SSFF addressType 'home' ->
--   Visma idAddressType 2 via 'map:home=2' (Normalizacion de clave). Correlar por calle era
--   fragil: un cambio legitimo de calle no casaba -> C1 alta -> TypeAddressAlreadyExists.
--   Con clave por tipo, el unico address del empleado casa -> calle distinta = C3 update(42).

-- ── 6) ACCIONES por reconciliacion ───────────────────────────────────────────
-- Empleado y Familiares: escrituras activas (C1/C6 alta, C3 update).
-- Domicilio y Documento: alta/update con EsActivo=0 (diferidas); lectura sigue
--   clasificando C2/C3/C4 pero no encola escritura.
INSERT INTO Config_ReconciliacionAcciones (ReconciliacionID, Codigo, Accion, EndpointID_Destino, EsActivo) VALUES
 -- Empleado (rec 3)
 (3,'C1','ENQUEUE',21,1),(3,'C6','ENQUEUE',21,1),(3,'C3','ENQUEUE',39,1),
 (3,'C2','SKIP',NULL,1),(3,'C4','NOTOUCH',NULL,1),(3,'C5','CUARENTENA',NULL,1),(3,'C7','CUARENTENA',NULL,1),
 -- Familiares (rec 4)
 (4,'C1','ENQUEUE',37,1),(4,'C6','ENQUEUE',37,1),(4,'C3','ENQUEUE',38,1),
 (4,'C2','SKIP',NULL,1),(4,'C4','NOTOUCH',NULL,1),(4,'C5','CUARENTENA',NULL,1),(4,'C7','CUARENTENA',NULL,1),
 -- Domicilio (rec 5): ALTA/UPDATE ACTIVAS (contrato validado en vivo; ver 8d).
 -- C6 = ENQUEUE alta: destino vacio (404 sin domicilio) es ALTA inicial, no SKIP.
 (5,'C1','ENQUEUE',41,1),(5,'C6','ENQUEUE',41,1),(5,'C3','ENQUEUE',42,1),
 (5,'C2','SKIP',NULL,1),(5,'C4','NOTOUCH',NULL,1),(5,'C5','CUARENTENA',NULL,1),(5,'C7','CUARENTENA',NULL,1),
 -- Documento (rec 6): ALTA + UPDATE ACTIVAS (PUT entity-documents validado, ver 8e).
 (6,'C1','ENQUEUE',44,1),(6,'C6','ENQUEUE',44,1),(6,'C3','ENQUEUE',45,1),
 (6,'C2','SKIP',NULL,1),(6,'C4','NOTOUCH',NULL,1),(6,'C5','CUARENTENA',NULL,1),(6,'C7','CUARENTENA',NULL,1);

-- ── 7) CAMPOS COMPARADOS (para clasificar C2 sin-cambio vs C3 modificado) ─────
-- Familiares (rec 4) y Empleado (rec 3) comparan nombre/documento (los de texto).
-- Domicilio (rec 5) compara solo campos de texto (el destino trae ids en el resto).
INSERT INTO Config_ReconciliacionCampos (ReconciliacionID, CampoIzquierda, CampoDerecha, EsActivo) VALUES
 (3,'nationalId','document',1),
 (4,'firstName','name',1),(4,'lastName','lastName',1),
 (5,'Calle_principal','street',1),(5,'Entre_Calles','streetNumber',1),
 (5,'zipCode','zipCode',1),
 -- Documento: nacionalidad no se compara (Visma no la devuelve en entity-documents);
 -- la colisión digits hace que DNI y CUIL del mismo legajo se vean como iguales (C2).
 (6,'nationalId','documentIdentifier',1);

-- ── 8) TRANSFORM MAPPINGS por dominio/destino ────────────────────────────────
-- Clave de consolidacion (fileNumber <- personIdExternal ep9) compartida.
-- Empleado: alta (ep21) y update (ep39) tienen CUERPOS DISTINTOS -> EndpointID_Destino.
-- Familiares: alta/update mismo cuerpo (relative-mediator) -> destino NULL (compartido).
-- Domicilio: solo mapeo de clave (escritura diferida; ver blocker en cabecera).
-- Documento: clave + cuerpo ALTA (ep44) cableado contra API real (ver 8f).

-- 8a) Empleado: claves compartidas + cuerpo ALTA (ep21, plano)
INSERT INTO Config_TransformMappings
  (InterfaceID, CampoDestino, EndpointIDOrigen, NombreCampoOrigen, EsClaveConsolidacion,
   RutaDestino, ValorConstante, Transformacion, Orden, EsActivo, ReconciliacionID, EndpointID_Destino)
VALUES
 (16,'fileNumber', 9,'personIdExternal',1, NULL, NULL, NULL, 1,1, 3, NULL),
 -- ALTA basic-employees (ep21): cuerpo plano + documents[] con number/idType
 (16,'name',               8,'firstName',  0, NULL,        NULL,    NULL,              10,1, 3, 21),
 (16,'lastName',           8,'lastName',   0, NULL,        NULL,    NULL,              11,1, 3, 21),
 (16,'gender',             8,'gender',     0, NULL,        NULL,    'int',             12,1, 3, 21),
 (16,'dateOfBirth',        9,'dateOfBirth',0, NULL,        NULL,    'sfdate_mdyyyy_iso',13,1, 3, 21),
 (16,'hireDate',           4,'startDate',  0, NULL,        NULL,    'sfdate_mdyyyy_iso',14,1, 3, 21),
 (16,'active',             0,'',           0, NULL,        'true',  'bool',            15,1, 3, 21),
 (16,'residesAbroad',      0,'',           0, NULL,        'false', 'bool',            16,1, 3, 21),
 (16,'disabilityPension',  0,'',           0, NULL,        'false', 'bool',            17,1, 3, 21),
 (16,'idOrganizationModel',0,'',           0, NULL,        '3',     'int',             18,1, 3, 21),
 (16,'idCountryOfBirth',   0,'',           0, NULL,        '1',     'int',             19,1, 3, 21),
 (16,'idNationality',      0,'',           0, NULL,        '1',     'int',             20,1, 3, 21),
 (16,'idType',             0,'',           0, 'documents[]','5',    'int',             21,1, 3, 21),
 (16,'number',            10,'nationalId', 0, 'documents[]',NULL,    'digits',          22,1, 3, 21),
 (16,'main',               0,'',           0, 'documents[]','true',  'bool',            23,1, 3, 21),
 (16,'idCountry',          0,'',           0, 'documents[]','1',     'int',             24,1, 3, 21);

-- 8b) Empleado: cuerpo UPDATE employee-mediator (ep39): person.{...} envuelto + id={{idPerson}}.
--     documents[] se OMITE aqui (requisito obligatorio en update aun por confirmar contra API real).
INSERT INTO Config_TransformMappings
  (InterfaceID, CampoDestino, EndpointIDOrigen, NombreCampoOrigen, EsClaveConsolidacion,
   RutaDestino, ValorConstante, Transformacion, Orden, EsActivo, ReconciliacionID, EndpointID_Destino)
VALUES
 (16,'id',                0,'',            0, 'person', '{{idPerson}}','int',          40,1, 3, 39),
 (16,'name',              8,'firstName',   0, 'person', NULL,          'trim',         41,1, 3, 39),
 (16,'lastName',          8,'lastName',   0, 'person', NULL,          'trim',         42,1, 3, 39),
 (16,'dateOfBirth',       9,'dateOfBirth', 0, 'person', NULL,          'sfdate_mdyyyy_iso',43,1, 3, 39),
 (16,'gender',            8,'gender',      0, 'person', NULL,          'map:M=1,F=2',  44,1, 3, 39),
 (16,'idMaritalStatus',   0,'',            0, 'person', '1',           'int',          45,1, 3, 39),
 (16,'idNationality',     0,'',            0, 'person', '1',           'int',          46,1, 3, 39),
 (16,'idEntityType',      0,'',            0, 'person', '1',           'int',          47,1, 3, 39),
 (16,'idDocumentCountry', 0,'',            0, 'person', '3',           'int',          48,1, 3, 39),
 (16,'fileNumber',        9,'personIdExternal',0, NULL,  NULL,          NULL,           49,1, 3, 39),
 (16,'hireDate',          4,'startDate',   0, NULL,     NULL,          'sfdate_mdyyyy_iso',50,1, 3, 39);

-- 8c) Familiares (rec 4): cuerpo relative-mediator (alta y update identicos -> destino NULL).
--     idEmployee derivado del legajo via token {{idEmployee}} (y publica PathVariables {idEmployee}).
--     documents[] es OPCIONAL: se emite solo si el familiar tiene documento, via el guardian de
--     arreglo 'documents[]?documentIdentifier'. Visma rechaza el bloque con documentIdentifier
--     vacio (400 DocumentIdentifierIsRequired / InvalidDocumentIdentifier) y el alta SIN bloque
--     es valida (verificado en vivo con familiares sin nationalId en SSFF).
INSERT INTO Config_TransformMappings
  (InterfaceID, CampoDestino, EndpointIDOrigen, NombreCampoOrigen, EsClaveConsolidacion,
   RutaDestino, ValorConstante, Transformacion, Orden, EsActivo, ReconciliacionID, EndpointID_Destino)
VALUES
 (16,'personIdExternal',   30,'relatedPersonIdExternal',1,'relative.additionalAttributes',NULL,NULL, 60,1, 4, NULL),
 (16,'name',               30,'firstName',  0,'person',   NULL,'trim',   61,1, 4, NULL),
 (16,'lastName',           30,'lastName',   0,'person',   NULL,'trim',   62,1, 4, NULL),
 (16,'dateOfBirth',        34,'dateOfBirth',0,'person',   NULL,'sfdate_mdyyyy_iso',89,1, 4, NULL),  -- Visma exige DateOfBirth en el alta (400 si falta)
 (16,'idNationality',      0,'',            0,'person',   '1','int',     63,1, 4, NULL),
 (16,'idCountryOfBirth',   0,'',            0,'person',   '3','int',     64,1, 4, NULL),
 (16,'idEntityType',       0,'',            0,'person',   '1','int',     65,1, 4, NULL),
 (16,'residesAbroad',      0,'',            0,'person',   'false','bool',66,1, 4, NULL),
 (16,'disabilityPension',  0,'',            0,'person',   'false','bool',67,1, 4, NULL),
 (16,'idDocumentType',     0,'',            0,'documents[]?documentIdentifier','1','int',   68,1, 4, NULL),
 (16,'documentIdentifier',30,'nationalId',   0,'documents[]?documentIdentifier',NULL,'digits',69,1, 4, NULL),  -- documento del familiar: Value021 = $.relNationalIdNav.nationalId (vacio si no tiene)
 (16,'idCountry',          0,'',            0,'documents[]?documentIdentifier','3','int',   70,1, 4, NULL),
 (16,'mainDocument',       0,'',            0,'documents[]?documentIdentifier','true','bool',71,1, 4, NULL),
 (16,'idEntityType',       0,'',            0,'documents[]?documentIdentifier','1','int',   72,1, 4, NULL),
 (16,'idEmployee',         0,'',            0,'documents[]?documentIdentifier','{{idEmployee}}','int', 73,1, 4, NULL),
 (16,'idEmployee',         0,'',            0,'relative', '{{idEmployee}}','int',    74,1, 4, NULL),
 (16,'idPerson',           0,'',            0,'relative', '0','int',     75,1, 4, NULL),
 (16,'startDate',         30,'startDate',   0,'relative', NULL,'sfdate_mdyyyy_iso', 76,1, 4, NULL),
 (16,'idRelationshipType', 0,'',            0,'relative', '2','int',     77,1, 4, NULL),
 (16,'active',             0,'',            0,'relative', 'true','bool', 78,1, 4, NULL),
 (16,'familyDependent',    0,'',            0,'relative', 'false','bool',79,1, 4, NULL),
 (16,'lifeInsuranceBeneficiary',0,'',       0,'relative', 'false','bool',80,1, 4, NULL),
 (16,'adopted',            0,'',            0,'relative', 'false','bool',81,1, 4, NULL),
 (16,'nurserySchool',      0,'',            0,'relative', 'false','bool',82,1, 4, NULL),
 (16,'disability',         0,'',            0,'relative', 'false','bool',83,1, 4, NULL),
 (16,'familySalaryPay',    0,'',            0,'relative', 'false','bool',84,1, 4, NULL),
 (16,'emergencyContact',   0,'',            0,'relative', 'false','bool',85,1, 4, NULL),
 (16,'notRelatedToAnExistingPerson',0,'',   0,'',         'true','bool',  86,1, 4, NULL);

-- 8d) Domicilio (rec 5): clave + cuerpo ALTA(41)/UPDATE(42), VALIDADO en vivo.
--     idAddressType PLANO (=2 Particular/home) es la clave del vinculo; addressType{} objeto NO.
--     streetNumber sale de Entre_Calles (SSFF pone el numero ahi). GEO id* hardcodeado p/ demo.
--     PUT(42) = cuerpo compartido + id = addressId del lado derecho (ep40 matched).
INSERT INTO Config_TransformMappings
  (InterfaceID, CampoDestino, EndpointIDOrigen, NombreCampoOrigen, EsClaveConsolidacion,
   RutaDestino, ValorConstante, Transformacion, Orden, EsActivo, ReconciliacionID, EndpointID_Destino)
VALUES
 (16,'street',          11,'Calle_principal',1, NULL, NULL,     NULL,    90,1, 5, NULL),  -- clave de consolidacion + campo real
 (16,'streetNumber',    11,'Entre_Calles',   0, NULL, NULL,     NULL,    91,1, 5, NULL),  -- SSFF deja el numero en Entre_Calles
 (16,'betweenStreets',   0,'',               0, NULL, '',       NULL,    92,1, 5, NULL),
 (16,'zipCode',         11,'zipCode',        0, NULL, NULL,     NULL,    93,1, 5, NULL),
 (16,'idCountry',        0,'',               0, NULL, '3',      'int',   94,1, 5, NULL),  -- AR
 (16,'idState',          0,'',               0, NULL, '97',     'int',   95,1, 5, NULL),  -- Buenos Aires (DEMO)
 (16,'idCity',           0,'',               0, NULL, '25134',  'int',   96,1, 5, NULL),  -- San Martin (DEMO; resolver pendiente)
 (16,'default',          0,'',               0, NULL, 'true',   'bool',  97,1, 5, NULL),
 (16,'idAddressType',    0,'',               0, NULL, '2',      'int',   98,1, 5, NULL),  -- Particular/home - PLANO (vinculo)
 (16,'idEntity',         0,'',               0, NULL, '{{idPerson}}','int',99,1, 5, NULL),
 (16,'idEntityType',     0,'',               0, NULL, '1',      'int',  100,1, 5, NULL),
 (16,'aditionalAttributes',0,'',             0, NULL, '{"IdZona":"","IdPartido":"","Sector":"","Torre":"","Manzana":"","Kilometro":"","Circunscripcion":"","Cuerpo":"","Lote":"","Parcela":"","Bloque":"","Seccion":"","Casa":""}','json',101,1, 5, NULL),
 -- update (42) agrega id = addressId del lado derecho (ep40 matched):
 (16,'id',              40,'addressId',      0, NULL, NULL,     'int',  102,1, 5, 42);

-- 8e) Documento (rec 6): clave + cuerpo ALTA(44)/UPDATE(45) entity-documents, validado en vivo.
--     ALTA(44) usa idDocumentType=10 (CUIL); UPDATE(45) conserva el tipo REAL del doc desde el
--     snapshot ep43 (mandar 10 en el PUT choca: TypeDocumentExistsForEntityType; omitirlo:
--     IdDocumentTypeIsRequired). documentIdentifier RAW (los guiones los exige el patron CUIL).
--     PUT(45) = cuerpo compartido + id = documentId del lado derecho (ep43 matched).
INSERT INTO Config_TransformMappings
  (InterfaceID, CampoDestino, EndpointIDOrigen, NombreCampoOrigen, EsClaveConsolidacion,
   RutaDestino, ValorConstante, Transformacion, Orden, EsActivo, ReconciliacionID, EndpointID_Destino)
VALUES
 (16,'idEntity',           0,'',           0, NULL, '{{idPerson}}','int',  96,1, 6, NULL),
 (16,'idEntityType',       0,'',           0, NULL, '1',           'int',  97,1, 6, NULL),
 (16,'idCountry',          0,'',           0, NULL, '3',           'int',  98,1, 6, NULL),  -- AR
 (16,'idDocumentType',     0,'',           0, NULL, '10',          'int',  99,1, 6, 44),  -- CUIL: SOLO ALTA(44); el PUT toma el tipo real del snapshot
 (16,'documentIdentifier',10,'nationalId', 1, NULL, NULL,          NULL,  100,1, 6, NULL),  -- RAW (guiones) + clave de consolidacion
 (16,'mainDocument',       0,'',           0, NULL, 'true',        'bool',101,1, 6, NULL),
 -- update (45) agrega id = documentId del lado derecho (ep43 matched):
 (16,'id',                43,'documentId', 0, NULL, NULL,          'int', 102,1, 6, 45),
 -- update (45) conserva el tipo REAL del documento desde el snapshot ep43, no el 10 del alta:
 (16,'idDocumentType',    43,'idDocumentType',0, NULL, NULL,        'int', 103,1, 6, 45);

-- ── 9) CLONES SSFF con $filter request-side (MODO A: baja 1 en vez de ~1500) ──
--   Causa de la lentitud: los SSFF grandes (ep8/9/10/4/11) estan COMPARTIDOS con
--   IF2/6/8/14/15 (modo masivo, SIN {{param}}); no se les puede poner el filtro en
--   la ruta sin romperlos ({{param}} falta => falla-alto). Solucion: clonar los 5 del
--   lado Empleado/Domicilio/Documento con $filter por legajo y repuntear SOLO IF16.
--   El motor resuelve {{param:empleado}} en la URL del inbound (PaginationEngine: tras
--   UrlBuilder, antes de pedir). Campos codificados (%20 espacio, %27 comilla) para que
--   la ruta sea URL valida y el literal SQL no necesite comillas.
--   ep46<-9 PerPerson | ep47<-8 PerPersonal | ep48<-10 PerNationalId | ep49<-4 EmpEmployment | ep50<-11 PerAddressDEFLT
INSERT INTO Config_Endpoints
  (EndpointID, SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP,
   TablaStagingDestino, TipoBody, SoportaPaginacion, TipoPaginacion, JSONPath_NodosDatos,
   JSONPath_TotalRegistros, NombreParamPagina, NombreParamTamano, TamanoPagina, PaginaInicial, EsActivo)
VALUES
  (46, 'SAP_SF_SBX', 4, 'LEGAJO PerPerson (filtro)',
      'https://apisalesdemo8.successfactors.com',
      '/odata/v2/PerPerson?$filter=personIdExternal%20eq%20%27{{param:empleado}}%27',
      'GET', 'Staging_GenericData', 'NONE', 1, 'OFFSET', '$.d.results', '$.d.__count', '$skip', '$top', 100, 0, 1),
  (47, 'SAP_SF_SBX', 4, 'LEGAJO PerPersonal (filtro)',
      'https://apisalesdemo8.successfactors.com',
      '/odata/v2/PerPersonal?$filter=personIdExternal%20eq%20%27{{param:empleado}}%27',
      'GET', 'Staging_GenericData', 'NONE', 1, 'OFFSET', '$.d.results', '$.d.__count', '$skip', '$top', 100, 0, 1),
  -- ep48 agrega 'and isPrimary eq true': SSFF trae DNI+CUIL por legajo; el DNI secundario
  -- hacia C3 espurio en Empleado (compare tomaba el DNI -> update -> gender 400) y C1 en
  -- Documento (DNI mandado con idDocumentType=10/CUIL -> InvalidDocumentIdentifier). Tomando
  -- solo el primario (CUIL): Empleado C2 y Documento C2 => 0 writes fallidos.
  (48, 'SAP_SF_SBX', 4, 'LEGAJO PerNationalId (filtro primario)',
      'https://apisalesdemo8.successfactors.com',
      '/odata/v2/PerNationalId?$filter=personIdExternal%20eq%20%27{{param:empleado}}%27%20and%20isPrimary%20eq%20true',
      'GET', 'Staging_GenericData', 'NONE', 1, 'OFFSET', '$.d.results', '$.d.__count', '$skip', '$top', 100, 0, 1),
  (49, 'SAP_SF_SBX', 4, 'LEGAJO EmpEmployment (filtro)',
      'https://apisalesdemo8.successfactors.com',
      '/odata/v2/EmpEmployment?$filter=personIdExternal%20eq%20%27{{param:empleado}}%27',
      'GET', 'Staging_GenericData', 'NONE', 1, 'OFFSET', '$.d.results', '$.d.__count', '$skip', '$top', 100, 0, 1),
  (50, 'SAP_SF_SBX', 4, 'LEGAJO PerAddressDEFLT (filtro)',
      'https://apisalesdemo8.successfactors.com',
      '/odata/v2/PerAddressDEFLT?$filter=personIdExternal%20eq%20%27{{param:empleado}}%27',
      'GET', 'Staging_GenericData', 'NONE', 1, 'OFFSET', '$.d.results', '$.d.__count', '$skip', '$top', 100, 0, 1);

-- Params heredados de los origen ($format=json, $inlinecount=allpages)
INSERT INTO Config_EndpointParams (EndpointID, NombreParametro, ValorParametro, EsDinamico, EsActivo)
     SELECT 46, NombreParametro, ValorParametro, EsDinamico, EsActivo FROM Config_EndpointParams WHERE EndpointID = 9
UNION ALL SELECT 47, NombreParametro, ValorParametro, EsDinamico, EsActivo FROM Config_EndpointParams WHERE EndpointID = 8
UNION ALL SELECT 48, NombreParametro, ValorParametro, EsDinamico, EsActivo FROM Config_EndpointParams WHERE EndpointID = 10
UNION ALL SELECT 49, NombreParametro, ValorParametro, EsDinamico, EsActivo FROM Config_EndpointParams WHERE EndpointID = 4
UNION ALL SELECT 50, NombreParametro, ValorParametro, EsDinamico, EsActivo FROM Config_EndpointParams WHERE EndpointID = 11;

-- Field mappings heredadas de los origen (mismos JSON_Path / columnas de staging)
INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo, EsClaveNegocio)
     SELECT 46, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo, EsClaveNegocio FROM Config_FieldMappings WHERE EndpointID = 9
UNION ALL SELECT 47, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo, EsClaveNegocio FROM Config_FieldMappings WHERE EndpointID = 8
UNION ALL SELECT 48, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo, EsClaveNegocio FROM Config_FieldMappings WHERE EndpointID = 10
UNION ALL SELECT 49, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo, EsClaveNegocio FROM Config_FieldMappings WHERE EndpointID = 4
UNION ALL SELECT 50, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo, EsClaveNegocio FROM Config_FieldMappings WHERE EndpointID = 11;

-- Repuntear PASOS de IF16 a los clones (no toca IF2/6/8/14/15)
UPDATE Config_InterfaceSteps SET EndpointID_Inbound = 46 WHERE InterfaceID = 16 AND OrdenPaso = 2;   -- PerPerson
UPDATE Config_InterfaceSteps SET EndpointID_Inbound = 47 WHERE InterfaceID = 16 AND OrdenPaso = 3;   -- PerPersonal
UPDATE Config_InterfaceSteps SET EndpointID_Inbound = 48 WHERE InterfaceID = 16 AND OrdenPaso = 4;   -- PerNationalId
UPDATE Config_InterfaceSteps SET EndpointID_Inbound = 49 WHERE InterfaceID = 16 AND OrdenPaso = 5;   -- EmpEmployment
UPDATE Config_InterfaceSteps SET EndpointID_Inbound = 50 WHERE InterfaceID = 16 AND OrdenPaso = 12;  -- PerAddressDEFLT

-- Reconciles: lado izquierda pasa a los clones
UPDATE Config_Reconciliaciones SET EndpointsIzquierda = '47,46,48,49' WHERE ReconciliacionID = 3; -- Empleado
UPDATE Config_Reconciliaciones SET EndpointsIzquierda = '50'          WHERE ReconciliacionID = 5; -- Domicilio
UPDATE Config_Reconciliaciones SET EndpointsIzquierda = '48'          WHERE ReconciliacionID = 6; -- Documento

-- Transform mappings: EndpointIDOrigen SSFF -> clon (respeta 0/30/34/40/43)
UPDATE Config_TransformMappings SET EndpointIDOrigen = 46 WHERE InterfaceID = 16 AND EndpointIDOrigen = 9;
UPDATE Config_TransformMappings SET EndpointIDOrigen = 47 WHERE InterfaceID = 16 AND EndpointIDOrigen = 8;
UPDATE Config_TransformMappings SET EndpointIDOrigen = 48 WHERE InterfaceID = 16 AND EndpointIDOrigen = 10;
UPDATE Config_TransformMappings SET EndpointIDOrigen = 49 WHERE InterfaceID = 16 AND EndpointIDOrigen = 4;
UPDATE Config_TransformMappings SET EndpointIDOrigen = 50 WHERE InterfaceID = 16 AND EndpointIDOrigen = 11;

PRAGMA foreign_keys=ON;

-- ── 10) VERIFICACIÓN ──────────────────────────────────────────────────────────
SELECT 'IFACE'; SELECT InterfaceID||' | '||NombreInterface||' | act='||EsActivo
                 ||' | params='||IFNULL(ParametrosEjecucion,'-')
              FROM Config_Interfaces WHERE InterfaceID=16;
SELECT 'ENDPS'; SELECT EndpointID||' | '||MetodoHTTP||' | '||URL_Base||RutaEndpoint||' | act='||EsActivo
              FROM Config_Endpoints WHERE EndpointID BETWEEN 36 AND 50 ORDER BY EndpointID;
SELECT 'STEPS'; SELECT OrdenPaso||' | '||TipoPaso||' | in='||IFNULL(EndpointID_Inbound,'')
                 ||' | out='||IFNULL(EndpointID_Outbound,'')||' | rec='||IFNULL(ReconciliacionID,'')
                 ||' | act='||EsActivo||' | filtro='||IFNULL(Filtro,'')
              FROM Config_InterfaceSteps WHERE InterfaceID=16 ORDER BY OrdenPaso;
SELECT 'RECS';  SELECT ReconciliacionID||' | '||Nombre||' | der='||EndpointID_Derecha
                 ||' | ki='||CampoClave_Izquierda||' | kd='||CampoClave_Derecha||' | izq='||EndpointsIzquierda
              FROM Config_Reconciliaciones WHERE InterfaceID=16 ORDER BY ReconciliacionID;
SELECT 'MAPS';  SELECT ReconciliacionID||'/'||IFNULL(EndpointID_Destino,'*')||' | n='||COUNT(*)
              FROM Config_TransformMappings WHERE InterfaceID=16
              GROUP BY ReconciliacionID, EndpointID_Destino ORDER BY ReconciliacionID;
