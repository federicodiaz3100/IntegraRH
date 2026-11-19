-- ============================================================================
-- Migración F2.5: map: → xlate: (documentType / maritalStatus) + seed crosswalk
-- ----------------------------------------------------------------------------
-- Idempotente y AUTOCONTENIDA (crea las tablas del crosswalk si la base viva aún
-- no las tiene, p. ej. si el Engine no arrancó desde que se agregaron al
-- bootstrapper/schema). Ejecutar con:  sqlite3.exe <db> ".read migrate_xlate_crosswalk.sql"
--
-- Principios (igual que el resto del plan):
--   * NO hardcodea ids de mapping: los mappings a migrar se identifican por su
--     CampoDestino + el prefijo 'map:' de Transformacion.
--   * NO hardcodea el tenant: el tenant DESTINO del crosswalk se deriva de los
--     pasos Reconcile de la(s) interfaz(es) que poseen esos mappings.
--   * NO hardcodea endpoints: EndpointIDDestino (catálogo p/ validación) se deriva
--     por RutaEndpoint (document-types / countries / marital-status).
--   * Los valores semilla son el conocimiento hoy contenido en los literales map:
--     (DNI/cuil → idType/idCountry; 10819/10820/'' → idMaritalStatus). Esta
--     migración lo MUEVE al crosswalk referenciado al catálogo, centralizando los
--     map: que estaban duplicados (idType/idDocumentType ×4, idCountry ×2).
--   * gender (map:M=1,F=2) NO se migra: es vocabulario estable del mediator, no un
--     id de catálogo por-tenant. Las normalizaciones (digits_dash/trim/int/...) tampoco.
--   * Origen='AUTO' (los valores provienen del catálogo ep29/ep24/ep51). INSERT OR
--     IGNORE preserva una fila MANUAL preexistente para la misma clave (override
--     gana): este script es la SEMILLA única. El flip canónico MANUAL↔AUTO —promover
--     a AUTO en acuerdo, flaggear conflicto sin pisar en desacuerdo (warning)— vive
--     en SqliteRepository.ReconciliarCrosswalkAsync (espejo de UpsertCatalogoAsync),
--     que es la API repetible/testeable; no se duplica acá en SQL.
-- ============================================================================

-- ── 0) Tablas del crosswalk (autocontenido) ──────────────────────────────────
CREATE TABLE IF NOT EXISTS Config_CatalogoDominios (
    DominioID           INTEGER PRIMARY KEY AUTOINCREMENT,
    Codigo              TEXT    NOT NULL UNIQUE,
    Nombre              TEXT    NOT NULL,
    Descripcion         TEXT    NULL
);

INSERT OR IGNORE INTO Config_CatalogoDominios (DominioID, Codigo, Nombre, Descripcion) VALUES
    (1, 'documentType',     'Tipo de documento', 'Traducción del tipo de documento de identidad (idType/idCountry).'),
    (2, 'maritalStatus',    'Estado civil',      'Traducción del estado civil al id del proveedor.'),
    (3, 'addressType',      'Tipo de dirección', 'Traducción del tipo de dirección.'),
    (4, 'relationshipType', 'Tipo de relación',  'Traducción del tipo de relación/contacto.'),
    (5, 'educationType',    'Tipo de estudio',   'Traducción del tipo de estudio/educación.'),
    (6, 'positionType',     'Tipo de puesto',    'Traducción del tipo de puesto/posición.'),
    (7, 'country',          'País',              'Traducción del país (idCountry).');

CREATE TABLE IF NOT EXISTS Config_CodigoEquivalencias (
    EquivalenciaID      INTEGER PRIMARY KEY AUTOINCREMENT,
    TenantId            TEXT    NOT NULL DEFAULT '',
    DominioID           INTEGER NOT NULL,
    CampoLogico         TEXT    NOT NULL,
    CodigoOrigen        TEXT    NOT NULL DEFAULT '',
    ValorDestino        TEXT    NOT NULL,
    EndpointIDDestino   INTEGER NULL,
    Origen              TEXT    NOT NULL DEFAULT 'MANUAL',
    EsVigente           INTEGER NOT NULL DEFAULT 1,
    ModificadoPor       TEXT    NULL,
    FechaCreacion       TEXT    NOT NULL DEFAULT (datetime('now')),
    FechaModificacion   TEXT    NOT NULL DEFAULT (datetime('now')),
    UNIQUE (TenantId, DominioID, CampoLogico, CodigoOrigen)
);
CREATE INDEX IF NOT EXISTS IX_CodigoEquivalencias_Tenant
    ON Config_CodigoEquivalencias(TenantId, DominioID, EsVigente);

