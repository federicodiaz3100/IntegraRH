-- ============================================================================
-- migrate_catalogo_endpoints.sql  (SQLite, idempotente)
--
-- Fase 2 — Catálogo persistente por (endpoint, tenant).
--   Reclasifica los endpoints de datos de referencia (catálogos Visma) para que
--   el writer rutee a Staging_Catalogo (versión única por endpoint+tenant, SIN
--   lote) en lugar de Staging_GenericData, fija su clave de negocio y migra las
--   filas ya capturadas.
--
--   1) CREATE TABLE IF NOT EXISTS Staging_Catalogo: deja el script autocontenido
--      (redundante con el bootstrapper/schema canónico, igual que
--      migrate_interface_tipos.sql hizo con Config_InterfaceTipos). Permite
--      aplicarlo con el Engine detenido, ANTES de que EnsureSchemaAsync cree la
--      tabla. Definición idéntica a src/IntegraRH.Data/Migrations/schema_sqlite.sql.
--   2) Reclasificación por RutaEndpoint: clave natural portable; NO hardcodea
--      EndpointID (autoincrement distinto en cada base).
--   3) EsClaveNegocio=1 en el campo id (Value001 = '$.id' en los 6 endpoints).
--      UpsertCatalogoAsync exige al menos una clave de negocio; sin ella lanza y
--      el catálogo no funciona.
--   4) Migra la ÚLTIMA versión por (endpoint, tenant, clave) desde
--      Staging_GenericData a Staging_Catalogo (Origen='AUTO', EsVigente=1).
--
-- Idempotencia:
--   · CREATE TABLE / INDEX IF NOT EXISTS.
--   · UPDATE ... WHERE TablaStagingDestino <> 'Staging_Catalogo'  (no-op al re-run).
--   · UPDATE ... WHERE EsClaveNegocio = 0                          (no-op al re-run).
--   · INSERT OR IGNORE respeta UNIQUE(EndpointID, TenantId, ClaveNegocio): al
--     re-run no duplica y JAMÁS pisa una fila MANUAL preexistente.
--
-- HashContenido: SQLite no tiene SHA-256 nativo, así que las filas migradas
--   quedan con HashContenido=NULL. Se autocorrige en la próxima captura AUTO:
--   UpsertCatalogoAsync ve NULL <> hash-calculado con Origen='AUTO' y hace UPDATE
--   (refresca hash + UltimoLoteID + FechaUltima). No hay pérdida de datos: los
--   valores migrados son los últimos capturados.
--
-- Endpoints reclasificados (por ruta; IDs actuales en la base alta: 24/27/28/29/32/51):
--   /api/countries, /api/address-types, /api/relationship-types,
--   /api/document-types, /api/nationalities, /api/marital-status.
--   EXCLUIDOS /api/search-engines/employees (snapshot de empleados, por lote) y
--   /api/entity-documents (snapshot destino): NO son catálogo (ver plan, Supuesto 7).
--
-- Uso:  sqlite3.exe <db> ".read database/migrate_catalogo_endpoints.sql"
-- ============================================================================

