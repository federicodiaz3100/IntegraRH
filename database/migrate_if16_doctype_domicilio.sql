-- ============================================================================
-- IntegraRH · IF16 (IF_LEGAJO): tipo de documento traducido + rótulo del número
-- ----------------------------------------------------------------------------
-- Corrección de dos defectos vistos en los lotes 738/753/755:
--
-- 1) TIPO DE DOCUMENTO. El catálogo de Visma leído de su propia API (snapshot
--    ep43: $.documentType.id / .description) da 5=Pasaporte y 10=CUIL; 1=DNI
--    figura en el sondeo de migrate_legajo_interfaz.sql. IF16 no traducía nada:
--    llevaba el tipo HARDCODED (idType=5 en el alta y la modificación de
--    empleado, idDocumentType=1 en familiares, 10 en el alta de documento), así
--    que todo legajo quedaba registrado en Visma como Pasaporte. SSFF sí informa
--    el tipo en $.cardType ("DNI" / "cuil"), que ya se ingesta (ep48/ep10 ->
--    Value003; ep30 -> Value019 vía $.relNationalIdNav.cardType) y no se usaba.
--    Se cablea con 'map:DNI=1,cuil=10'.
--    El PUT de documento (ep45) NO se toca: conserva a propósito el tipo real
--    del snapshot, porque mandar otro tipo choca con TypeDocumentExistsForEntityType.
--    Consecuencia: los documentos ya grabados en Visma como Pasaporte siguen
--    igual hasta que se corrijan del lado de Visma.
--
-- 2) FORMATO DEL NÚMERO. Visma valida un patrón distinto por tipo: DNI
--    ^[1-9]\d{6,7}$ (sin separadores) y CUIL ^[23][0347]-\d{7,8}-\d$ (con
--    guiones). SSFF manda el DNI con puntos (23.445.567) y el CUIL con guiones
--    (20-07341220-0). Con 'digits' el CUIL quedaba en 20073412200 y sólo pasaba
--    porque el tipo declarado era Pasaporte (patrón laxo): al corregir el tipo
--    hay que corregir el formato. Se usa el token nuevo 'digits_dash'
--    (Normalizacion.ConservarDigitosYGuiones), que quita puntos y conserva
--    guiones. Las CLAVES de correlación siguen con 'digits' (comparar ignorando
--    guiones es exactamente lo que se busca ahí), incluido el campo
--    documentIdentifier de rec6, que es clave y cuerpo a la vez.
--
-- 3) RÓTULO DEL NÚMERO DE CALLE. SSFF PerAddressDEFLT manda la calle en
--    $.address1 y el NÚMERO en $.address2 (los 38 registros en staging tienen
--    address2 numérico). El payload a Visma ya era correcto (street /
--    streetNumber / betweenStreets=""), pero el campo estaba rotulado
--    'Entre_Calles' y la UI mostraba "streetNumber <- Entre_Calles", que se lee
--    como una asignación equivocada. Se renombra a 'Numero_calle' en ep50 y en
--    sus dos referencias. betweenStreets sigue vacío: SSFF no informa
--    entre-calles. El clon masivo ep11 (compartido con IF2/6/8/14/15) conserva
--    su rótulo: ningún transform lo referencia y renombrarlo excede este alcance.
--
-- Script idempotente (SQLite): re-ejecutable sin duplicar filas ni pisar
-- cambios hechos a mano. Las guardas finales hacen ROLLBACK si el estado
-- esperado no se alcanzó (ejecutar con sqlite3 -bail).
-- ============================================================================
.bail on
BEGIN IMMEDIATE;

CREATE TEMP TABLE IF16_Guardas (Identidad INTEGER CONSTRAINT Identidad_IF16 CHECK(Identidad=1));
INSERT OR ROLLBACK INTO IF16_Guardas SELECT COUNT(*) FROM Config_Interfaces
 WHERE InterfaceID=16 AND NombreInterface='IF_LEGAJO';
INSERT OR ROLLBACK INTO IF16_Guardas SELECT COUNT(*)=4 FROM Config_Reconciliaciones
 WHERE InterfaceID=16 AND ReconciliacionID IN (3,4,5,6);

-- ----------------------------------------------------------------------------
-- 1. Rótulo del número de calle: ep50 $.address2 = 'Numero_calle' (era 'Entre_Calles')
-- ----------------------------------------------------------------------------
UPDATE Config_FieldMappings
   SET NombreCampoDestino = 'Numero_calle'
 WHERE EndpointID=50 AND JSON_Path='$.address2' AND NombreCampoDestino='Entre_Calles';

UPDATE Config_TransformMappings
   SET NombreCampoOrigen = 'Numero_calle'
 WHERE InterfaceID=16 AND ReconciliacionID=5 AND CampoDestino='streetNumber'
   AND NombreCampoOrigen='Entre_Calles';

