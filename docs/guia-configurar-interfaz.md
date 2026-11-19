# IntegraRH — Guía: configurar una interfaz desde cero

**Revisión:** 17/11/2026. Integra·RH — Integration Manager. Un producto de BlatoRH.
**Alcance:** incorpora F3 y las herramientas locales versionadas. La configuración operativa no se reconsultó ni migró; confirmar binarios, esquema y configuración efectivamente instalados antes de utilizar las nuevas capacidades.

Guía para configurar un flujo básico **StagingToJson** con los mecanismos soportados. Para decidir altas/modificaciones frente al destino, use la variante **Reconcile** (§5.1). No toda configuración de reconciliación dispone de editor Web completo.

Conceptos: [documentacion-funcional.md](documentacion-funcional.md). Mecánica: [documentacion-tecnica.md](documentacion-tecnica.md). La demo manual SSFF → Visma se describe en §10 y su historial en [contexto-alta-empleados.md](contexto-alta-empleados.md). [escenarios-integracion-rrhh.md](escenarios-integracion-rrhh.md) conserva escenarios conceptuales, no una lista de funcionalidades implementadas.

---

## 0. Reúna los insumos (antes de tocar nada)

Tener a mano evita rehacer pasos:

| Dato | Para qué |
|---|---|
| URL base y ruta del origen, método HTTP | Endpoint de entrada |
| Credenciales y **tipo de autenticación** (Básica, API Key, OAuth Client Credentials, OAuth SAML Bearer) | Autenticación |
| Ruta JSON donde vienen los datos (p. ej. `$.d.results`, `$.Value[*]`) | `JSONPath_NodosDatos` |
| Cómo pagina el origen (offset `$skip`/`$top`, cursor, o ninguna) | Paginación del endpoint |
| Nombre del origen de datos de destino (directorio, tabla, u otra API) | Endpoint de salida |
| ¿El origen devuelve siempre todo o se puede filtrar por fecha/ID? | Decidir si conviene **checkpoint** (paso 7) |

**Web y Engine leen y escriben la misma base**: la Web configura y solicita ejecuciones; el Engine procesa. `DatabasePath` relativo se resuelve contra el directorio de cada binario; utilice una ruta absoluta compartida para evitar bases distintas. Revisar permisos, cifrado y exposición de la Web antes de operar.

---

## 1. Autenticación — `/authentication`

Cree el registro de autenticación según el tipo (la tabla de tipos y qué pide cada uno está en
§4.1 del doc funcional). La autenticación se referencia **desde el endpoint** (campo `AuthID`),
no desde la interfaz: un mismo conjunto de credenciales puede servir a varios endpoints.

- OAuth: el token se **cachea y renueva solo**; su estado (activo/vencido) se ve en el panel.
- Azure APIM: revise `Ocp-Apim-Subscription-Key`. Puede provenir de los headers del endpoint o del parámetro `SubscriptionKey` de la autenticación; evite valores contradictorios.
- Credenciales de base de datos: **solo** para un destino `sqlserver://` de salida.

---

## 2. Endpoint de entrada — `/endpoints`

Defina la llamada genérica de extracción:

| Campo | Valor típico |
|---|---|
| `SistemaOrigen`, `NombreEndpoint` | Etiqueta legible |
| `AuthID` | La autenticación del paso 1 |
| `URL_Base` | `https://...` |
| `RutaEndpoint` | `/odata/v2/PerPerson` (sin el `$filter` de checkpoint: eso lo arma el motor) |
| `MetodoHTTP` | `GET` |
| `JSONPath_NodosDatos` | Donde está el array de filas |
| Paginación | `SoportaPaginacion`, `TipoPaginacion` (`OFFSET` o cursor), `NombreParamPagina` (p. ej. `$skip`), `NombreParamTamano` (p. ej. `$top`), `TamanoPagina`, `PaginaInicial` |
| Params/headers fijos | En `Config_EndpointParams` / `Config_EndpointHeaders` (p. ej. `$format=json`) |