-- 1) Tabla de catálogo persistente (definición canónica, ver schema_sqlite.sql).
CREATE TABLE IF NOT EXISTS Staging_Catalogo (
    CatalogoID          INTEGER PRIMARY KEY AUTOINCREMENT,
    EndpointID          INTEGER NOT NULL,
    TenantId            TEXT    NOT NULL DEFAULT '',   -- '' = catálogo no tenant-scoped (UNIQUE no agrupa NULLs)
    ClaveNegocio        TEXT    NOT NULL,              -- de Config_FieldMappings.EsClaveNegocio
    HashContenido       TEXT    NULL,                  -- delta: SHA-256 de los valores mapeados
    Origen              TEXT    NOT NULL DEFAULT 'AUTO',  -- AUTO (captura) / MANUAL (carga por UI)
    EsVigente           INTEGER NOT NULL DEFAULT 1,    -- baja lógica; el refresh AUTO sólo retira filas AUTO
    UltimoLoteID        INTEGER NULL,                  -- último lote AUTO que tocó la fila; NULL en MANUAL
    ModificadoPor       TEXT    NULL,                  -- auditoría de la carga manual
    FechaPrimera        TEXT    NOT NULL DEFAULT (datetime('now')),
    FechaUltima         TEXT    NOT NULL DEFAULT (datetime('now')),
    Value001 TEXT NULL, Value002 TEXT NULL, Value003 TEXT NULL, Value004 TEXT NULL, Value005 TEXT NULL, Value006 TEXT NULL, Value007 TEXT NULL, Value008 TEXT NULL, Value009 TEXT NULL, Value010 TEXT NULL,
    Value011 TEXT NULL, Value012 TEXT NULL, Value013 TEXT NULL, Value014 TEXT NULL, Value015 TEXT NULL, Value016 TEXT NULL, Value017 TEXT NULL, Value018 TEXT NULL, Value019 TEXT NULL, Value020 TEXT NULL,
    Value021 TEXT NULL, Value022 TEXT NULL, Value023 TEXT NULL, Value024 TEXT NULL, Value025 TEXT NULL, Value026 TEXT NULL, Value027 TEXT NULL, Value028 TEXT NULL, Value029 TEXT NULL, Value030 TEXT NULL,
    Value031 TEXT NULL, Value032 TEXT NULL, Value033 TEXT NULL, Value034 TEXT NULL, Value035 TEXT NULL, Value036 TEXT NULL, Value037 TEXT NULL, Value038 TEXT NULL, Value039 TEXT NULL, Value040 TEXT NULL,
    Value041 TEXT NULL, Value042 TEXT NULL, Value043 TEXT NULL, Value044 TEXT NULL, Value045 TEXT NULL, Value046 TEXT NULL, Value047 TEXT NULL, Value048 TEXT NULL, Value049 TEXT NULL, Value050 TEXT NULL,
    Value051 TEXT NULL, Value052 TEXT NULL, Value053 TEXT NULL, Value054 TEXT NULL, Value055 TEXT NULL, Value056 TEXT NULL, Value057 TEXT NULL, Value058 TEXT NULL, Value059 TEXT NULL, Value060 TEXT NULL,
    Value061 TEXT NULL, Value062 TEXT NULL, Value063 TEXT NULL, Value064 TEXT NULL, Value065 TEXT NULL, Value066 TEXT NULL, Value067 TEXT NULL, Value068 TEXT NULL, Value069 TEXT NULL, Value070 TEXT NULL,
    Value071 TEXT NULL, Value072 TEXT NULL, Value073 TEXT NULL, Value074 TEXT NULL, Value075 TEXT NULL, Value076 TEXT NULL, Value077 TEXT NULL, Value078 TEXT NULL, Value079 TEXT NULL, Value080 TEXT NULL,
    Value081 TEXT NULL, Value082 TEXT NULL, Value083 TEXT NULL, Value084 TEXT NULL, Value085 TEXT NULL, Value086 TEXT NULL, Value087 TEXT NULL, Value088 TEXT NULL, Value089 TEXT NULL, Value090 TEXT NULL,
    Value091 TEXT NULL, Value092 TEXT NULL, Value093 TEXT NULL, Value094 TEXT NULL, Value095 TEXT NULL, Value096 TEXT NULL, Value097 TEXT NULL, Value098 TEXT NULL, Value099 TEXT NULL, Value100 TEXT NULL,
    Value101 TEXT NULL, Value102 TEXT NULL, Value103 TEXT NULL, Value104 TEXT NULL, Value105 TEXT NULL, Value106 TEXT NULL, Value107 TEXT NULL, Value108 TEXT NULL, Value109 TEXT NULL, Value110 TEXT NULL,
    Value111 TEXT NULL, Value112 TEXT NULL, Value113 TEXT NULL, Value114 TEXT NULL, Value115 TEXT NULL, Value116 TEXT NULL, Value117 TEXT NULL, Value118 TEXT NULL, Value119 TEXT NULL, Value120 TEXT NULL,
    Value121 TEXT NULL, Value122 TEXT NULL, Value123 TEXT NULL, Value124 TEXT NULL, Value125 TEXT NULL, Value126 TEXT NULL, Value127 TEXT NULL, Value128 TEXT NULL, Value129 TEXT NULL, Value130 TEXT NULL,
    Value131 TEXT NULL, Value132 TEXT NULL, Value133 TEXT NULL, Value134 TEXT NULL, Value135 TEXT NULL, Value136 TEXT NULL, Value137 TEXT NULL, Value138 TEXT NULL, Value139 TEXT NULL, Value140 TEXT NULL,
    Value141 TEXT NULL, Value142 TEXT NULL, Value143 TEXT NULL, Value144 TEXT NULL, Value145 TEXT NULL, Value146 TEXT NULL, Value147 TEXT NULL, Value148 TEXT NULL, Value149 TEXT NULL, Value150 TEXT NULL,
    Value151 TEXT NULL, Value152 TEXT NULL, Value153 TEXT NULL, Value154 TEXT NULL, Value155 TEXT NULL, Value156 TEXT NULL, Value157 TEXT NULL, Value158 TEXT NULL, Value159 TEXT NULL, Value160 TEXT NULL,
    Value161 TEXT NULL, Value162 TEXT NULL, Value163 TEXT NULL, Value164 TEXT NULL, Value165 TEXT NULL, Value166 TEXT NULL, Value167 TEXT NULL, Value168 TEXT NULL, Value169 TEXT NULL, Value170 TEXT NULL,
    Value171 TEXT NULL, Value172 TEXT NULL, Value173 TEXT NULL, Value174 TEXT NULL, Value175 TEXT NULL, Value176 TEXT NULL, Value177 TEXT NULL, Value178 TEXT NULL, Value179 TEXT NULL, Value180 TEXT NULL,
    Value181 TEXT NULL, Value182 TEXT NULL, Value183 TEXT NULL, Value184 TEXT NULL, Value185 TEXT NULL, Value186 TEXT NULL, Value187 TEXT NULL, Value188 TEXT NULL, Value189 TEXT NULL, Value190 TEXT NULL,
    Value191 TEXT NULL, Value192 TEXT NULL, Value193 TEXT NULL, Value194 TEXT NULL, Value195 TEXT NULL, Value196 TEXT NULL, Value197 TEXT NULL, Value198 TEXT NULL, Value199 TEXT NULL, Value200 TEXT NULL,
    UNIQUE (EndpointID, TenantId, ClaveNegocio)
);
CREATE INDEX IF NOT EXISTS IX_Catalogo_Endpoint ON Staging_Catalogo(EndpointID, TenantId, EsVigente);

