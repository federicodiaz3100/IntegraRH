-- ============================================================================
-- IntegraRH · Familiares: ep31 field mappings + Config_ReconciliacionCampos
-- ----------------------------------------------------------------------------
-- Contexto: el paso "Inbound · Visma Consulta Familiares (idEmployee 2196)"
-- quedaba en ERROR ("No hay field mappings activos para EndpointID=31")
-- porque ep31 nunca tuvo proyecciones. Sin derecha poblada, la reconciliación
-- Familiares (ReconciliacionID=2) clasificaba 100% C6 en el demo.
--
-- La respuesta real de GET /api/employees/{idEmployee}/relatives NO expone
-- el DNI del familiar; cada item trae:
--   { id, active, familyDependent,
--     relationshipType: { id, description },
--     physicalPerson: { id, name, secondName, lastName, secondLastName, age } }
-- Por eso la correlación izquierda/deriva pasa de nationalId/document a
-- firstName/name (normalización upper, trim+mayúsculas).
--
-- Script idempotente (SQLite): re-ejecutable en cualquier entorno sin duplicar
-- filas ni pisar cambios hechos a mano.
-- ============================================================================

-- ----------------------------------------------------------------------------
-- 1. Config_FieldMappings para ep31 · Visma relatives GET
--    JSONPath_NodosDatos='$' porque la respuesta es un array raíz. Cada JSON_Path
--    es relativo a un item del array (patrón idéntico a ep30 con '$.d.results').
-- ----------------------------------------------------------------------------
INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo, EsClaveNegocio)
SELECT 31, '$.id',                            'Value001', 'INTEGER', 'id',                  1, 0
WHERE NOT EXISTS (SELECT 1 FROM Config_FieldMappings WHERE EndpointID = 31 AND JSON_Path = '$.id');

INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo, EsClaveNegocio)
SELECT 31, '$.active',                        'Value002', 'BOOLEAN', 'active',              1, 0
WHERE NOT EXISTS (SELECT 1 FROM Config_FieldMappings WHERE EndpointID = 31 AND JSON_Path = '$.active');

INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo, EsClaveNegocio)
SELECT 31, '$.familyDependent',               'Value003', 'BOOLEAN', 'familyDependent',     1, 0
WHERE NOT EXISTS (SELECT 1 FROM Config_FieldMappings WHERE EndpointID = 31 AND JSON_Path = '$.familyDependent');

INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo, EsClaveNegocio)
SELECT 31, '$.relationshipType.id',           'Value004', 'INTEGER', 'idRelationshipType',  1, 0
WHERE NOT EXISTS (SELECT 1 FROM Config_FieldMappings WHERE EndpointID = 31 AND JSON_Path = '$.relationshipType.id');

INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo, EsClaveNegocio)
SELECT 31, '$.relationshipType.description',  'Value005', 'TEXT',    'relationshipType',    1, 0
WHERE NOT EXISTS (SELECT 1 FROM Config_FieldMappings WHERE EndpointID = 31 AND JSON_Path = '$.relationshipType.description');

INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo, EsClaveNegocio)
SELECT 31, '$.physicalPerson.id',             'Value006', 'INTEGER', 'idPhysicalPerson',    1, 0
WHERE NOT EXISTS (SELECT 1 FROM Config_FieldMappings WHERE EndpointID = 31 AND JSON_Path = '$.physicalPerson.id');

-- nombre (firstName Visma) es la nueva CampoClave_Derecha
INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo, EsClaveNegocio)
SELECT 31, '$.physicalPerson.name',           'Value007', 'TEXT',    'name',                1, 1
WHERE NOT EXISTS (SELECT 1 FROM Config_FieldMappings WHERE EndpointID = 31 AND JSON_Path = '$.physicalPerson.name');

INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo, EsClaveNegocio)
SELECT 31, '$.physicalPerson.secondName',     'Value008', 'TEXT',    'secondName',          1, 0
WHERE NOT EXISTS (SELECT 1 FROM Config_FieldMappings WHERE EndpointID = 31 AND JSON_Path = '$.physicalPerson.secondName');

INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo, EsClaveNegocio)
SELECT 31, '$.physicalPerson.lastName',       'Value009', 'TEXT',    'lastName',            1, 0
WHERE NOT EXISTS (SELECT 1 FROM Config_FieldMappings WHERE EndpointID = 31 AND JSON_Path = '$.physicalPerson.lastName');

INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo, EsClaveNegocio)
SELECT 31, '$.physicalPerson.secondLastName', 'Value010', 'TEXT',    'secondLastName',      1, 0
WHERE NOT EXISTS (SELECT 1 FROM Config_FieldMappings WHERE EndpointID = 31 AND JSON_Path = '$.physicalPerson.secondLastName');

INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo, EsClaveNegocio)
SELECT 31, '$.physicalPerson.age',            'Value011', 'INTEGER', 'age',                 1, 0
WHERE NOT EXISTS (SELECT 1 FROM Config_FieldMappings WHERE EndpointID = 31 AND JSON_Path = '$.physicalPerson.age');

-- ----------------------------------------------------------------------------
-- 2. Config_Reconciliaciones ID=2 · Familiares
--    CampoClave pasa a firstName ↔ name (normalización upper en ambos lados).
--    Se nullifica la preferencia isPrimary: se usaba para desempatar DNI vs CUIL
--    en nationalId; con firstName cada hijo es una fila distinta y no hay
--    ambigüedad que resolver.
-- ----------------------------------------------------------------------------
UPDATE Config_Reconciliaciones
SET CampoClave_Izquierda      = 'firstName',
    Normalizacion_Izquierda   = 'upper',
    CampoClave_Derecha        = 'name',
    Normalizacion_Derecha     = 'upper',
    CampoPreferencia_Izquierda = NULL,
    ValorPreferencia_Izquierda = NULL
WHERE ReconciliacionID = 2;

-- ----------------------------------------------------------------------------
-- 3. Config_ReconciliacionCampos ID=2 · campos que se comparan
--    Cada fila (CampoIzquierda ↔ CampoDerecha) que difiera clasifica C3.
--    lastName: siempre comparable (ambos lados lo exponen como string).
--    relationshipType ↔ idRelationshipType: en SSFF el JSON del nav-prop
--      relationshipType (sin externalCode accesible en la respuesta actual)
--      aterriza en staging como el id OData interno del registro de vínculo
--      (p. ej. '11601'), mientras que Visma expone el id del picklist (2 para
--      HIJO/A). Compara ordinal de string nunca coincide → dispararía C3 en
--      cada corrida sobre todos los hijos. Se deja la fila sembrada pero con
--      EsActivo=0 para que quede documentada; se habilita cuando se agregue
--      el $expand=relationshipTypeNav en la Ruta de ep30 y un mapping plano
--      $.relationshipTypeNav.externalCode como NombreCampoDestino
--      'relationshipType'.
-- ----------------------------------------------------------------------------
INSERT INTO Config_ReconciliacionCampos (ReconciliacionID, CampoIzquierda, CampoDerecha, EsActivo)
SELECT 2, 'lastName', 'lastName', 1
WHERE NOT EXISTS (SELECT 1 FROM Config_ReconciliacionCampos
                  WHERE ReconciliacionID = 2 AND CampoIzquierda = 'lastName');

INSERT INTO Config_ReconciliacionCampos (ReconciliacionID, CampoIzquierda, CampoDerecha, EsActivo)
SELECT 2, 'relationshipType', 'idRelationshipType', 0
WHERE NOT EXISTS (SELECT 1 FROM Config_ReconciliacionCampos
                  WHERE ReconciliacionID = 2 AND CampoIzquierda = 'relationshipType');

UPDATE Config_ReconciliacionCampos SET EsActivo = 0
 WHERE ReconciliacionID = 2 AND CampoIzquierda = 'relationshipType';

-- ----------------------------------------------------------------------------
-- 4. Acción C3 · sigue deshabilitada (no hay endpoint PUT de relatives aún)
--    La clasificación C3 ocurre igual y se registra en el ledger con
--    Accion=OMITIDA, Motivo='sin acción configurada para C3'. No se encola nada.
-- ----------------------------------------------------------------------------
UPDATE Config_ReconciliacionAcciones
SET EsActivo = 0, EndpointID_Destino = NULL
WHERE ReconciliacionID = 2 AND Codigo = 'C3';

-- ----------------------------------------------------------------------------
-- Resumen post-migración (opcional, útil al aplicar a mano)
-- ----------------------------------------------------------------------------
SELECT 'ep31 field mappings' AS objeto, COUNT(*) AS total
  FROM Config_FieldMappings WHERE EndpointID = 31 AND EsActivo = 1
UNION ALL
SELECT 'campos comparados ID=2', COUNT(*)
  FROM Config_ReconciliacionCampos WHERE ReconciliacionID = 2 AND EsActivo = 1
UNION ALL
SELECT 'reconciliacion ID=2', COUNT(*)
  FROM Config_Reconciliaciones WHERE ReconciliacionID = 2;
