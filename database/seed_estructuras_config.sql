-- =====================================================================
-- SEED: Configuración de IF_ESTRUCTURAS (SSFF -> Visma)
-- 
-- Tablas de configuración específica de IF20:
-- - Config_EstructurasEndpoints: mapeo de roles a endpoints
-- - Config_EstructurasOperacion: motivos de operación (ALTA, MODIFICACION)
-- - Config_EstructurasDominio: mapeo de dominios a tipos de Visma
--
-- Idempotente: puede ejecutarse múltiples veces sin efectos secundarios.
-- Estas tablas se heredan/seedean de migrate_estructuras_visma.sql;
-- este script completa la configuración por tenant.
--
-- Ejecucion: sqlite3.exe <base> ".read database/seed_estructuras_config.sql"
-- =====================================================================

BEGIN IMMEDIATE;

-- =====================================================================
-- CONFIGURACIÓN POR TENANT: TENANT-VISMA
-- (Adaptable a otros tenants si existe configuración IF20 paralela)
-- =====================================================================

-- 1. Endpoints de roles (mapeo de dónde leer datos en SSFF)
-- ────────────────────────────────────────────────────────
INSERT OR IGNORE INTO Config_EstructurasEndpoints (TenantId, Rol, EndpointID)
VALUES ('TENANT-VISMA', 'EMPLEADO', 15);  -- EndpointID 15 = "SSFF EmpJob vigente por userId"

INSERT OR IGNORE INTO Config_EstructurasEndpoints (TenantId, Rol, EndpointID)
VALUES ('TENANT-VISMA', 'HISTORIAL', 24);  -- EndpointID 24 = "Visma historial de estructuras" (IF_ESTRUCTURAS)

-- 2. Operaciones y motivos (razones que Visma requiere para justificar cambios)
-- ────────────────────────────────────────────────────────────────────────────
INSERT OR IGNORE INTO Config_EstructurasOperacion (TenantId, Operacion, IdReasonType, Reason, FechaFinAbierta)
VALUES ('TENANT-VISMA', 'ALTA', 1, 'New hire or new assignment', '9999-12-31');

INSERT OR IGNORE INTO Config_EstructurasOperacion (TenantId, Operacion, IdReasonType, Reason, FechaFinAbierta)
VALUES ('TENANT-VISMA', 'MODIFICACION', 2, 'Position or structure change', '9999-12-31');

-- 3. Dominios: mapeo entre conceptos lógicos y tipos de estructura de Visma
-- ───────────────────────────────────────────────────────────────────────
-- Rol='DOMINIO': dominios que se traducen y se sincronizan a Visma
-- Rol='PENDIENTE': campos informativos (no se traducen, solo lectura)
-- Rol='FECHA_INICIO': campo de fecha de inicio
-- Rol='FECHA_FIN': campo de fecha de fin

-- Dominio: Puesto (tipo de estructura 2 en Visma)
-- En Config_CatalogoDominios: Codigo='puesto' (DominioID=11)
INSERT OR IGNORE INTO Config_EstructurasDominio (TenantId, Rol, Codigo, DominioID, IdTypeStructure, EndpointIDOrigen, CampoOrigen, EsActivo)
SELECT 'TENANT-VISMA', 'DOMINIO', 'puesto', d.DominioID, 2, 15, 'idPosition', 1
FROM Config_CatalogoDominios d WHERE d.Codigo = 'puesto' LIMIT 1;

-- Dominio: Centro de Costo (tipo de estructura 3 en Visma)
-- En Config_CatalogoDominios: Codigo='centroCosto' (DominioID=16)
INSERT OR IGNORE INTO Config_EstructurasDominio (TenantId, Rol, Codigo, DominioID, IdTypeStructure, EndpointIDOrigen, CampoOrigen, EsActivo)
SELECT 'TENANT-VISMA', 'DOMINIO', 'centroCosto', d.DominioID, 3, 15, 'idCostCenter', 1
FROM Config_CatalogoDominios d WHERE d.Codigo = 'centroCosto' LIMIT 1;