-- 2) Reclasificación de los endpoints de referencia a Staging_Catalogo (por ruta).
UPDATE Config_Endpoints
   SET TablaStagingDestino = 'Staging_Catalogo'
 WHERE TablaStagingDestino <> 'Staging_Catalogo'
   AND RutaEndpoint IN (
        '/api/countries',
        '/api/address-types',
        '/api/relationship-types',
        '/api/document-types',
        '/api/nationalities',
        '/api/marital-status');

-- 3) Clave de negocio = campo id (Value001 = '$.id' en los 6 endpoints verificados).
--    Sólo se marca si aún no hay clave (no-op al re-run; no pisa un ajuste manual).
UPDATE Config_FieldMappings
   SET EsClaveNegocio = 1
 WHERE EsClaveNegocio = 0
   AND ColumnaStaging = 'Value001'
   AND EndpointID IN (
        SELECT EndpointID FROM Config_Endpoints
         WHERE RutaEndpoint IN (
            '/api/countries',
            '/api/address-types',
            '/api/relationship-types',
            '/api/document-types',
            '/api/nationalities',
            '/api/marital-status'));

-- 4) Migración de filas ya capturadas: última versión por (endpoint, tenant, clave).
--    ClaveNegocio = Value001 (el id, marcado EsClaveNegocio en el paso 3). Se toma la
--    fila con mayor LoteID (y mayor StagingID como desempate) de cada clave, que es la
--    versión más reciente capturada. INSERT OR IGNORE => idempotente y respeta MANUAL.
INSERT OR IGNORE INTO Staging_Catalogo
    (EndpointID, TenantId, ClaveNegocio, HashContenido, Origen, EsVigente, UltimoLoteID,
     ModificadoPor, FechaPrimera, FechaUltima,
     Value001, Value002, Value003, Value004, Value005, Value006, Value007, Value008, Value009, Value010,
     Value011, Value012, Value013, Value014, Value015, Value016, Value017, Value018, Value019, Value020,
     Value021, Value022, Value023, Value024, Value025, Value026, Value027, Value028, Value029, Value030,
     Value031, Value032, Value033, Value034, Value035, Value036, Value037, Value038, Value039, Value040,
     Value041, Value042, Value043, Value044, Value045, Value046, Value047, Value048, Value049, Value050,
     Value051, Value052, Value053, Value054, Value055, Value056, Value057, Value058, Value059, Value060,
     Value061, Value062, Value063, Value064, Value065, Value066, Value067, Value068, Value069, Value070,
     Value071, Value072, Value073, Value074, Value075, Value076, Value077, Value078, Value079, Value080,
     Value081, Value082, Value083, Value084, Value085, Value086, Value087, Value088, Value089, Value090,
     Value091, Value092, Value093, Value094, Value095, Value096, Value097, Value098, Value099, Value100,
     Value101, Value102, Value103, Value104, Value105, Value106, Value107, Value108, Value109, Value110,
     Value111, Value112, Value113, Value114, Value115, Value116, Value117, Value118, Value119, Value120,
     Value121, Value122, Value123, Value124, Value125, Value126, Value127, Value128, Value129, Value130,
     Value131, Value132, Value133, Value134, Value135, Value136, Value137, Value138, Value139, Value140,
     Value141, Value142, Value143, Value144, Value145, Value146, Value147, Value148, Value149, Value150,
     Value151, Value152, Value153, Value154, Value155, Value156, Value157, Value158, Value159, Value160,
     Value161, Value162, Value163, Value164, Value165, Value166, Value167, Value168, Value169, Value170,
     Value171, Value172, Value173, Value174, Value175, Value176, Value177, Value178, Value179, Value180,
     Value181, Value182, Value183, Value184, Value185, Value186, Value187, Value188, Value189, Value190,
     Value191, Value192, Value193, Value194, Value195, Value196, Value197, Value198, Value199, Value200)
