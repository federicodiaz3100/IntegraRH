# Guía Completa: Transforms y Reconciliación en IntegraRH

## 1. ¿Qué es un Transform?

Un **Transform** es el paso donde IntegraRH convierte datos brutos del staging (tabla provisional) en un **JSON estructurado** que se entrega a la API destino.

**Flujo básico:**
```
API de Origen → Extracción a Staging → Transform → JSON → Entrega a Destino
```

Ejemplo: Si una API de RRHH devuelve empleados en formato plano:
```json
{
  "id": "123",
  "nombre": "Juan",
  "apellido": "Pérez",
  "fecha_contratacion": "2020-01-15"
}
```

El **Transform** lo convierte en:
```json
{
  "personId": "123",
  "datos_personales": {
    "nombre": "Juan",
    "apellido": "Pérez"
  },
  "fechaContratacion": "2020-01-15T00:00:00"
}
```

---

## 2. Componentes de un Transform

### 2.1 Config_TransformMappings (La tabla de reglas)

Cada fila define **un campo del JSON de salida**. Columnas clave:

| Columna | Significado | Ejemplo |
|---------|------------|---------|
| `CampoDestino` | Nombre del campo en el JSON final | `personId` |
| `EndpointIDOrigen` | Desde qué API viene el valor | `21` (SuccessFactors employees) |
| `NombreCampoOrigen` | Nombre del campo en staging | `Value001` |
| `RutaDestino` | Anidación (puntos = niveles) | `datos_personales.nombre` |
| `EsClaveConsolidacion` | ¿Es el ID para agrupar registros? | ✓ Sí |
| `Transformacion` | Operación al escribir | `sfdate_mdyyyy_iso`, `upper`, `trim` |
| `ValorConstante` | Valor fijo (ignora origen) | `"EMPLEADO"` |
| `TratamientoVacio` | Qué hacer si falta valor | `OMITIR`, `NULL`, `BLOQUEAR` |
| `ExigirEquivalencia` | Validar contra catálogo | ✓ Sí |
| `EndpointID_Destino` | Versión específica del endpoint | `21` ALTA, `39` UPDATE |

---

### 2.2 Transformaciones disponibles

| Transformación | Efecto | Ejemplo |
|---|---|---|
| *(vacío)* | Texto tal cual | `"Juan"` → `"Juan"` |
| `bool` | Convierte a booleano JSON | `"1"` → `true` |
| `int` | Número entero JSON | `"123"` → `123` |
| `number` | Número decimal JSON | `"123.45"` → `123.45` |
| `json` | Inserta un sub-objeto | `'{"nivel":"A"}'` → `{"nivel":"A"}` |
| `trim` | Elimina espacios | `" Juan "` → `"Juan"` |
| `upper` | Mayúsculas | `"juan"` → `"JUAN"` |
| `digits` | Solo dígitos | `"23.445.567"` → `"23445567"` |
| `digits_dash` | Dígitos conservando guiones | `"20-07341220-0"` → `"20-07341220-0"` |
| `sfdate_mdyyyy_iso` | Fecha SuccessFactors a ISO | `"/Date(1230768000000)/"` → `"2009-01-01T00:00:00"` |
| `map:CLAVE=VAL` | Traducción local | `map:DNI=1,CUIL=10` → `"1"` si es DNI |
| `xlate:DOMINIO:campo` | Traducción desde catálogo | `xlate:documentType:idType` → consulta crosswalk por tenant |

---

## 3. Consolidación (Agrupamiento)

### 3.1 ¿Qué es la clave de consolidación?

Si una interfaz lee desde **dos APIs diferentes**, IntegraRH agrupa los registros por **clave de consolidación**.

**Ejemplo:** Interface 20 lee legajos desde dos endpoints:
- Endpoint 16: datos personales (ID: "123", Nombre: "Juan")
- Endpoint 53: datos laborales (ID: "123", Cargo: "Gerente")

La **clave de consolidación** es el campo común (aquí: ID).

Result: **Un solo JSON** con todo fusionado:
```json
{
  "id": "123",
  "nombre": "Juan",
  "cargo": "Gerente"
}
```

### 3.2 Regla de consolidación

- **Al menos un mapping debe marcarse como `EsClaveConsolidacion = true`**
- El nombre del campo clave debe ser **idéntico en todos los endpoints**
- Si los orígenes usan nombres diferentes (ej. `personID` vs `employeeID`), deben mapearse al mismo `NombreCampoOrigen` en staging

