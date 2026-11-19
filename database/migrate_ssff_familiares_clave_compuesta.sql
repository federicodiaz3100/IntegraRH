-- ============================================================================
-- IntegraRH · Familiares: clave compuesta firstName;lastName ↔ name;lastName
-- ----------------------------------------------------------------------------
-- Contexto: la reconciliación Familiares (ReconciliacionID=2) quedó con
-- CampoClave_Izquierda='firstName' + Normalización='upper' en la migración
-- ep31 (commit 3e99fd3). Dos hermanos homónimos (mismo firstName, distinto
-- lastName) colapsarían en un solo EntityKey y, si el snapshot derecho trae
-- ambos, la clasificación cae en C7 (ambiguo). Visma no expone el DNI en
-- GET /person/api/employees/{id}/relatives, así que la única forma robusta
-- de desambiguar con lo que tenemos es clave compuesta (nombre + apellido).
--
-- El motor (ReconcileTransform) ahora soporta CampoClave con ';' partiendo
-- el string, normalizando cada parte por separado con Normalizacion_* y
-- uniéndolas con '||' para el lookup. Con un solo campo (sin ';') el
-- comportamiento es idéntico al histórico.
--
-- Adicionalmente se registra ep35 "Visma Modificación Familia" con la
-- variante PUT descubierta empíricamente (HTTP 200 sobre Kevin id=3 en
-- sandbox tenant 3710): PUT /mediator/api/relative-mediator/employee/2196/
-- relative con body person.id + relative.id + relative.idPerson poblados.
-- La ruta es estática (id del familiar viaja en el body, no en el path),
-- así que no hace falta el work de path variables del dispatcher.
--
-- C3 queda apuntando a ep35 con EsActivo=1, pero hoy no dispara porque se
-- desactivan TODAS las comparaciones: con camposComp.Count==0 cualquier
-- match da C2 (SKIP). C3 se habilitará cuando /vlwebapi exponga el DNI del
-- lado derecho y podamos agregar 'document' como campo comparado (trámite
-- externo con Visma · fuera de alcance de esta migración).
--
-- Script idempotente (SQLite): re-ejecutable sin duplicar filas ni pisar
-- cambios hechos a mano.
-- ============================================================================

-- ----------------------------------------------------------------------------
-- 1. Config_Reconciliaciones ID=2 · clave compuesta firstName;lastName
--    Normalización 'upper' aplicada por parte (cada token se aplica sobre el
--    valor individual antes de unir con '||').
-- ----------------------------------------------------------------------------
UPDATE Config_Reconciliaciones
SET CampoClave_Izquierda  = 'firstName;lastName',
    Normalizacion_Izquierda = 'upper',
    CampoClave_Derecha    = 'name;lastName',
    Normalizacion_Derecha = 'upper'
WHERE ReconciliacionID = 2;

-- ----------------------------------------------------------------------------
-- 2. Config_ReconciliacionCampos ID=2 · desactivar todas las comparaciones
--    lastName ahora es parte de la clave (compararlo otra vez no aporta);
--    relationshipType tiene mismatch OData-id vs picklist-id documentado en
--    migrate_ssff_familiares_ep31.sql · sigue EsActivo=0.
--
--    Con camposComp.Count==0 cualquier matcheo da C2 SKIP. La consecuencia
--    operativa: Kevin y Denise pasan de C2-con-campo-comparado a C2-sin-campos
--    (mismo resultado observable: nada encolado). La razón guardada en el
--    ledger cambia de "coincide en 1 campo(s) comparado(s)" a "sin campos
--    comparados".
-- ----------------------------------------------------------------------------
UPDATE Config_ReconciliacionCampos
SET EsActivo = 0
WHERE ReconciliacionID = 2;

-- ----------------------------------------------------------------------------
-- 3. ep35 · Visma Modificación Familia (PUT descubierta empíricamente)
--    Variante ganadora: PUT /mediator/api/relative-mediator/employee/2196/
--    relative con idEmployee fijo (2196 = MAX POWERS, mismo que ep33) y el
--    id del familiar + idPerson viajando en el body. Requiere que el body
--    incluya person.id=2205, relative.id=3, relative.idPerson=2205 (hoy
--    Config_TransformMappings IF15 los emite como 0 porque son de alta).
--
--    Se registra el endpoint pero la construcción del body real para PUT
--    queda como trabajo pendiente junto con el habilitado de camposComp:
--    mientras no haya C3 disparando, ep35 nunca recibe payloads.
-- ----------------------------------------------------------------------------
INSERT INTO Config_Endpoints
  (EndpointID, SistemaOrigen, AuthID, NombreEndpoint, URL_Base, RutaEndpoint,
   MetodoHTTP, TablaStagingDestino, TipoBody, SoportaPaginacion,
   JSONPath_NodosDatos, PaginaInicial, EsActivo)
SELECT 35, 'Visma Empleados', 6, 'Visma Modificación Familia',
       'https://apim.vismalatam.com/mediator',
       '/api/relative-mediator/employee/2196/relative',
       'PUT', 'Staging_GenericData', 'JSON', 0, '$.data', 1, 1
WHERE NOT EXISTS (SELECT 1 FROM Config_Endpoints WHERE EndpointID = 35);

-- ----------------------------------------------------------------------------
-- 4. Acción C3 · ENQUEUE a ep35 · activa en la matriz pero inofensiva hoy
--    porque no hay Config_ReconciliacionCampos activos y camposComp.Count==0
--    fuerza C2. Si más adelante se habilita 'document' como comparado, C3
--    empieza a disparar y ya tiene destino.
-- ----------------------------------------------------------------------------
UPDATE Config_ReconciliacionAcciones
SET Accion             = 'ENQUEUE',
    EndpointID_Destino = 35,
    EsActivo           = 1
WHERE ReconciliacionID = 2 AND Codigo = 'C3';

-- Si el operador quiere un rollback conservador de C3 a la configuración de
-- ep31 (sin destino), basta con ejecutar manualmente:
--   UPDATE Config_ReconciliacionAcciones
--      SET Accion='ENQUEUE', EndpointID_Destino=NULL, EsActivo=0
--    WHERE ReconciliacionID=2 AND Codigo='C3';

-- ----------------------------------------------------------------------------
-- Resumen post-migración (opcional, útil al aplicar a mano)
-- ----------------------------------------------------------------------------
SELECT 'reconciliacion ID=2 clave' AS objeto,
       CampoClave_Izquierda || ' ↔ ' || CampoClave_Derecha AS valor
  FROM Config_Reconciliaciones WHERE ReconciliacionID = 2
UNION ALL
SELECT 'campos comparados ID=2 activos',
       CAST(COUNT(*) AS TEXT)
  FROM Config_ReconciliacionCampos WHERE ReconciliacionID = 2 AND EsActivo = 1
UNION ALL
SELECT 'ep35 registrado',
       NombreEndpoint || ' ' || MetodoHTTP || ' ' || URL_Base || RutaEndpoint
  FROM Config_Endpoints WHERE EndpointID = 35
UNION ALL
SELECT 'C3 accion',
       Accion || ' -> ep' || IFNULL(CAST(EndpointID_Destino AS TEXT), 'NULL')
       || ' (EsActivo=' || EsActivo || ')'
  FROM Config_ReconciliacionAcciones WHERE ReconciliacionID = 2 AND Codigo = 'C3';