-- ── 1) Seed del crosswalk (Origen=AUTO) para el/los tenant destino derivados ──
--    documentType : DNI→(idType 1, idCountry 3) · cuil→(idType 10, idCountry 3)
--    maritalStatus: 10819→8 · 10820→2 · ''→1 (default de clave vacía)
--    El campo idDocumentType (ep39/ep44) comparte el campoLogico 'idType': mismo
--    valor traducido, distinto nombre de campo en el destino (lo fija CampoDestino).
INSERT OR IGNORE INTO Config_CodigoEquivalencias
    (TenantId, DominioID, CampoLogico, CodigoOrigen, ValorDestino, EndpointIDDestino, Origen, ModificadoPor)
SELECT
    t.TenantId,
    d.DominioID,
    v.CampoLogico,
    v.CodigoOrigen,
    v.ValorDestino,
    CASE
        WHEN v.DominioCodigo = 'documentType' AND v.CampoLogico = 'idType'
            THEN (SELECT EndpointID FROM Config_Endpoints WHERE RutaEndpoint = '/api/document-types' LIMIT 1)
        WHEN v.DominioCodigo = 'documentType' AND v.CampoLogico = 'idCountry'
            THEN (SELECT EndpointID FROM Config_Endpoints WHERE RutaEndpoint = '/api/countries' LIMIT 1)
        WHEN v.DominioCodigo = 'maritalStatus'
            THEN (SELECT EndpointID FROM Config_Endpoints WHERE RutaEndpoint = '/api/marital-status' LIMIT 1)
        ELSE NULL
    END,
    'AUTO',
    'migracion-f25'
FROM
    (   -- Tenant destino: el de los pasos Reconcile de las interfaces con mappings a migrar.
        SELECT DISTINCT COALESCE(s.TenantId, '') AS TenantId
        FROM Config_InterfaceSteps s
        WHERE s.TipoPaso = 'CONSOLIDATE_TRANSFORM'
          AND s.TransformHandler = 'Reconcile'
          AND COALESCE(s.TenantId, '') <> ''
          AND s.InterfaceID IN (
                SELECT DISTINCT InterfaceID
                FROM Config_TransformMappings
                WHERE Transformacion LIKE 'map:%'
                  AND CampoDestino IN ('idType','idDocumentType','idCountry','idMaritalStatus')
          )
    ) t
    CROSS JOIN
    (   -- Valores semilla (conocimiento hoy en los literales map:).
              SELECT 'documentType'  AS DominioCodigo, 'idType'          AS CampoLogico, 'DNI'   AS CodigoOrigen, '1'  AS ValorDestino
        UNION ALL SELECT 'documentType',  'idType',          'cuil',  '10'
        UNION ALL SELECT 'documentType',  'idCountry',       'DNI',   '3'
        UNION ALL SELECT 'documentType',  'idCountry',       'cuil',  '3'
        UNION ALL SELECT 'maritalStatus', 'idMaritalStatus', '10819', '8'
        UNION ALL SELECT 'maritalStatus', 'idMaritalStatus', '10820', '2'
        UNION ALL SELECT 'maritalStatus', 'idMaritalStatus', '',      '1'
    ) v
    JOIN Config_CatalogoDominios d ON d.Codigo = v.DominioCodigo;

-- ── 2) Flip de los mappings map: → xlate: (por CampoDestino, no por id) ───────
--    idType / idDocumentType → xlate:documentType:idType   (centraliza el map:DNI=1,cuil=10)
--    idCountry               → xlate:documentType:idCountry (centraliza el map:DNI=3,cuil=3)
--    idMaritalStatus         → xlate:maritalStatus:idMaritalStatus
--    Idempotente: tras el flip, Transformacion ya no empieza con 'map:'.
UPDATE Config_TransformMappings
   SET Transformacion = 'xlate:documentType:idType'
 WHERE Transformacion LIKE 'map:%'
   AND CampoDestino IN ('idType','idDocumentType');

UPDATE Config_TransformMappings
   SET Transformacion = 'xlate:documentType:idCountry'
 WHERE Transformacion LIKE 'map:%'
   AND CampoDestino = 'idCountry';

UPDATE Config_TransformMappings
   SET Transformacion = 'xlate:maritalStatus:idMaritalStatus'
 WHERE Transformacion LIKE 'map:%'
   AND CampoDestino = 'idMaritalStatus';