---

## 4. Rutas Destino (Anidación)

Controla la estructura JSON del output.

| Ruta Destino | Resultado | Notas |
|---|---|---|
| *(vacío)* | Raíz del JSON | `{"personId": "123"}` |
| `datos` | Dentro de objeto | `{"datos": {"personId": "123"}}` |
| `datos.personal` | Anidación múltiple | `{"datos": {"personal": {"personId": "123"}}}` |
| `contactos[]` | Array | `{"contactos": [{"email": "..."}]}` |
| `datos.direcciones[]` | Array dentro de objeto | `{"datos": {"direcciones": [...]}}` |

---

## 5. Filtros por Paso

Después de consolidar, puedes **filtrar** qué entidades se envían.

**Configuración:** `Config_InterfaceSteps.Filtro`

**Sintaxis:** `campo op valor; campo op valor`

| Operador | Significado | Ejemplo |
|---|---|---|
| `=` | Exacto | `estado = ACTIVO` |
| `!=` | Diferente | `estado != INACTIVO` |
| `~=` | Contiene (case-insensitive) | `nombre ~= juan` |
| `>`, `>=`, `<`, `<=` | Numérico/fecha | `fechaContratacion >= 2020-01-01` |
| `in` | Lista | `documento in 10,11,12` |

**Ejemplo completo:**
```
estado = ACTIVO; tipoEmpleado != PASANTE; salario >= 50000
```

Resultado: Solo se entregan empleados activos, no pasantes, con salario ≥ 50000.

---

## 6. ¿Qué es Reconciliación?

La **reconciliación** compara datos entre el origen (LEFT) y el destino (RIGHT) para detectar:
- Registros nuevos
- Cambios pendientes
- Problemas de sincronización

### 6.1 Clasificación de registros (C1-C6)

| Código | Significado | Acción |
|---|---|---|
| **C1** | Clave izquierda NO encontrada en destino | Crear (ENQUEUE) |
| **C2** | Match único, **sin diferencias** | OK (SKIP) |
| **C3** | Match único, **CON diferencias** | Actualizar (ENQUEUE) |
| **C5** | Clave vacía/nula | Descartar (SKIP) |
| **C6** | Destino sin claves definidas | Especial (CUARENTENA) |
| **C4** | Registro destino NO visto desde origen | No tocar (NOTOUCH) |

### 6.2 Configuración de Reconciliación

**Tabla: `Config_Reconciliaciones`**
- `NombreReconciliacion`: ej. "Reconciliación Empleados RRHH"
- `EndpointID_Izquierda`: API origen (ej. SuccessFactors EP16)
- `EndpointID_Derecha`: API destino (ej. Visma EP39)
- `CampoClave_Izquierda`: campo ID en origen (ej. "personIdExternal")
- `CampoClave_Derecha`: campo ID en destino (ej. "fileNumber")

**Tabla: `Config_ReconciliacionCampos`**

Define qué campos comparar (LEFT vs RIGHT):
- `CampoIzquierda`: "nationalId" (DNI en RRHH)
- `CampoDereccha`: "document" (Documento en Visma)
- `Normalizacion`: cómo comparar → `digits` (solo números), `trim`, etc.

Ejemplo de IF16 (Interface 20):
```
Comparación 1: personIdExternal (LEFT) ↔ fileNumber (RIGHT)
  → Ambos deben ser idénticos

Comparación 2: nationalId (LEFT) ↔ document (RIGHT)
  → Comparar con 'digits' (ignora puntos/guiones)
```

---

## 7. Acciones de Reconciliación

**Tabla: `Config_ReconciliacionAcciones`**

Cada clasificación (C1, C2, C3…) mapea a una acción:

| Acción | Efecto |
|---|---|
| `ENQUEUE` | Encolar para enviar al destino |
| `SKIP` | Ignorar (ya está OK) |
| `NOTOUCH` | No hacer nada (ver luego manualmente) |
| `CUARENTENA` | Separar para revisar |
| `OMITIDA` | Registrar sin acción |

**Ejemplo de IF16:**
- **C1** (nuevo): `ENQUEUE` a EP21 (ALTA)
- **C2** (sin cambios): `SKIP`
- **C3** (actualizado): `ENQUEUE` a EP39 (UPDATE)
- **C4** (legado): `NOTOUCH`