SELECT s.EndpointID,
       COALESCE(s.TenantId, ''),
       s.Value001,
       NULL,                       -- HashContenido: se recalcula en la próxima captura AUTO
       'AUTO',                     -- Origen
       1,                          -- EsVigente
       s.LoteID,                   -- UltimoLoteID
       'migracion-f2',             -- ModificadoPor (provenance de la migración)
       datetime('now'),
       datetime('now'),
       s.Value001, s.Value002, s.Value003, s.Value004, s.Value005, s.Value006, s.Value007, s.Value008, s.Value009, s.Value010,
       s.Value011, s.Value012, s.Value013, s.Value014, s.Value015, s.Value016, s.Value017, s.Value018, s.Value019, s.Value020,
       s.Value021, s.Value022, s.Value023, s.Value024, s.Value025, s.Value026, s.Value027, s.Value028, s.Value029, s.Value030,
       s.Value031, s.Value032, s.Value033, s.Value034, s.Value035, s.Value036, s.Value037, s.Value038, s.Value039, s.Value040,
       s.Value041, s.Value042, s.Value043, s.Value044, s.Value045, s.Value046, s.Value047, s.Value048, s.Value049, s.Value050,
       s.Value051, s.Value052, s.Value053, s.Value054, s.Value055, s.Value056, s.Value057, s.Value058, s.Value059, s.Value060,
       s.Value061, s.Value062, s.Value063, s.Value064, s.Value065, s.Value066, s.Value067, s.Value068, s.Value069, s.Value070,
       s.Value071, s.Value072, s.Value073, s.Value074, s.Value075, s.Value076, s.Value077, s.Value078, s.Value079, s.Value080,
       s.Value081, s.Value082, s.Value083, s.Value084, s.Value085, s.Value086, s.Value087, s.Value088, s.Value089, s.Value090,
       s.Value091, s.Value092, s.Value093, s.Value094, s.Value095, s.Value096, s.Value097, s.Value098, s.Value099, s.Value100,
       s.Value101, s.Value102, s.Value103, s.Value104, s.Value105, s.Value106, s.Value107, s.Value108, s.Value109, s.Value110,
       s.Value111, s.Value112, s.Value113, s.Value114, s.Value115, s.Value116, s.Value117, s.Value118, s.Value119, s.Value120,
       s.Value121, s.Value122, s.Value123, s.Value124, s.Value125, s.Value126, s.Value127, s.Value128, s.Value129, s.Value130,
       s.Value131, s.Value132, s.Value133, s.Value134, s.Value135, s.Value136, s.Value137, s.Value138, s.Value139, s.Value140,
       s.Value141, s.Value142, s.Value143, s.Value144, s.Value145, s.Value146, s.Value147, s.Value148, s.Value149, s.Value150,
       s.Value151, s.Value152, s.Value153, s.Value154, s.Value155, s.Value156, s.Value157, s.Value158, s.Value159, s.Value160,
       s.Value161, s.Value162, s.Value163, s.Value164, s.Value165, s.Value166, s.Value167, s.Value168, s.Value169, s.Value170,
       s.Value171, s.Value172, s.Value173, s.Value174, s.Value175, s.Value176, s.Value177, s.Value178, s.Value179, s.Value180,
       s.Value181, s.Value182, s.Value183, s.Value184, s.Value185, s.Value186, s.Value187, s.Value188, s.Value189, s.Value190,
       s.Value191, s.Value192, s.Value193, s.Value194, s.Value195, s.Value196, s.Value197, s.Value198, s.Value199, s.Value200
