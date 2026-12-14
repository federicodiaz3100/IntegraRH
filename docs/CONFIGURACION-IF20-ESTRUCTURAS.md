# Configuración de IF20 → Estructuras (Visma)

## Resumen Ejecutivo

A partir de **Fase 3**, la configuración de **IF_ESTRUCTURAS** (Interface 20) se mantiene en la **base de datos seeded**, no en interfaz de usuario.

### ¿Por qué?

- La interfaz es **específica de Visma**, contraria a la filosofía de herramienta agnóstica (origen/destino).
- En **Fase 2** (futuro multi-destino), la UI se generalizará con parámetro "SistemaDestino".
- Mientras tanto, la configuración está **protegida en BD seed**, segura y auditada.

---

## Dónde está la configuración

### **Tablas de configuración**

```
Config_EstructurasEndpoints      ← Mapeo de roles (EMPLEADO, HISTORIAL) a EndpointID
Config_EstructurasOperacion      ← Motivos/razones de operaciones (ALTA, MODIFICACION)
Config_EstructurasDominio        ← Dominios de traducción y tipos de estructura
```

### **Scripts SQL**

| Script | Propósito | Cuándo correr |
|--------|-----------|---------------|
| `migrate_estructuras_visma.sql` | Crear tablas + endpoints + transforms + reconciliación | **Al instalar BD desde cero** |
| `seed_estructuras_config.sql` | Seedear config específica por tenant | **Después de migrate_estructuras_visma** |

### **Ubicación en repositorio**

```
c:\Proyectos\IntegraRH\database\
  ├─ migrate_estructuras_visma.sql     (infraestructura completa IF20)
  └─ seed_estructuras_config.sql       (configuración inicial por tenant)
```

---

## Contenido de la configuración

### **1. Endpoints de roles** (Config_EstructurasEndpoints)

Define dónde lee IF20 los datos de estructura en SSFF.

```sql
INSERT INTO Config_EstructurasEndpoints (TenantId, Rol, EndpointID)
VALUES ('TENANT-VISMA', 'EMPLEADO', 15);     -- EndpointID 15 = "SSFF EmpJob vigente"
       ('TENANT-VISMA', 'HISTORIAL', 24);    -- EndpointID 24 = "Visma historial"
```

**Significado:**
- `Rol='EMPLEADO'`: Dónde leer la estructura **actual** del empleado (SSFF EmpJob)
- `Rol='HISTORIAL'`: Dónde leer el **historial** de estructuras previas (Visma API)

---

### **2. Operaciones y motivos** (Config_EstructurasOperacion)

Define códigos de razón que Visma requiere para justificar cambios.

```sql
INSERT INTO Config_EstructurasOperacion (TenantId, Operacion, IdReasonType, Reason, FechaFinAbierta)
VALUES ('TENANT-VISMA', 'ALTA', 1, 'New hire or new assignment', '9999-12-31');
       ('TENANT-VISMA', 'MODIFICACION', 2, 'Position or structure change', '9999-12-31');
```

**Significado:**
- `Operacion='ALTA'`: Motivo para **crear** una estructura (C1)
- `Operacion='MODIFICACION'`: Motivo para **modificar** una estructura (C3)
- `IdReasonType`: ID del tipo de razón en Visma (1, 2, etc.)
- `FechaFinAbierta`: Fecha centinela para marcar vigencia (abierta = 9999-12-31)

---

### **3. Dominios de traducción** (Config_EstructurasDominio)

Mapea conceptos lógicos a tipos de estructura en Visma.