El endpoint es reutilizable entre flujos compatibles. Su ruta o cuerpo pueden contener parámetros y dependencias; el paso puede especializar el cuerpo mediante un override (paso 4).

---

## 3. Mapeo de campos — `/mappings`

Aplana el JSON de respuesta a las columnas de staging `Value001…Value200`:

- Use **Detectar campos** (autodetección): el motor llama al endpoint, muestrea **multi-registro**
  y propone los mapeos con nombres legibles. Repita tras cambiar el origen; `--force`/regenerar
  borra lo previo.
- O cárguelos a mano (`JSON_Path` → `NombreCampoDestino`, `ColumnaStaging`, `TipoDato`).
- Marque `EsClaveNegocio` para identificar registros del estado incremental. La clave de consolidación, la identidad entre sistemas y la lista de campos comparados son configuraciones diferentes.

Los nombres detectados alimentan las listas desplegables de las demás pantallas (incluido el
selector de campo del checkpoint).

---

## 4. Interfaz y pasos — `/interfaces` → `/interfaces/{id}`

Cree la **interfaz** (nombre, periodicidad, activación) y agregue los **pasos** en orden:

| Paso | Qué poner |
|---|---|
| **Entrada API** | El endpoint del paso 2. Admite *override* de `BodyTemplate` (reemplaza al del endpoint si se llena), `TenantId` y `ModoIncremental` |
| **Transformar y consolidar** | Handler `StagingToJson`; referencia la definición del paso 5; admite `Filtro` de entrega |
| **Salida (entrega)** | El endpoint destino del paso 6 |

- Regla: **cada paso de entrada extrae un solo endpoint**. Para consolidar dos APIs, use dos
  pasos de entrada y luego un transform.
- Active/desactive pasos sin borrar su configuración. El orden definido es también el del rastro
  en el monitor.

### 4.1 Variables de interfaz (F3)

Declare en `Config_InterfaceVariables` las dependencias que consumen Reconcile y las rutas/cuerpos inbound. Use `{{var:nombre}}` o los alias configurables `{{idPerson}}`/`{{idEmployee}}`; no son IDs fijos ni convenciones globales de endpoints.

- Configure endpoint/campo del snapshot, tenant exacto, correlación y tipo `INTEGER`/`STRING`. El lote debe pertenecer a la interfaz actual; tenant vacío no es un comodín. Cero filas deja pendiente la variable; más de una es ambigua aunque los IDs sean iguales.
- El fallback opcional requiere respuesta HTTP confirmada y persistida del lote/interfaz actuales y procedencia acreditada; no reutiliza IDs históricos. IF_LEGAJO actual no lo configura: `idPersonInicial` toma ep16 para modificar al empleado; `idPerson` e `idEmployee` toman ep53, leído en el paso 9 después de las salidas 7/8. Las tres son INTEGER y correlacionan localmente `fileNumber` con `empleado`.
- Un token JSON completo conserva su tipo; uno embebido es texto escapado. No usar variables en nombres de propiedades ni para cambiar host/esquema de URL. No admiten SQL, scripts ni referencias entre variables.
- Una dependencia pendiente puede omitir su operación; no tratarlo como configuración válida por defecto. En SIMULACIÓN, el ID producido solo por un alta real puede faltar legítimamente. No habilita procesamiento general multiempleado.