FROM Staging_GenericData s
WHERE s.Value001 IS NOT NULL AND TRIM(s.Value001) <> ''
  AND s.EndpointID IN (
        SELECT EndpointID FROM Config_Endpoints
         WHERE RutaEndpoint IN (
            '/api/countries',
            '/api/address-types',
            '/api/relationship-types',
            '/api/document-types',
            '/api/nationalities',
            '/api/marital-status'))
  AND s.StagingID = (
        SELECT s2.StagingID
        FROM Staging_GenericData s2
        WHERE s2.EndpointID = s.EndpointID
          AND COALESCE(s2.TenantId, '') = COALESCE(s.TenantId, '')
          AND s2.Value001 = s.Value001
        ORDER BY s2.LoteID DESC, s2.StagingID DESC
        LIMIT 1);

-- Verificación (opcional):
-- SELECT EndpointID, TenantId, COUNT(*) AS Filas, SUM(EsVigente) AS Vigentes
--   FROM Staging_Catalogo GROUP BY EndpointID, TenantId ORDER BY EndpointID;
-- SELECT EndpointID, RutaEndpoint, TablaStagingDestino FROM Config_Endpoints
--   WHERE RutaEndpoint IN ('/api/countries','/api/address-types','/api/relationship-types',
--                          '/api/document-types','/api/nationalities','/api/marital-status');