```sql
INSERT INTO Config_EstructurasDominio 
  (TenantId, Rol, Codigo, DominioID, IdTypeStructure, EndpointIDOrigen, CampoOrigen, EsActivo)
VALUES
  ('TENANT-VISMA', 'DOMINIO', 'Rol', 5, 1, 15, 'idRole', 1),
  ('TENANT-VISMA', 'DOMINIO', 'Puesto', 6, 2, 15, 'idPosition', 1),
  ('TENANT-VISMA', 'DOMINIO', 'CentroCosto', 7, 3, 15, 'idCostCenter', 1),
  ('TENANT-VISMA', 'DOMINIO', 'UnidadOrganica', 8, 4, 15, 'idOrgUnit', 1),
  ('TENANT-VISMA', 'PENDIENTE', 'AreaPersonal', 9, 5, 15, 'idAreaPersonal', 1),
  ('TENANT-VISMA', 'FECHA_INICIO', 'FechaInicio', NULL, NULL, 15, 'startDate', 1),
  ('TENANT-VISMA', 'FECHA_FIN', 'FechaFin', NULL, NULL, 15, 'endDate', 1);
```

**Columnas:**
- `Rol`: Categoría
  - `'DOMINIO'`: Se traduce y se sincroniza a Visma
  - `'PENDIENTE'`: Solo lectura, no se sincroniza
  - `'FECHA_INICIO'`: Campo de fecha de inicio
  - `'FECHA_FIN'`: Campo de fecha de fin
- `Codigo`: Nombre lógico (ej. "Rol", "Puesto")
- `DominioID`: FK a `Config_CatalogoDominios` (para resolver crosswalk)
- `IdTypeStructure`: Tipo de estructura en Visma (1=Rol, 2=Puesto, 3=CentroCosto, 4=UnidadOrganica, etc.)
- `EndpointIDOrigen`: EndpointID de SSFF donde leer el valor
- `CampoOrigen`: Campo en JSON de SSFF (ej. "idRole", "idPosition")

---

## Flujo de ejecución

### **Instalación inicial (BD from scratch)**

```bash
sqlite3.exe <base> ".read database/schema_sqlite.sql"               # Crear todas las tablas
sqlite3.exe <base> ".read database/migrate_estructuras_visma.sql"   # Crear IF20 infraestructura
sqlite3.exe <base> ".read database/seed_estructuras_config.sql"     # Seedear config inicial
sqlite3.exe <base> ".read database/seed_data.sql"                   # Otros seeds (opcionales)
```

### **Al ejecutar IF20**

```
Motor (EstructurasVismaTransform):
  1. Lee Config_EstructurasEndpoints("TENANT-VISMA")
     → EndpointID 15 (SSFF EmpJob) + 24 (Visma historial)
  
  2. Lee Config_EstructurasDominio("TENANT-VISMA")
     → Dominios activos (Rol, Puesto, CentroCosto, UnidadOrganica)
  
  3. Lee Config_CodigoEquivalencias (crosswalk genérico)
     → Traduce códigos SSFF → Visma por dominio
  
  4. Lee Config_EstructurasOperacion("TENANT-VISMA")
     → Motivos ALTA (ReasonType=1), MODIFICACION (ReasonType=2)
  
  5. Clasifica acciones (C1=CREATE, C3=UPDATE, C2=SKIP, C4=BLOCKED)
  
  6. Encola a Visma con motivos incluidos
```

---

## ¿Cómo modificar la configuración?

### **Escenario 1: Cambiar un EndpointID**

Edita directamente en BD:

```sql
UPDATE Config_EstructurasEndpoints
SET EndpointID = 25  -- Nuevo EndpointID
WHERE TenantId = 'TENANT-VISMA' AND Rol = 'EMPLEADO';
```

**Efecto**: Próxima ejecución de IF20 leerá datos de EndpointID 25.

### **Escenario 2: Agregar un nuevo dominio**

Inserta fila en `Config_EstructurasDominio`:

```sql
INSERT INTO Config_EstructurasDominio 
  (TenantId, Rol, Codigo, DominioID, IdTypeStructure, EndpointIDOrigen, CampoOrigen, EsActivo)
VALUES ('TENANT-VISMA', 'DOMINIO', 'Departamento', 10, 6, 15, 'idDepartment', 1);
```

**Requisitos:**
- `DominioID` 10 debe existir en `Config_CatalogoDominios`
- `IdTypeStructure` 6 debe existir en Visma
- `CampoOrigen` ("idDepartment") debe existir en JSON de SSFF EmpJob