-- Dominio: Área (tipo de estructura 5 en Visma) - disponible en SSFF como 'area'
-- En Config_CatalogoDominios: Codigo='area' (DominioID=15)
INSERT OR IGNORE INTO Config_EstructurasDominio (TenantId, Rol, Codigo, DominioID, IdTypeStructure, EndpointIDOrigen, CampoOrigen, EsActivo)
SELECT 'TENANT-VISMA', 'DOMINIO', 'area', d.DominioID, 5, 15, 'idArea', 1
FROM Config_CatalogoDominios d WHERE d.Codigo = 'area' LIMIT 1;

-- Dominio: Empresa (tipo de estructura 10 en Visma) - estructura de nivel top
-- En Config_CatalogoDominios: Codigo='empresa' (DominioID=9)
INSERT OR IGNORE INTO Config_EstructurasDominio (TenantId, Rol, Codigo, DominioID, IdTypeStructure, EndpointIDOrigen, CampoOrigen, EsActivo)
SELECT 'TENANT-VISMA', 'DOMINIO', 'empresa', d.DominioID, 10, 15, 'idEmpresa', 1
FROM Config_CatalogoDominios d WHERE d.Codigo = 'empresa' LIMIT 1;

-- Dominio: Sucursal (tipo de estructura 1 en Visma) - ubicación geográfica
-- En Config_CatalogoDominios: Codigo='sucursal' (DominioID=10)
INSERT OR IGNORE INTO Config_EstructurasDominio (TenantId, Rol, Codigo, DominioID, IdTypeStructure, EndpointIDOrigen, CampoOrigen, EsActivo)
SELECT 'TENANT-VISMA', 'DOMINIO', 'sucursal', d.DominioID, 1, 15, 'idSucursal', 1
FROM Config_CatalogoDominios d WHERE d.Codigo = 'sucursal' LIMIT 1;

-- Fecha de inicio
INSERT OR IGNORE INTO Config_EstructurasDominio (TenantId, Rol, Codigo, DominioID, IdTypeStructure, EndpointIDOrigen, CampoOrigen, EsActivo)
VALUES ('TENANT-VISMA', 'FECHA_INICIO', 'FechaInicio', NULL, NULL, 15, 'startDate', 1);

-- Fecha de fin
INSERT OR IGNORE INTO Config_EstructurasDominio (TenantId, Rol, Codigo, DominioID, IdTypeStructure, EndpointIDOrigen, CampoOrigen, EsActivo)
VALUES ('TENANT-VISMA', 'FECHA_FIN', 'FechaFin', NULL, NULL, 15, 'endDate', 1);

COMMIT;

-- =====================================================================
-- Verificacion: listar lo que se acaba de seedear
-- =====================================================================
.print "✓ Configuración seeded para IF_ESTRUCTURAS (TENANT-VISMA)"
.print ""
.print "Endpoints de roles:"
SELECT '  TenantId=' || TenantId || ', Rol=' || Rol || ', EndpointID=' || EndpointID FROM Config_EstructurasEndpoints WHERE TenantId = 'TENANT-VISMA';
.print ""
.print "Operaciones y motivos:"
SELECT '  ' || TenantId || ' / ' || Operacion || ' (ReasonType=' || IdReasonType || ', ' || Reason || ')' FROM Config_EstructurasOperacion WHERE TenantId = 'TENANT-VISMA';
.print ""
.print "Dominios (traducción):"
SELECT '  ' || Rol || ' / ' || Codigo || ' (IdTypeStructure=' || IdTypeStructure || ', DominioID=' || DominioID || ', Campo=' || CampoOrigen || ')' FROM Config_EstructurasDominio WHERE TenantId = 'TENANT-VISMA' ORDER BY IdTypeStructure DESC, Rol;
.print ""