---

## 8. Variables de Contexto

Variables configurables que se resuelven en runtime.

**Tabla: `Config_InterfaceVariables`**

| Variable | Tipo | Uso |
|---|---|---|
| `idPerson` | INTEGER | ID del empleado origen |
| `idEmployee` | STRING | Identificador del empleado |
| `var:cualquier_nombre` | STRING/INTEGER | Custom, en rutas/body |

**Resolución:** Busca en staging del lote actual + endpoint configurado + tenant actual.

**Fallback:** Si la variable es nula, puede consultar un endpoint secundario (fallback):
- Endpoint fallback: ej. EP53 (datos actualizados)
- Campo de correlación: "fileNumber"
- Ruta de respuesta: "$.data.id"

---

## 9. Inspector de Transformaciones (Fase 3)

Herramienta interactiva en `/transforms` para validar sin ejecutar en producción.

### 9.1 Tab: Validación

Detecta errores de configuración:
- ✓ **Rojo (error fatal):** faltan claves de consolidación, rutas inválidas
- ⚠ **Amarillo (advertencia):** duplicados ALTA/UPDATE por endpoint (VÁLIDO)

### 9.2 Tab: Preview

- Carga últimos 5 lotes de la interfaz
- Muestra filas de staging + JSON transformado lado a lado
- Permite editar temporalmente sin guardar
- Exporta JSON/CSV

### 9.3 Tab: Reconciliación

- Clasifica mappings por tipo (C1-C6)
- Valida pares comparados
- Sugiere clasificaciones automáticas
- Estadísticas por tipo

---

## 10. Flujo Completo: Ejemplo Interface 20

### Paso 1: Extracción (INBOUND_API)
```
EP16 (SuccessFactors Employees) → Staging
  ID, Nombre, Documento, Cargo, etc.

EP53 (SuccessFactors Payroll) → Staging
  ID, Salario, Categoría, etc.
```

### Paso 2: Consolidación (CONSOLIDATE_TRANSFORM)

Lee staging + aplica mappings:
```
Entrada: 100 registros de EP16 + 100 de EP53
Clave: ID
Salida: 100 JSONs consolidados
```

### Paso 3: Reconciliación (dentro del transform)

Compara contra Visma (destino):
- 10 empleados nuevos → C1 → ENQUEUE a EP21 (ALTA)
- 85 sin cambios → C2 → SKIP
- 5 modificados → C3 → ENQUEUE a EP39 (UPDATE)

### Paso 4: Entrega (OUTBOUND_API)

- EP21: Recibe 10 ALTAs nuevas
- EP39: Recibe 5 UPDATEs modificados

---

## 11. Dónde ver todo funcionando

| Página | Qué ver |
|---|---|
| **Transforms** | Configurar mappings, variables, ver Inspector |
| **Interfaces** | Activar/desactivar, configurar agenda |
| **Catálogos** | Definir mappeos de dominios (crosswalk), normalizaciones |
| **Logs** | Bitácora de ejecuciones, embudo (entradas → salidas) |
| **Cola de Despacho** | Payloads pendientes, enviados, con error |

---

## 12. Resumen de Tablas Clave

| Tabla | Propósito |
|---|---|
| `Config_TransformMappings` | Reglas de conversión origen→JSON |
| `Config_Reconciliaciones` | Define pares LEFT/RIGHT |
| `Config_ReconciliacionCampos` | Qué campos comparar en reconciliación |
| `Config_ReconciliacionAcciones` | Acciones por clasificación (C1-C6) |
| `Config_InterfaceVariables` | Variables dinámicas por interfaz |
| `Staging_GenericData` | Datos brutos antes de transformar |
| `Outbound_PayloadQueue` | Cola de envíos a destino |
| `Log_ExecutionSteps` | Bitácora detallada por paso (embudo) |

---

## 13. Próximos pasos

1. **Revisa Interface 20 en el Inspector** (`/transforms`) → ¿Hay advertencias válidas?
2. **Consulta Validación** → ¿Todos los campos mapeados tienen origen?
3. **Consulta Preview** → ¿El JSON generado es el esperado?
4. **Consulta Reconciliación** → ¿Las clasificaciones (C1-C6) son correctas?
5. **Revisa Logs** → ¿El embudo (entrada→salida→descartados) suma?
