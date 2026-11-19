-- ============================================================================
-- migrate_interface_tipos.sql  (SQLite, idempotente)
--
-- Fase 1 — Clasificación de interfaces.
--   1) Semilla el diccionario Config_InterfaceTipos (redundante con el
--      bootstrapper/schema, pero deja el script autocontenido).
--   2) Clasifica las interfaces existentes por PREFIJO de nombre (sin hardcodear
--      identificadores: el motor sólo consume los flags del tipo).
--
-- Idempotencia: los INSERT son OR IGNORE (por Codigo) y los UPDATE sólo tocan
--   filas con TipoInterfaceID IS NULL, de modo que:
--     · re-ejecutar no cambia nada;
--     · una reclasificación manual posterior NO se pisa.
--
-- Requisitos: la columna Config_Interfaces.TipoInterfaceID y la tabla
--   Config_InterfaceTipos deben existir (las crea EnsureSchemaAsync al arrancar
--   el Engine nuevo, o el schema canónico en una base recién provisionada).
--
-- Uso:  sqlite3.exe <db> ".read database/migrate_interface_tipos.sql"
-- ============================================================================

-- 0) Por si la tabla no existe aún (base provista sin el schema nuevo).
CREATE TABLE IF NOT EXISTS Config_InterfaceTipos (
    TipoInterfaceID         INTEGER PRIMARY KEY AUTOINCREMENT,
    Codigo                  TEXT    NOT NULL UNIQUE,
    Nombre                  TEXT    NOT NULL,
    Descripcion             TEXT    NULL,
    SoloLectura             INTEGER NOT NULL DEFAULT 0,
    EsSistema               INTEGER NOT NULL DEFAULT 0,
    RequiereResguardoReal   INTEGER NOT NULL DEFAULT 0,
    ModoCatalogo            INTEGER NOT NULL DEFAULT 0
);

-- 1) Semilla del diccionario de tipos (idempotente por Codigo).
INSERT OR IGNORE INTO Config_InterfaceTipos
    (TipoInterfaceID, Codigo, Nombre, Descripcion, SoloLectura, EsSistema, RequiereResguardoReal, ModoCatalogo) VALUES
    (1, 'PRODUCTIVA', 'Productiva', 'Integración de cliente real que escribe en destino.', 0, 0, 1, 0),
    (2, 'TENANT',     'Tenant',     'Mantenimiento de tenants del proveedor (Visma).',     0, 1, 0, 0),
    (3, 'TEST',       'Test',       'Prueba aislada de alta/diagnóstico.',                 0, 1, 0, 0),
    (4, 'SONDA',      'Sonda',      'Sonda de sólo lectura para capturar ids/catálogos.',  1, 1, 0, 0),
    (5, 'CATALOGO',   'Catálogo',   'Captura de datos de referencia (catálogo).',          1, 0, 0, 1);

-- 2) Clasificación por prefijo de nombre. El '\' escapa el '_' (que en LIKE es
--    comodín de un carácter) para que el prefijo sea literal. Orden: específicos
--    primero; PRODUCTIVA al final como default de todo lo que quede sin clasificar.

-- TENANT — mantenimiento de tenants del proveedor (TENANTS_*).
UPDATE Config_Interfaces
   SET TipoInterfaceID = (SELECT TipoInterfaceID FROM Config_InterfaceTipos WHERE Codigo = 'TENANT')
 WHERE TipoInterfaceID IS NULL
   AND NombreInterface LIKE 'TENANTS\_%' ESCAPE '\';

-- TEST — pruebas aisladas de alta (ALTA_TEST_*).
UPDATE Config_Interfaces
   SET TipoInterfaceID = (SELECT TipoInterfaceID FROM Config_InterfaceTipos WHERE Codigo = 'TEST')
 WHERE TipoInterfaceID IS NULL
   AND NombreInterface LIKE 'ALTA\_TEST\_%' ESCAPE '\';

-- SONDA — sondas de sólo lectura para capturar ids/catálogos (ZZ_PROBE_*).
UPDATE Config_Interfaces
   SET TipoInterfaceID = (SELECT TipoInterfaceID FROM Config_InterfaceTipos WHERE Codigo = 'SONDA')
 WHERE TipoInterfaceID IS NULL
   AND NombreInterface LIKE 'ZZ\_PROBE\_%' ESCAPE '\';

-- CATALOGO — captura de datos de referencia (CATALOGO*).
UPDATE Config_Interfaces
   SET TipoInterfaceID = (SELECT TipoInterfaceID FROM Config_InterfaceTipos WHERE Codigo = 'CATALOGO')
 WHERE TipoInterfaceID IS NULL
   AND NombreInterface LIKE 'CATALOGO%';

-- PRODUCTIVA — default: integraciones de cliente reales (sin prefijo especial).
UPDATE Config_Interfaces
   SET TipoInterfaceID = (SELECT TipoInterfaceID FROM Config_InterfaceTipos WHERE Codigo = 'PRODUCTIVA')
 WHERE TipoInterfaceID IS NULL;

-- Verificación (opcional): contar interfaces por tipo.
-- SELECT t.Codigo, COUNT(*) FROM Config_Interfaces i
--   LEFT JOIN Config_InterfaceTipos t ON t.TipoInterfaceID = i.TipoInterfaceID
--  GROUP BY t.Codigo ORDER BY t.Codigo;