UPDATE Config_ReconciliacionCampos
   SET CampoIzquierda = 'Numero_calle'
 WHERE ReconciliacionID=5 AND CampoIzquierda='Entre_Calles';

-- ----------------------------------------------------------------------------
-- 2. Tipo de documento: constante -> cardType de SSFF con 'map:DNI=1,cuil=10'
--    rec3 alta (ep21, documents[].idType) y modificación (ep39, idDocumentType);
--    rec4 familiar (documents[]?documentIdentifier, origen ep30);
--    rec6 alta de documento (ep44). El PUT de rec6 (ep45) queda como está.
-- ----------------------------------------------------------------------------
UPDATE Config_TransformMappings
   SET EndpointIDOrigen=48, NombreCampoOrigen='cardType',
       ValorConstante=NULL, Transformacion='map:DNI=1,cuil=10'
 WHERE InterfaceID=16 AND ReconciliacionID=3 AND EndpointID_Destino=21
   AND CampoDestino='idType' AND RutaDestino='documents[]';

UPDATE Config_TransformMappings
   SET EndpointIDOrigen=48, NombreCampoOrigen='cardType',
       ValorConstante=NULL, Transformacion='map:DNI=1,cuil=10'
 WHERE InterfaceID=16 AND ReconciliacionID=3 AND EndpointID_Destino=39
   AND CampoDestino='idDocumentType' AND RutaDestino='documents[]';

UPDATE Config_TransformMappings
   SET EndpointIDOrigen=30, NombreCampoOrigen='cardType',
       ValorConstante=NULL, Transformacion='map:DNI=1,cuil=10'
 WHERE InterfaceID=16 AND ReconciliacionID=4 AND EndpointID_Destino IS NULL
   AND CampoDestino='idDocumentType' AND RutaDestino='documents[]?documentIdentifier';

UPDATE Config_TransformMappings
   SET EndpointIDOrigen=48, NombreCampoOrigen='cardType',
       ValorConstante=NULL, Transformacion='map:DNI=1,cuil=10'
 WHERE InterfaceID=16 AND ReconciliacionID=6 AND EndpointID_Destino=44
   AND CampoDestino='idDocumentType' AND RutaDestino IS NULL;

-- ----------------------------------------------------------------------------
-- 3. Formato del identificador en el cuerpo de salida: 'digits' -> 'digits_dash'
--    Afecta exactamente 4 filas: number del alta de empleado y documentIdentifier
--    de la modificación de empleado, del familiar y del documento.
-- ----------------------------------------------------------------------------
UPDATE Config_TransformMappings
   SET Transformacion = 'digits_dash'
 WHERE InterfaceID=16 AND ReconciliacionID IN (3,4,6) AND Transformacion='digits'
   AND CampoDestino IN ('number','documentIdentifier');

-- ----------------------------------------------------------------------------
-- 4. Guardas de estado final
-- ----------------------------------------------------------------------------
INSERT OR ROLLBACK INTO IF16_Guardas SELECT COUNT(*)>=4 FROM Config_TransformMappings
 WHERE InterfaceID=16 AND Transformacion='map:DNI=1,cuil=10' AND EsActivo=1;
INSERT OR ROLLBACK INTO IF16_Guardas SELECT COUNT(*)>=4 FROM Config_TransformMappings
 WHERE InterfaceID=16 AND Transformacion='digits_dash' AND EsActivo=1;
INSERT OR ROLLBACK INTO IF16_Guardas SELECT COUNT(*) FROM Config_TransformMappings
 WHERE InterfaceID=16 AND ReconciliacionID=5 AND CampoDestino='streetNumber'
   AND NombreCampoOrigen='Numero_calle' AND EsActivo=1;
INSERT OR ROLLBACK INTO IF16_Guardas SELECT COUNT(*)=0 FROM Config_FieldMappings
 WHERE EndpointID=50 AND NombreCampoDestino='Entre_Calles';
INSERT OR ROLLBACK INTO IF16_Guardas SELECT COUNT(*)=0 FROM Config_ReconciliacionCampos
 WHERE ReconciliacionID=5 AND CampoIzquierda='Entre_Calles';
-- El PUT de documento conserva el tipo real del snapshot: no lo tradujo el map.
INSERT OR ROLLBACK INTO IF16_Guardas SELECT COUNT(*) FROM Config_TransformMappings
 WHERE InterfaceID=16 AND ReconciliacionID=6 AND EndpointID_Destino=45
   AND CampoDestino='idDocumentType' AND EndpointIDOrigen=43
   AND NombreCampoOrigen='idDocumentType' AND Transformacion='int';

COMMIT;