**Efecto**: Próxima ejecución sincronizará el nuevo dominio a Visma.

### **Escenario 3: Desactivar un dominio sin borrar**

Baja lógica:

```sql
UPDATE Config_EstructurasDominio
SET EsActivo = 0
WHERE TenantId = 'TENANT-VISMA' AND Codigo = 'Puesto';
```

**Efecto**: IF20 ignora estructuras de tipo "Puesto" en próximas ejecuciones.

---

## ¿Cómo agregar nuevo tenant?

Clona la configuración de TENANT-VISMA y adapta:

```sql
-- 1. Endpoints de roles
INSERT INTO Config_EstructurasEndpoints (TenantId, Rol, EndpointID)
SELECT 'TENANT-NUEVO' AS TenantId, Rol, EndpointID
FROM Config_EstructurasEndpoints WHERE TenantId = 'TENANT-VISMA';

-- 2. Operaciones
INSERT INTO Config_EstructurasOperacion (TenantId, Operacion, IdReasonType, Reason, FechaFinAbierta)
SELECT 'TENANT-NUEVO' AS TenantId, Operacion, IdReasonType, Reason, FechaFinAbierta
FROM Config_EstructurasOperacion WHERE TenantId = 'TENANT-VISMA';

-- 3. Dominios
INSERT INTO Config_EstructurasDominio (TenantId, Rol, Codigo, DominioID, IdTypeStructure, EndpointIDOrigen, CampoOrigen, EsActivo)
SELECT 'TENANT-NUEVO' AS TenantId, Rol, Codigo, DominioID, IdTypeStructure, EndpointIDOrigen, CampoOrigen, EsActivo
FROM Config_EstructurasDominio WHERE TenantId = 'TENANT-VISMA';

-- Luego, ajusta los EndpointID si es necesario:
UPDATE Config_EstructurasEndpoints
SET EndpointID = <nuevo-id>  -- EndpointID para este tenant
WHERE TenantId = 'TENANT-NUEVO' AND Rol = 'EMPLEADO';
```

---

## Próxima fase: UI genérica (Fase 2)

Cuando llegue **Geovictoria** o **Rendel** como destino real:

1. **Generalizar tablas**: Agregar columna `SistemaDestino` a todas las tablas de estructuras
2. **Refactorizar motor**: `EstructurasGenericTransform` base + heredar
3. **Crear UI genérica**: 3 páginas con dropdown "Sistema destino"
4. **Reutilizar**: Misma UI para Visma, Geovictoria, Rendel

Hasta entonces, **esta configuración en BD es suficiente**.

---

## Referencia rápida: Tablas

### **Config_EstructurasEndpoints**

```
PK: (TenantId, Rol)
Rol ∈ {'EMPLEADO', 'HISTORIAL'}
EndpointID → Config_Endpoints.EndpointID
```

### **Config_EstructurasOperacion**

```
PK: (TenantId, Operacion)
Operacion ∈ {'ALTA', 'MODIFICACION'}
IdReasonType: ID del motivo en Visma
FechaFinAbierta: fecha centinela (ej. '9999-12-31' = abierta)
```

### **Config_EstructurasDominio**

```
PK: EstructuraID (AUTOINCREMENT)
UNIQUE: (TenantId, Codigo)
Rol ∈ {'DOMINIO', 'PENDIENTE', 'FECHA_INICIO', 'FECHA_FIN'}
DominioID → Config_CatalogoDominios.DominioID (para crosswalk)
IdTypeStructure: tipo de estructura en Visma
```

---

## Contacto / Soporte

Si necesitas:
- **Agregar un nuevo dominio**: Edita `Config_EstructurasDominio`
- **Cambiar motivos**: Edita `Config_EstructurasOperacion`
- **Debuggear traducción**: Usa `Catálogos.razor` Tab 1 (Crosswalk)
- **Probar con datos**: Usa `Catálogos.razor` Tab 3 (Simulación)

**Documentación de Catálogos**: Ver `docs/CATÁLOGOS-Y-TRADUCCIÓN.md`