IF_LEGAJO tiene 24 pasos: lectura inicial 1–5, reconciliación/salidas de empleado 6–8,
snapshot posterior 9, lecturas de hijos 10–15, reconciliaciones 16–18 y salidas 19–24.
El nuevo endpoint separado evita duplicar filas de ep16 dentro del lote. ep53 conserva la
consulta paginada del tenant completo; la selección por legajo ocurre en el resolver,
no mediante un filtro HTTP nuevo. Detalle en [manual técnico §3.8.5](documentacion-tecnica.md#385-adaptación-if16-con-snapshot-posterior)
e [IF_LEGAJO paso a paso](if-legajo-paso-a-paso.md).

---

## 5. Consolidación — `/transforms`

Arma un JSON por entidad de negocio desde el staging (`Config_TransformMappings`):

- `RutaDestino` con puntos **anida** objetos (`Campos.Hora1`).
- `EsClaveConsolidacion`: agrupa por clave y **combina endpoints** (join N:1); orígenes 1:N se
  envuelven con `EsArreglo`. Sin clave configurada, el paso falla; filas sin clave no participan.
- **Unidad de entrega** (parámetros del endpoint *destino*): ausente = un payload por entidad;
  `PayloadPorLote=true` = un solo array por corrida (típico para `file://`);
  `EnvelopeInformativo=true` = envuelve en `{ meta, registros }` con contadores para conciliar.

---

### 5.1 Variante Reconcile: alta, modificación u omisión

Configurar por entidad `Config_Reconciliaciones`, sus acciones, sus campos comparados y los mappings asociados. La interfaz puede contener varias reconciliaciones; vincule cada paso `CONSOLIDATE_TRANSFORM` con handler `Reconcile` a su `ReconciliacionID` y acote `EndpointsIzquierda` y tenant derecho. Estas definiciones requieren actualmente SQL controlado; no ejecutar semillas históricas sobre la base operativa.

1. Extraer candidatos del origen y snapshot del destino al lote actual.
2. Definir agrupamiento (`EsClaveConsolidacion`) e identidad izquierda/derecha, con su normalización.
3. Definir explícitamente los pares de `Config_ReconciliacionCampos`. Sin pares, un match único queda C2.
4. Configurar acciones C1/C3 y destinos de alta/update; C2 normalmente omite. C5/C7 pueden ir a cuarentena. C6 necesita una decisión explícita sobre destino sin claves. C4 solo registra NO-TOCAR, no implementa bajas.
5. Revisar **todo el payload**, incluidas constantes, nulos e IDs, antes de agregar campos comparados. C3 no es un parche parcial.
6. Agregar pasos outbound para cada destino que pueda recibir payloads.

La comparación usa la normalización explícita del par comparado (incluido `digits` cuando se configura), `Trim` y comparación ordinal; no hereda conversiones de los mappings. Los parámetros `PayloadPorLote`/`EnvelopeInformativo` de §5 corresponden a StagingToJson, no a este handler.

### 5.2 Equivalencias, ausencias y obligatorios (F3)

Reconcile y StagingToJson validan el JSON final por entidad. En cada mapping revise `ExigirEquivalencia` y `TratamientoVacio`; los defaults `false`/`LEGACY` conservan el comportamiento previo, sin cambiar globalmente `map:` ni `xlate:`.

| Política de vacío | Efecto si no hay equivalencia explícita |
|---|---|
| `LEGACY` | Conserva el comportamiento anterior |
| `OMITIR` | Omite la propiedad |
| `NULL` | Emite `null` |
| `BLOQUEAR` | Excluye la entidad con incidencia |

Para `xlate:` se busca primero equivalencia explícita, incluida la clave vacía. Si el código informado no tiene equivalencia vigente en ese tenant y `ExigirEquivalencia=true`, se bloquea: no se reutiliza la traducción de vacío para un desconocido. `0` y `false` no son ausencia. `EsObligatorio` se comprueba sobre el JSON final y ninguna política lo elude. Las entidades válidas continúan; las inválidas no se encolan. Este bloqueo de payload no es la clasificación C5 de clave vacía, y cambiar mappings no obliga a una entidad C2 a emitir salida.

## 6. Endpoint de salida (destino) — `/endpoints`

El esquema de `URL_Base` elige el transporte:

| Esquema | Resultado |
|---|---|
| `http(s)://` | POST/PUT con el token de la autenticación |
| `file://C:\...` o `file://\\share\...` | Escribe `integrarh_{fecha}_{id}.json` (escritura atómica); crea el directorio si falta |
| `sqlserver://servidor/basedatos` | **UPSERT** por `MERGE` desde `Config_EndpointColumnMappings` (ruta JSON → columna, con `TipoDato` y al menos una `EsClave`); tabla destino en el param `TargetTable` |

Para BD: valide que haya **al menos un mapeo con clave** y la `TargetTable`; un error de
configuración falla el paso con mensaje claro (no dead-letterea payload por payload).

---

## 7. Checkpoint / descubrimiento incremental — `/endpoints` (entrada), sección "Descubrimiento incremental"

**Opcional**, solo si el origen tiene un campo **monótono/ordenable** que reduzca la consulta.
El motor arma `$filter=<campo> <operador> <valor>` con el watermark y pide solo lo nuevo.

1. Elija **Campo**: debe ser un `NombreCampoDestino` que **ya esté en Mappings** (de ahí se toma
   su columna de staging para medir el MAX). Si no está, el guardado lo bloquea: configure el
   mapeo primero.
2. **Tipo**: `datetime` | `number` | `text` (default `datetime`).
3. **Operador**: `ge` (mayor o igual, default) | `gt`.
4. Marque **Habilitar** y guarde.

Comportamiento que debe conocer:

- Sin watermark no se agrega el filtro de checkpoint, pero siguen vigentes legajo, filtros y límites de la consulta. El MAX se mide sobre lo observado, no sobre el reloj.
- Avanza en lotes `COMPLETADO`, **también simulados**; sin valores válidos no avanza.
- Validar el sembrado y las dependencias antes de combinarlo con hash incremental. Este último actualiza estado durante la ingesta y puede excluir filas necesarias para Reconcile.
- El watermark es **por par (interfaz, endpoint)**: la misma API en dos interfaces lleva cuentas
  separadas.
- Fechas tipo `datetime`: el motor normaliza el sobre OData `/Date(ms…)/` y emite el literal sin
  corrimiento de zona. Objetivo de filtro: **OData v2**; otros lenguajes de filtro se configuran
  a mano por `Config_EndpointParams`.

Detalle interno: documentación técnica §3.10.

---

## 8. Activar y ejecutar

- La activación permite al scheduler ejecutar por fecha y ventana horaria: confirme que el flujo tiene una población configurada antes de habilitarlo.
- **Ejecutar ahora** requiere interfaz y pasos activos. La UI bloquea una corrida ya en ejecución; el motor respeta la ventana incluso en disparos manuales.
- Si detecta parámetros en rutas/cuerpos, complete el legajo (`empleado`) y seleccione real/simulación. El descubrimiento no escanea `Filtro`, `URL_Base` ni parámetros de endpoint; sin parámetros detectados no se garantiza el modal.
- Los parámetros se consumen una sola vez. Una ejecución programada posterior no hereda el legajo ni interpreta su ausencia como «todos».
- No hay cola durable de múltiples disparos manuales. Al cerrar, se recalcula la agenda; una fecha lejana no define modo manual permanente.

---

## 9. Verificar (rastro de una ejecución)

| Dónde | Qué mirar |
|---|---|
| `/monitor` | Estado del lote (`COMPLETADO`/`FALLIDO`/`EN_PROCESO`) |
| `/logs/{lote}` | Vista de pipeline: embudo por paso (recibidos/nuevos/modificados/sinCambios/descartados) |
| `/cola` | Traza de entrega outbound (pendientes/reintentos/enviados/`ERROR`) |
| `/endpoints` → detalle | Watermark del checkpoint (o consultar `Config_InterfaceCheckpoint` en BD) |

**Aceptación según el caso:**
- **Simulación:** lote marcado SIMULACIÓN, payloads `SIMULADO`, cero entregas outbound. Sí persiste staging/logs y puede actualizar hash/checkpoint. IDs que dependen de un alta real pueden causar pasos `OMITIDO`.
- **Real:** comprobar clasificación, payload, `ENVIADO`, respuesta y lectura posterior del destino. HTTP 200 no prueba por sí solo equivalencia funcional.
- **Sin novedades:** C2 y cero payloads pueden ser el resultado correcto; REAL no significa que hubo envíos.
- **Checkpoint:** comprobar el MAX y la consulta siguiente sin confundirlo con comparación contra destino.
- `/cola` es de solo lectura. En REAL la cola se drena por endpoint y puede incluir otros lotes/interfaces. Desde F2.5, SIMULACIÓN solo marca `SIMULADO` los pendientes del lote actual y conserva los ajenos.

### 9.1 Capturas de maestros

La [guía de Catálogos](guia-uso-catalogos.md) describe las dos interfaces preparadas para ocho maestros existentes y su evidencia de captura sobre copia. La configuración preparada las deja inactivas, con 525600 minutos y próxima ejecución lejana; comprobar el estado efectivo antes de habilitar/iniciar el Engine y desactivar después del uso.

Nacionalidades utiliza paginación desde cero y no contiene SIN DATOS. F3 ya sustituye en su migración ensayada las cuatro constantes del empleado por traducciones: nacionalidad ARG → 1, vacío/desconocido bloquea; país de nacimiento ARG → 3, vacío → 1 por equivalencia explícita SIN DATOS, desconocido bloquea. No cambia familiares, documentos, estado civil ni comparaciones.

**F3 aplicado al aislado el 17/11/2026:** publicación `9c7c918`, esquema/configuración migrados con respaldo y captura propia de nacionalidades (lote 785, 203 identidades). Las 18 interfaces quedaron inactivas y los hosts detenidos al cerrar ese despliegue. Después, el usuario ejecutó `10000002` en SIMULACIÓN (lote 786, 23 pasos) y se aplicó la adaptación de 24 pasos, sin nuevas corridas durante el ajuste. Se preservó IF16 activa con su agenda; la prueba REAL integral sigue pendiente (§3.8.5). Registro del despliegue en [manual técnico §3.8.4](documentacion-tecnica.md#384-aplicación-f3-al-entorno-aislado--17112026).

Esto no implica aplicación a otras instalaciones: esquema y configuración F3 se migran por separado; la configuración no se aplica automáticamente al arrancar. Se exige captura local completa y procedencia válida, sin copiar filas de un ensayo atribuyéndoles un lote operativo inventado. Consultar [IF_LEGAJO paso a paso](if-legajo-paso-a-paso.md) antes de preparar otra aplicación autorizada.

## 10. Demo manual por legajo: SSFF → Visma

El recorrido acordado es: un usuario crea o modifica en SSFF un empleado de prueba autorizado; el operador elige su legajo; **la interfaz decide** alta, modificación u omisión; luego se comprueba Visma. No es una selección manual del verbo de salida.

1. Iniciar el entorno preparado con `subir-aislado.bat` únicamente cuando esté autorizado. Es una herramienta local versionada: exige `dotnet`, ambas DLL y base existentes, pero no valida salud ni impide duplicados. Usa binarios ya publicados y base local de prueba; **no compila ni convierte la corrida en simulación**. El scheduler puede ejecutar interfaces REAL; comprobar antes qué versión/configuración está desplegada.
2. Verificar tenant, legajo, pasos y pendientes de los endpoints de salida. No modificar datos fuera del caso autorizado.
3. Comparar el estado inicial de origen/destino y acordar el atributo a cambiar.
4. Revisar la clasificación y el payload completo mediante un ensayo previo autorizado, normalmente en simulación, considerando sus efectos locales y revisando los pendientes que podría drenar una corrida REAL (§9). Después, ejecutar IF16 con el legajo en modo real únicamente cuando esté autorizado. **No existe una pausa de aprobación entre transformación y envío**: una corrida real puede despachar inmediatamente.
5. Comprobar el resultado en Visma y repetir el mismo caso, sin nuevos cambios, para evaluar C2 e idempotencia funcional.

**Validación integral de IF16:** comprobar cada reconciliación y el resultado de empleado,
familiares, domicilio y documento; COMPLETADO no acredita por sí solo esos cuatro recorridos.
El lote 786 no devolvió familiares ni domicilio en SSFF. La nueva lectura no crea esos datos
ni valida las constantes de negocio. En SIMULACIÓN de un empleado nuevo no existe el alta
real y ep53 puede seguir sin IDs; en REAL también puede haber visibilidad tardía, sin espera
ni reintentos nuevos. Antes de cualquier disparo, revisar agenda/activación y cola; los
REAL los realiza el usuario. No repetir la aplicación ni semillas F3 sobre este nuevo baseline.

**Límite vigente (configuración consultada el 12/11/2026):** empleado identifica por legajo, pero compara solo `nationalId ↔ document`. Nombre y apellido están en extracción/payload, **no en los campos comparados**. El caso «cambiar solo nombre o apellido y obtener update» requiere aún ampliar y validar esa configuración. No alterar documentos personales solo para forzar C3.

El descubrimiento automático general está pospuesto; quitar el filtro no resuelve por sí solo selección de población ni correlación de hijos. La documentación no cambia la programación ni la configuración de la demo.

Para consultar sin detener: `bajar-aislado.bat -SoloConsultar`; para anticipar la parada sin ejecutarla: `bajar-aislado.bat -WhatIf`. Sin esas opciones, se pide confirmación para terminar procesos **por la fuerza**; puede interrumpir trabajo. El helper solo reconoce rutas absolutas previstas de esta copia y no gestiona Windows Services. Consulte los límites de ambas instancias en [manual técnico §7](documentacion-tecnica.md#7-pruebas-y-desarrollo-local).

---

## Lista de verificación rápida

- [ ] Autenticación creada y referenciada por `AuthID` en el endpoint
- [ ] Endpoint de entrada: `JSONPath_NodosDatos` y paginación correctos
- [ ] Mapeo detectado/creado; `EsClaveNegocio` definido si se usa modo incremental
- [ ] Interfaz con pasos Entrada → Transform → Salida en orden
- [ ] Variables requeridas declaradas con snapshot, tenant, correlación, tipo y fallback acreditado cuando corresponda
- [ ] Equivalencias, políticas de vacío y obligatorios validados sobre el JSON final
- [ ] Binarios, esquema y configuración F3 efectivamente instalados, si el flujo depende de F3
- [ ] Clave de consolidación definida; unidad de entrega de StagingToJson o identidad, campos y acciones de Reconcile validados
- [ ] Destino definido por esquema (`file://` / `sqlserver://` / `http`)
- [ ] (Opcional) Checkpoint: campo mapeado y ordenable; **corrida de sembrado** sin checkpoint antes de habilitar
- [ ] Activación autorizada; resultado validado según §9 (simulación, real o C2); errores y pasos `OMITIDO` explicados
- [ ] (Opcional) Limpieza tras pruebas: `/mantenimiento` → **vista previa** y purga; `retención 0` = barrido total del histórico (no toca configuración ni checkpoint). Se recomienda con el motor pausado por el `VACUUM`

---

## Errores comunes y salida

| Síntoma | Causa y arreglo |
|---|---|
| "collect no resuelve" o usa datos antiguos | Compruebe mapping, filtro y staging del lote actual en las rutas del motor con contexto. Si el origen está vacío, no se reciclan filas anteriores. Revise consumidores legacy sin lote y el fallback `@alta`, que sí pueden consultar antecedentes |
| Variable F3 pendiente o ambigua | Revisar interfaz/lote, tenant exacto, correlación, cardinalidad y tipo; para fallback, comprobar alta actual confirmada y su procedencia. No suplirla con IDs históricos |
| Entidad bloqueada por mapping | Revisar la incidencia, equivalencia vigente, política de ausencia y `EsObligatorio`; no introducir constantes para ocultar un código desconocido |
| Filtro del transform hace fallar el paso | Expresión mal formada (`[Transform] Filtro inválido`): revise `campo op valor` separados por `;` |
| Checkpoint no baja el volumen | El campo no es realmente ordenable/monótono, o no era la primera corrida (aún sin sembrar) |
| Destino BD dead-letterea todo | Falta `TargetTable` o un mapeo con `EsClave` → validación temprana del paso |
| Payloads `ERROR` en `/cola` | No se reintentan automáticamente ni se reencolan desde el panel. Analizar causa y posible efecto previo en destino antes de un procedimiento de recuperación autorizado |
