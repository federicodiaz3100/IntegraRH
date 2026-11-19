# IF_LEGAJO paso a paso

## Anatomía de una interfaz de integración configurada

Este documento recorre, paso por paso, cómo está configurada la interfaz `IF_LEGAJO`
(`InterfaceID = 16`) en IntegraRH. No es un manual operativo: es un **ejemplo comentado**
pensado para mostrar cuánta decisión humana y cuánta configuración declarativa hay detrás
de "automatizar el tratamiento de la información" entre dos sistemas que no se parecen:
SAP SuccessFactors (origen, RRHH) y Visma Empleados (destino).

El punto de partida es la configuración leída de la base del entorno aislado
(`Config_Interfaces`, `Config_InterfaceSteps`, `Config_Reconciliaciones`,
`Config_ReconciliacionCampos`, `Config_ReconciliacionAcciones`, `Config_TransformMappings`,
`Config_FieldMappings`, `Config_Endpoints`). Las secciones identificadas como **F3** describen código y configuración aplicados al entorno aislado el 17/11/2026, después del ensayo en copia. Se desplegó el candidato `9c7c918` y se migró la base aislada con su captura propia de nacionalidades (lote 785), dejando hosts detenidos y las 18 interfaces inactivas. Después, el usuario ejecutó el legajo `10000002` en SIMULACIÓN (lote 786, configuración de 23 pasos). La adaptación posterior agregó una lectura explícita de Visma y dejó 24 pasos, sin nuevas corridas ni cambios al Engine. La prueba REAL integral y la aceptación funcional siguen pendientes. El estado de hosts/interfaces mencionado corresponde al cierre del despliegue, no al ajuste posterior. Los identificadores son referencias de esa instalación, no constantes del motor. Revisión: 17/11/2026. Los lotes de la sección 9 son evidencia histórica, no validación F3; no se ejecutaron interfaces REAL para esta revisión.

> Cómo leerlo: la sección 2 da el mapa general; la sección 3 recorre los 24 pasos en orden;
> las secciones 4 a 6 bajan a reconciliación, clasificación y transform; las secciones 7 y 8
> explican las dependencias, la simulación y por qué todo esto es inherentemente complejo;
> la sección 9 cierra con un ejemplo trazado sobre lotes reales (734 / 735 / 736).

---

## 1. El modelo: cuatro decisiones separadas

Una interfaz no es "un script que copia datos". Es la combinación de cuatro decisiones
independientes, cada una con su propia tabla de configuración:

| Decisión | Pregunta | Dónde se configura |
|---|---|---|
| Cuándo | ¿En qué momento corre? | `Config_Interfaces` (programación) o disparo manual |
| Qué población | ¿Qué registros consulto? | `Config_Endpoints` + `Config_InterfaceSteps.Filtro` + parámetros de corrida |
| Qué es novedad | ¿Qué cuenta como alta / cambio / sin cambio? | `Config_Reconciliaciones` + `Config_ReconciliacionCampos` |
| Qué hacer | ¿Qué acción tomo ante cada caso? | `Config_ReconciliacionAcciones` (con su endpoint destino) |

Separarlas es lo que permite reutilizar un mismo endpoint en varias interfaces, o cambiar
"qué hacer" sin tocar "qué consulto". También es lo que multiplica la cantidad de
configuración que hay que entender: ninguna de las cuatro vive en código.

En `IF_LEGAJO` la programación está en `MINUTOS / 999` (intervalo largo, pensada para
disparo manual acotado por legajo) y `ParametrosEjecucion` vacío: el legajo a procesar se
inyecta por corrida con el placeholder `{{param:empleado}}`, no queda fijo en la config.

---

## 2. Mapa general del pipeline

`IF_LEGAJO` tiene **24 pasos activos** (`Config_InterfaceSteps`, `EsActivo = 1`) de tres
tipos:

| Tipo de paso | Qué hace |
|---|---|
| `INBOUND_API` | Consulta un endpoint y vuelca el resultado a staging (`Staging_GenericData`) |
| `CONSOLIDATE_TRANSFORM` | Ejecuta el handler `Reconcile`: compara origen contra destino y encola payloads |
| `OUTBOUND_API` | Despacha hacia un endpoint destino los payloads encolados en la cola outbound |

La interfaz reconcilia **cuatro entidades** en una sola corrida, cada una con su propia
reconciliación (`ReconciliacionID`):

| Rec | Entidad | Origen (izquierda) | Destino (derecha) |
|---|---|---|---|
| 3 | Empleado | SSFF: ep46, ep47, ep48, ep49 | Visma: ep16 |
| 4 | Familiares | SSFF: ep30, ep34 | Visma: ep36 |
| 5 | Domicilio | SSFF: ep50 | Visma: ep40 |
| 6 | Documento | SSFF: ep48 | Visma: ep43 |

Nótese que el endpoint `ep48` (PerNationalId de SSFF) alimenta **dos** reconciliaciones a la
vez (empleado y documento): una misma lectura de origen sirve a dos comparaciones distintas.

El orden de los pasos no es arbitrario: primero se lee y reconcilia el **empleado** (pasos
1–8), se obtiene un **snapshot posterior de identidades** (paso 9) y recién después se procesan
los **subrecursos** (pasos 10–24). Leer familiares / domicilio / documento en Visma exige
conocer el `idPerson` / `idEmployee` del empleado. Ambos IDs de los subrecursos provienen de
la nueva lectura; la modificación del empleado conserva su identidad inicial. Esa dependencia
se declara en configuración (sección 7), sin una rama especial para IF16 en el Engine.

---

## 3. Recorrido paso a paso (OrdenPaso 1 a 24)

### Fase A — Empleado: lectura de origen y snapshot de destino (pasos 1–5)

| Paso | Tipo | Endpoint | Qué aporta |
|---|---|---|---|
| 1 | INBOUND_API | ep16 Visma "Consulta de Colaboradores" | Lado **derecho** del empleado (`fileNumber`, `idPerson`, `IdEmployee`) |
| 2 | INBOUND_API | ep46 SSFF PerPerson | `personIdExternal`, `dateOfBirth`, `countryOfBirth` (izquierda) |
| 3 | INBOUND_API | ep47 SSFF PerPersonal | `firstName`, `lastName`, `gender`, `nationality` (izquierda) |
| 4 | INBOUND_API | ep48 SSFF PerNationalId (primario) | `cardType`, `nationalId` (izquierda; también sirve a rec6) |
| 5 | INBOUND_API | ep49 SSFF EmpEmployment | `startDate` = fecha de ingreso (izquierda) |

Los cinco pasos son `ModoIncremental = 0` y no llevan `ReconciliacionID`: solo cargan staging.
Visma entrega el snapshot paginado del tenant completo; las rutas SSFF usan
`{{param:empleado}}` y el paso 6 filtra el origen por legajo. No hay un filtro HTTP por legajo
en la consulta de Visma.

### Fase B — Empleado: reconciliación y salida (pasos 6–8)

| Paso | Tipo | Detalle |
|---|---|---|
| 6 | CONSOLIDATE_TRANSFORM | Handler `Reconcile`, `ReconciliacionID = 3`, `Filtro = personIdExternal={{param:empleado}}` |
| 7 | OUTBOUND_API | ep21 Visma "Alta Empleado" (POST `/api/basic-employees`) |
| 8 | OUTBOUND_API | ep39 Visma "Modificar Empleado" (PUT `/api/employee-mediator`) |

El paso 6 compara lo leído en 2–5 (izquierda) contra el snapshot de 1 (derecha) y, según el
código de clasificación (sección 5), encola un payload de **alta** (ep21) o de
**modificación** (ep39). Los pasos 7 y 8 solo despachan lo que quedó encolado; si no hay nada,
no hacen nada.

La modificación se construye en el paso 6: el mapping 631 (`person.id`, ep39) usa
`{{var:idPersonInicial}}`, leído de ep16. Así no depende de una consulta que todavía no ocurrió.

### Fase B.1 — Identidades: snapshot posterior de Visma (paso 9)

| Paso | Tipo | Endpoint | Configuración |
|---|---|---|---|
| 9 | INBOUND_API | ep53 LEGAJO Visma Snapshot Posterior | StepID 1579 en la lectura final; tenant 3710; `RequiereReconciliacionID = 3`; `ModoIncremental = 0` |

Se ejecuta después de las salidas del empleado y antes de sus subrecursos, incluso si el
empleado ya existía y fue C2. ep53 clona el contrato de ep16 y sus 13 field mappings:
GET `/api/search-engines/employees`, paginación por número desde cero, tamaño 25, sin checkpoint.
Consulta el tenant completo; la igualdad `fileNumber={{param:empleado}}` se aplica localmente
al resolver variables, no como filtro HTTP nuevo.

El endpoint separado evita mezclar las dos lecturas: staging agrega filas mediante INSERT,
no reemplaza el snapshot anterior, y el resolver rechaza múltiples coincidencias incluso
si tienen el mismo ID. La aplicación desplazó los pasos anteriores 9–23 a 10–24 conservando sus StepID y creó
el paso 9 con StepID 1570. En la lectura final se observaron StepID regenerados (1571–1594),
con el paso 9 en 1579: todos los demás valores de los 24 pasos coinciden con el ensayo.
Guardar pasos mediante el repositorio los reinserta; por eso el orden y endpoint son las
referencias operativas, no un StepID permanente. El manifiesto conserva los IDs de aplicación.

### Fase C — Subrecursos: lectura de destino y de origen (pasos 10–15)

Todos declaran `RequiereReconciliacionID = 3`: si la reconciliación del empleado no corrió o
falló, estos pasos se omiten (`DEPENDENCIA_OMITIDA`) en lugar de leer con ids inexistentes.

| Paso | Tipo | Endpoint | Rol |
|---|---|---|---|
| 10 | INBOUND_API | ep36 Visma Familiares | Derecha de rec4 |
| 11 | INBOUND_API | ep40 Visma Domicilio | Derecha de rec5 |
| 12 | INBOUND_API | ep43 Visma Documento | Derecha de rec6 |
| 13 | INBOUND_API | ep50 SSFF PerAddressDEFLT | Izquierda de rec5 (`Calle_principal`, `Numero_calle`, `zipCode`) |
| 14 | INBOUND_API | ep30 SSFF PerPersonRelationship | Izquierda de rec4 (vínculos + `cardType`/`nationalId` del familiar) |
| 15 | INBOUND_API | ep34 SSFF PerPerson (familiar) | `dateOfBirth` del familiar (izquierda de rec4) |

En el baseline previo a F3, las rutas de ep36/ep40/ep43 (entonces pasos 9–11) contenían `collect` con `@alta`. La migración aplicada al aislado las sustituyó por variables de interfaz:

| Paso / endpoint | Ruta F3 |
|---|---|
| 10 / ep36 | `/api/employees/{{var:idEmployee}}/relatives` |
| 11 / ep40 | `/api/addresses/{{var:idPerson}}/1` |
| 12 / ep43 | `/api/entity-documents?idEntity={{var:idPerson}}&identityTypeId=1` |

Las tres variables son INTEGER, activas y sin fallback configurado. Se resuelven dentro del
lote/interfaz actuales, tenant exacto y `fileNumber` igual al parámetro `empleado`:

| Variable | Snapshot / campo | Uso |
|---|---|---|
| `idPersonInicial` | ep16 / `idPerson` | Modificación del empleado antes de la segunda lectura |
| `idPerson` | ep53 / `idPerson` | Domicilio y documento posteriores |
| `idEmployee` | ep53 / `IdEmployee` | Familiares posteriores |

Los IDs no se intercambian. Si la lectura posterior no devuelve una coincidencia válida,
se omite la operación dependiente con motivo visible, sin revertir el alta. Se retiró el
fallback de ep21 de esta configuración; la capacidad genérica del Engine sigue disponible.

### Fase D — Subrecursos: reconciliación (pasos 16–18)

| Paso | Tipo | Reconciliación | Filtro |
|---|---|---|---|
| 16 | CONSOLIDATE_TRANSFORM | rec4 Familiares | `personIdExternal_personIdExternal={{param:empleado}}` |
| 17 | CONSOLIDATE_TRANSFORM | rec5 Domicilio | `personIdExternal={{param:empleado}}` |
| 18 | CONSOLIDATE_TRANSFORM | rec6 Documento | `personIdExternal={{param:empleado}}` |

### Fase E — Subrecursos: salida (pasos 19–24)

| Paso | Tipo | Endpoint destino |
|---|---|---|
| 19 | OUTBOUND_API | ep37 Alta Familia (POST) |
| 20 | OUTBOUND_API | ep38 Modificación Familia (PUT) |
| 21 | OUTBOUND_API | ep41 Alta Domicilio (POST) |
| 22 | OUTBOUND_API | ep42 Modificar Domicilio (PUT) |
| 23 | OUTBOUND_API | ep44 Alta Documento (POST) |
| 24 | OUTBOUND_API | ep45 Modificar Documento (PUT) |

Cada reconciliación de subrecurso tiene **dos** destinos posibles (alta y modificación); el
paso de salida correcto se activa según qué encoló el paso `Reconcile` correspondiente.

---

## 4. Las cuatro reconciliaciones: qué es "novedad"

Cada reconciliación define **cómo se correlacionan** origen y destino (clave + normalización)
y **qué pares de campos se comparan** para decidir si hubo cambio.

### 4.1 Claves de correlación

| Rec | Clave izquierda (origen) | Norm. | Clave derecha (destino) | Norm. | Política clave nula |
|---|---|---|---|---|---|
| 3 Empleado | `personIdExternal` | trim | `fileNumber` | trim | CUARENTENA |
| 4 Familiares | `firstName;lastName` | upper | `name;lastName` | upper | CUARENTENA |
| 5 Domicilio | `addressType` | map:home=2 | `idAddressType` | trim | CUARENTENA |
| 6 Documento | `nationalId` | digits | `documentIdentifier` | digits | CUARENTENA |

Detalles que muestran el tipo de decisión involucrada:

- **Empleado** correlaciona por legajo (`personIdExternal` ↔ `fileNumber`), no por nombre.
- **Familiares** usa **clave compuesta** `nombre;apellido`: dos hermanos homónimos colapsarían
  con clave simple. Visma no expone el DNI del familiar, así que no hay mejor clave disponible.
- **Domicilio** correlaciona por **tipo de dirección**: la clave izquierda es un texto de SSFF
  (`addressType`) que se traduce con `map:home=2` al id numérico de Visma.
- **Documento** correlaciona por número de documento **normalizado a dígitos**, para que
  diferencias de formato (puntos/guiones) no rompan la correlación.
- `PoliticaNullClave = CUARENTENA` en las cuatro: si tras normalizar la clave queda nula, el
  registro no se descarta en silencio: va a cuarentena para revisión.

### 4.2 Campos comparados (deciden C2 vs C3)

| Rec | Izquierda (origen) | Derecha (destino) | Norm. |
|---|---|---|---|
| 3 | `nationalId` | `document` | digits |
| 4 | `firstName` | `name` | — |
| 4 | `lastName` | `lastName` | — |
| 5 | `Calle_principal` | `street` | — |
| 5 | `Numero_calle` | `streetNumber` | — |
| 5 | `zipCode` | `zipCode` | — |
| 6 | `nationalId` | `documentIdentifier` | digits |

Solo estos pares disparan "modificado". Todo lo demás que el transform manda (nacionalidad,
estado civil, país, etc.) **no** se compara: se reconstruye en cada
modificación (ver la advertencia de C3 en la sección 5).

### 4.3 Acciones por código de clasificación

Las cuatro reconciliaciones comparten el mismo esquema de acciones:

| Código | Significado | Acción | Destino |
|---|---|---|---|
| C1 | No existe en el destino | ENQUEUE | alta (rec3→21, rec4→37, rec5→41, rec6→44) |
| C2 | Existe y coincide (o sin campos comparados) | SKIP | — |
| C3 | Existe con diferencias | ENQUEUE | modificación (rec3→39, rec4→38, rec5→42, rec6→45) |
| C4 | Existe en destino, no reportado por origen | NO-TOCAR | — |
| C5 | Clave nula tras normalizar | CUARENTENA | — |
| C6 | Destino sin claves útiles (alta inicial) | ENQUEUE | mismo destino que C1 |
| C7 | Coincide con varias filas del destino (ambiguo) | CUARENTENA | — |

`C6` es la clave de la **primera carga**: si la consulta al destino viene vacía (tenant nuevo
o 404 interpretado como colección vacía), el motor exige que exista una acción C6 configurada
y trata todo lo del origen como alta inicial. Sin C6 el paso falla antes de clasificar.

---

## 5. Los transforms: de staging a payload

El handler `Reconcile` no arma el JSON a mano: lo construye desde `Config_TransformMappings`
(**84 mappings activos** en IF_LEGAJO). Cada fila dice: *de qué campo de staging sale*, *a qué
ruta del payload va*, y *qué transformación se le aplica*.

### 5.1 De dónde sale cada campo (procedencia)

El `NombreCampoOrigen` de un transform **no** es el path JSON del sistema de origen: es el
`NombreCampoDestino` de `Config_FieldMappings` del endpoint inbound, que a su vez sí mapea un
`JSON_Path` a una columna de staging. Ejemplos reales:

| Endpoint | Campo expuesto | Columna staging | JSON_Path de origen |
|---|---|---|---|
| ep48 SSFF | `cardType` | Value003 | `$.cardType` |
| ep48 SSFF | `nationalId` | Value005 | `$.nationalId` |
| ep30 SSFF | `nationalId` | Value021 | `$.relNationalIdNav.nationalId` |
| ep50 SSFF | `Calle_principal` | Value013 | `$.address1` |
| ep50 SSFF | `Numero_calle` | Value012 | `$.address2` |
| ep16 Visma | `idPerson` | Value007 | `$.idPerson` |
| ep43 Visma | `idDocumentType` | Value005 | `$.documentType.id` |

Esta indirección doble (JSON → staging → payload) es deliberada: desacopla el nombre técnico
del origen del nombre con el que lo consume el transform.

### 5.2 Transformaciones disponibles (tokens)

| Token | Efecto | Ejemplo en IF_LEGAJO |
|---|---|---|
| *(vacío)* | copia tal cual | `fileNumber`, `street` |
| `int` | convierte a entero | `gender`, constantes `idCountry` |
| `bool` | convierte a booleano | constantes `active`, `main` |
| `trim` | recorta espacios | `name`, `lastName` en modificación |
| `digits` | solo dígitos | claves y comparación de documento |
| `digits_dash` | dígitos y guiones (quita puntos) | `number` / `documentIdentifier` (DNI/CUIL) |
| `sfdate_mdyyyy_iso` | fecha SSFF `M/D/YYYY` → ISO | `dateOfBirth`, `hireDate`, `startDate` |
| `map:K=V,...` | traduce vocabularios fijos | `map:M=1,F=2` en modificación |
| `xlate:dominio:campo` | resuelve equivalencias vigentes del tenant | `xlate:documentType:idType`, `xlate:maritalStatus:idMaritalStatus` |
| `json` | inserta objeto JSON crudo | `aditionalAttributes` de domicilio |

Más dos mecanismos que no son tokens de campo:

- **Constantes**: `ValorConstante` + `Transformacion` (`int`/`bool`) para valores fijos como `residesAbroad=false` o `mainDocument=true`. F3 retira las cuatro constantes de nacionalidad/nacimiento del empleado; no cambia las de familiares ni el país emisor del documento.
- **Variables de contexto F3**: `{{var:nombre}}`; `{{idPerson}}` y `{{idEmployee}}` siguen como alias configurables en los mappings de subrecursos; el mapping 631 de modificación del empleado ahora usa `{{var:idPersonInicial}}`. Ya no se resuelven mediante convenciones ep16/ep21 en el motor. Token completo conserva INTEGER/STRING; token embebido permanece texto escapado.

### 5.3 Ruta destino y el guardián de arreglos

`RutaDestino` ubica el campo dentro del payload: raíz (vacío), `person`, `relative`,
`documents[]`, o la forma con **guardián** `documents[]?documentIdentifier`.

El guardián resuelve un caso real y delicado: dar de alta un **familiar sin documento**. Si el
campo guardián (`documentIdentifier`, que sale de `nationalId`) queda vacío, el bloque
`documents[]` entero se **omite** en vez de enviarse con un identificador en blanco — que es lo
que antes provocaba el rechazo `DocumentIdentifierIsRequired` de Visma.

### 5.4 Clave de consolidación y obligatoriedad

- `EsClaveConsolidacion = 1` marca el campo que agrupa varias filas de staging en **una**
  entidad de payload: `fileNumber` (rec3), `personIdExternal` (rec4), `street` (rec5),
  `documentIdentifier` (rec6).
- `EsObligatorio = 1` (solo en el alta de empleado, ep21) hace que la ausencia del campo aborte
  el payload en vez de enviarlo incompleto.

### 5.5 Mappings por destino: alta y modificación no comparten todo

En rec3 hay dos juegos separados: 17 mappings con `EndpointID_Destino = 21` (alta) y 18 con
`EndpointID_Destino = 39` (modificación). En rec4/rec5/rec6 la mayoría de los mappings tiene
`EndpointID_Destino = NULL` (aplican a cualquiera de los dos destinos de la reconciliación) y
solo unos pocos llevan destino explícito: los que identifican la fila a modificar (el `id` en
los PUT, p. ej. ep42 `id` ← `addressId`, ep45 `id` ← `documentId`).

### 5.6 Dos advertencias que explican decisiones de configuración

- **C3 reenvía el payload completo**, incluidas las constantes. Ampliar
  `Config_ReconciliacionCampos` con un par nuevo hace que cualquier diferencia en ese campo
  reenvíe también nacionalidad, estado civil, país, etc., con riesgo de pisar datos corregidos
  en Visma. Por eso la comparación de empleado se mantiene acotada a `nationalId ↔ document`.
- **La comparación no hereda las transformaciones del payload**: utiliza la normalización declarada en cada par de `Config_ReconciliacionCampos`, después `Trim` y comparación ordinal. En empleado/documento se configuró `digits`; guiones o puntos ya no bastan para disparar C3. Los pares sin normalización conservan comparación textual.

### 5.7 Nacionalidad y nacimiento: políticas F3

La migración ensayada sustituye las constantes de 625/626 (alta) y 637/694 (modificación), sin cambiar rutas de propiedades, obligatoriedad ni campos comparados:

| Destino | Origen | Transformación | Regla |
|---|---|---|---|
| `idNationality` | `ep47.nationality` (`Value007`) | `xlate:nationality:idNationality` | ARG → 1; vacío/desconocido bloquea. |
| `idCountryOfBirth` | `ep46.countryOfBirth` (`Value009`) | `xlate:country:idCountryOfBirth` | ARG → 3; equivalencia explícita vacío → 1, SIN DATOS; desconocido bloquea. |

Los cuatro mappings activan `ExigirEquivalencia=true` y `TratamientoVacio=BLOQUEAR`. La equivalencia explícita vacía de país tiene prioridad; nacionalidad no tiene default vacío ni asignación implícita de Argentina. Nacionalidad es obligatoria en alta según evidencia local. En modificación, BLOQUEAR es una protección acordada ante falta de evidencia contractual de ausencia, no una afirmación de obligatoriedad del proveedor.

Las políticas generales son LEGACY (default), OMITIR, NULL y BLOQUEAR. Ninguna elude `EsObligatorio`; cero/false no son ausencia. El builder informa campo/dominio/motivo, excluye solo la entidad inválida y continúa con las válidas, también en arrays por lote. Los guardianes se conservan.

**Ensayo inicial:** se capturaron exclusivamente 203 nacionalidades, nueve páginas desde cero, sobre copia consistente y contexto SIMULACIÓN. Se verificaron Argentina = 1, las referencias de país, idempotencia e invariantes; en esa etapa la fuente permaneció sin migrar.

**Aplicación posterior al aislado (17/11/2026):** captura propia desde Visma, lote local 785 y 203 nacionalidades, sin importar evidencia del ensayo. Tras respaldo y repetición de la migración en copia, se aplicaron esquema/configuración F3 y publicación completa de Web/Engine; `integrity_check=ok`, cero FK nuevas, 596 pruebas correctas y cero envíos de empleados. El número de lote coincide con el ensayo anterior, pero pertenece a otro archivo y a una captura independiente. Detalle y respaldos en [manual técnico §3.8.4](documentacion-tecnica.md#384-aplicación-f3-al-entorno-aislado--17112026). No equivale a UAT.

No se modifican familiares, documentos, estado civil ni comparaciones. Documentos/estado civil conservan el comportamiento LEGACY de F2.5 sin activar equivalencia estricta; desconocido conserva raw con advertencia. **C2 sigue sin salida**, aunque cambie un mapping. Las traducciones F3 se usan cuando corresponde construir C1/C3 o el alta inicial C6 configurada. Véase la [guía de Catálogos](guia-uso-catalogos.md).

### 5.8 Editor y copia de variables

En `/transforms`, **Variables de contexto** permite definir nombre, endpoint/campos de snapshot activos, parámetro de igualdad, tipo INTEGER/STRING, fallback opcional y activación. Nombre único por interfaz sin distinguir mayúsculas. El fallback admite `$` o propiedades como `$.data.id`; no SQL, scripts, arrays ni referencias entre variables. Guardar variables y guardar mappings son acciones independientes, con validación al guardar y ejecutar.

El clonado conserva endpoints referenciados, reasigna variables a la nueva interfaz y copia políticas; el clon permanece inactivo. Si falla la copia no se informa clonado completo. La baja lógica conserva variables; el borrado físico de interfaz las elimina.

---

## 6. Clasificación: el árbol de decisión del motor

Para cada grupo de origen, `ReconcileTransform` decide en este orden:

| Condición | Código |
|---|---|
| Destino sin filas útiles (colección vacía) | C6 (alta inicial; exige acción C6) |
| Clave normalizada nula | C5 (cuarentena) |
| Clave ausente en el destino | C1 (alta) |
| Clave matchea más de una fila del destino | C7 (ambiguo, cuarentena) |
| Matchea una fila y no hay campos comparados | C2 (skip) |
| Matchea una fila y no hay diferencias | C2 (skip) |
| Matchea una fila y hay diferencias | C3 (modificación) |
| Existe en destino pero no lo reportó el origen | C4 (no tocar) |

El resultado de cada evaluación queda trazado en `Log_ReconciliacionDetalle` por
`ReconciliacionID`, que es la única forma fiable de saber **qué** se reconcilió en un lote: un
lote `COMPLETADO` no garantiza que las cuatro entidades hayan pasado por su reconciliación.

---

## 7. Dependencias y orden: lo que no se ve en la tabla de pasos

- `RequiereReconciliacionID` declara que un paso necesita que otra reconciliación haya corrido
  antes en la misma interfaz. `ValidarDependencias` lo verifica al cargar: si el padre no
  precede al dependiente, la configuración es inválida. En ejecución, si el padre falló o se
  omitió, el dependiente se marca `DEPENDENCIA_OMITIDA` (no ejecuta a ciegas).
- **Variables F3:** snapshot exclusivo del lote/interfaz actuales, endpoint, tenant exacto y correlación. Tenant vacío no es comodín. Cero filas deja pendiente; varias filas (aunque tengan igual ID) o tipo inválido impiden usarlo. No usa catálogos ni MAX(LoteID).
- **Fallback F3 (capacidad general, sin configurar en IF16 actual):** evidencia tipada efímera de HTTP exitoso, registrada después de persistir el despacho, con interfaz, lotes de origen/ejecución, endpoint, correlación y tenant efectivo acreditado tras combinar auth/headers estáticos. Contradicciones impiden el fallback; no admite SIMULADO, ERROR, archivo/BD ni payloads heredados. Un reinicio exige nueva consulta, nunca rescata IDs históricos sin procedencia.
- **Collect legacy:** `{{collect:<ep>:<campo>…}}` conserva DISTINCT y el lote actual cuando se aporta. `@oreq`/`@quote` vacíos usan un centinela; consumidores sin lote conservan el último con datos. Su `@alta` puede usar una alta ENVIADA anterior. Esa ruta legacy sigue soportada, pero no es el mecanismo F3 de las tres lecturas migradas ni de los alias.
- `{{param:empleado}}` inyecta el legajo por corrida desde el disparo manual; se consume y se
  limpia al abrir el lote (`ParametrosEjecucion`). Omitirlo **no** significa "procesar todos":
  el paso falla o filtra según corresponda.

---

## 8. Simulación y trazabilidad

- En F3 un ID pendiente en SIMULACIÓN se distingue de configuración inválida: ausencia esperada → OMITIDO; ambigüedad, tipo/configuración inválidos → incidencia. En REAL, un ID pendiente también deja incidencia. No se revierte una alta confirmada ni se agregan reintentos automáticos. Los pasos independientes pueden continuar, sujetos a las guardas existentes de reconciliación; no hay replanificación general por entidad.

- El modo **SIMULACIÓN** se activa con la clave `dryRun` en `ParametrosEjecucion`: los payloads
  se construyen y se marcan `SIMULADO` en la cola, pero **no se envían**. Permite auditar qué
  haría la interfaz antes de tocar el destino. Sí puede autenticar y consultar APIs, y escribe staging/logs localmente. Desde F2.5, simular solo afecta a la cola del lote actual; no consume pendientes de otros lotes. En REAL el drenaje por endpoint puede incluir pendientes anteriores.
- Los contadores de staging (filas capturadas) y las acciones preparadas por el transform se
  muestran separados del **resultado en destino** (envíos confirmados, pendientes, errores,
  simulados): mezclarlos daba la falsa impresión de actualización realizada.
- La idempotencia se verifica por lectura: tras un alta real, la corrida siguiente clasifica la
  entidad como C2 (sin diferencias) en lugar de proponer un duplicado.

---

### 8.1 Simulación 786 y adaptación posterior

El usuario ejecutó `10000002` en SIMULACIÓN con los 23 pasos anteriores. El lote 786 terminó
COMPLETADO: 19 filas recibidas en staging, cero errores de validación y payload 1167 de alta
en ep21 SIMULADO, sin envío HTTP outbound. El snapshot ep16 contenía 15 empleados y ninguna
coincidencia para ese legajo; no se obtuvieron familiares ni domicilio de SSFF. Las lecturas
Visma de hijos quedaron omitidas por IDs pendientes; documento también tuvo una operación
omitida por `idPerson` pendiente. Esto no acredita el recorrido integral ni 19 altas.

La adaptación de 24 pasos se ensayó en copia con 20 comprobaciones locales de resolución,
aislamiento por lote/tenant, duplicados, tipos y conservación del ID inicial. Se aplicó con
respaldo, idempotencia e invariantes verificadas, sin HTTP ni nuevas corridas operativas.
Detalle y evidencia en [manual técnico §3.8.5](documentacion-tecnica.md#385-adaptación-if16-con-snapshot-posterior).
La lectura final detectó además IF16 inactiva y próxima ejecución `2026-11-18 19:39:00`,
cambios posteriores ajenos al operador de adaptación, que se preservaron. Último lote 786,
sin corridas, reservas ni cola pendientes. No se repitió la aplicación.

Una SIMULACIÓN de empleado nuevo no produce un alta real: ep53 puede seguir sin IDs y los
hijos quedar OMITIDOS. En REAL, la visibilidad tardía del proveedor también puede dejar IDs
pendientes: este ajuste no agrega espera ni reintentos de consistencia eventual. Tampoco
crea familiares/domicilio ausentes en SSFF ni cambia constantes de negocio. La prueba REAL
integral, la aceptación de payloads y la idempotencia end-to-end siguen pendientes; los
disparos REAL los realiza el usuario.

## 9. Ejemplo trazado: los lotes 734 y 735 (un legajo de prueba)

La mejor forma de ver la configuración en movimiento es seguir un mismo legajo en dos
corridas sucesivas: primero en **SIMULACIÓN** (lote 734) y después en **REAL** (lote 735),
con una tercera corrida de control (736) para verificar idempotencia. Es evidencia histórica:
ninguno de estos lotes ejecutó la adaptación actual de 24 pasos.

### 9.1 Clasificación por reconciliación (idéntica en 734 y 735)

| Rec | Entidad | Clasificación | Acción |
|---|---|---|---|
| 3 | Empleado | C2 (coincide `nationalId` ↔ `document`) | SKIP |
| 3 | Resto de la nómina del snapshot | C4 ×11 | NO-TOCAR |
| 4 | Familiares | C6 ×2 (destino sin claves útiles) | ENQUEUE alta (ep37) |
| 5 | Domicilio | C2 | SKIP |
| 6 | Documento | C2 | SKIP |
| 6 | Documento sólo en destino | C4 | NO-TOCAR |

Dos lecturas que justifican la configuración:

- **C6 ×2 en familiares**: la consulta a Visma (ep36) no devolvió claves útiles porque el
  legajo aún no tenía familiares cargados; con la acción C6 configurada, el motor trata los
  dos vínculos de SSFF como **alta inicial** y encola dos payloads de alta.
- **C4 ×11 en empleado**: el snapshot de destino (ep16) trae la nómina completa del tenant,
  mientras el origen está filtrado al legajo de prueba. Los once empleados que el origen no
  reportó caen en C4 (NO-TOCAR): es exactamente lo que permite procesar **un solo legajo**
  sin tocar al resto de la nómina.

### 9.2 Los payloads y la diferencia entre simular y enviar

| Lote | Modo | Payload | Destino | Estado | HTTP |
|---|---|---|---|---|---|
| 734 | SIMULACIÓN | 1142 | ep37 Alta Familia | SIMULADO | — |
| 734 | SIMULACIÓN | 1143 | ep37 Alta Familia | SIMULADO | — |
| 735 | REAL | 1144 | ep37 Alta Familia | ENVIADO | 200 |
| 735 | REAL | 1145 | ep37 Alta Familia | ENVIADO | 200 |

- En **734** los dos payloads se construyen y quedan `SIMULADO`: no hay entrega HTTP outbound; las lecturas de entrada sí pueden usar HTTP.
  La simulación permite auditar **qué se habría enviado**: ambos payloads llevaban
  `idEmployee` resuelto y **no llevaban bloque `documents`**, porque los familiares no tienen
  documento en SSFF y el guardián `documents[]?documentIdentifier` lo omitió.
- En **735**, con la misma clasificación, los payloads 1144 y 1145 se envían y Visma responde
  **HTTP 200 al primer intento**. El rechazo histórico `DocumentIdentifierIsRequired`
  (lote 731) no se reproduce: el guardián ya omitía el bloque vacío.
- El encabezado de ambos lotes dice `COMPLETADO` y ambos procesan **24 registros de staging**;
  lo que los distingue es el **resultado en destino**: 734 = 0/2 envíos confirmados + 2
  simulados; 735 = 2/2 envíos confirmados. El contador de staging, idéntico en los dos, no
  alcanza para diferenciar simulación de ejecución real.

### 9.3 Cierre de idempotencia: lote 736

Tras el alta real, una nueva corrida en SIMULACIÓN sobre el mismo legajo clasifica a los dos
familiares como **C2 SKIP** y genera **0 payloads**: el motor los relee del destino, los
 encuentra iguales y no propone altas duplicadas. Los registros de staging suben de 24 a 26
 porque el snapshot ahora incluye a los dos familiares creados.

Este tríptico (simular → ejecutar → re-simular) es el circuito que vuelve auditable y
 verificable la automatización, pero no proporciona rollback del destino: cada escritura real queda precedida y seguida por una lectura
 que la explica y la confirma.

---

## 10. Por qué esto es complejo (cierre)

`IF_LEGAJO` no es un "copy paste" entre dos APIs. Es un pequeño **declarative ETL con
reconciliación** donde cada una de estas dimensiones es configuración, no código:

- **Cuatro entidades** encadenadas (empleado → familiares / domicilio / documento) con
  dependencias de orden reales y snapshots separados de identidad inicial/posterior.
- **Dos sistemas con modelos incompatibles**: claves distintas, tipos numéricos vs textos,
  fechas en formatos distintos, catálogos que hay que traducir (`xlate:documentType:idType`).
- **Correlación y comparación separadas**: una clave para encontrar la fila, otro conjunto de
  pares para decidir si cambió, con normalización explícita por par.
- **Acciones por clasificación** (C1–C7) con destinos distintos para alta y modificación, más
  cuarentena y no-tocar como primeras clases.
- **Construcción de payload declarativa** con 84 mappings, constantes, placeholders de
  contexto, rutas anidadas y un guardián que omite bloques enteros cuando faltan datos.
- **Modos de ejecución** (real / simulación) y trazabilidad por reconciliación para poder
  auditar qué se hizo y por qué.

Cada línea de configuración de este documento es una decisión que alguien tomó mirando los
dos sistemas reales. Esa es, exactamente, la complejidad de automatizar el tratamiento de la
información.

---

## Anexo — Consultas para reproducir este relevamiento

Las tablas y cifras de este documento salen de consultas directas a la base del entorno
aislado; por ejemplo, el esqueleto de pasos y la matriz de transforms:

```sql
SELECT OrdenPaso, TipoPaso, EndpointID_Inbound, EndpointID_Outbound,
       ReconciliacionID, RequiereReconciliacionID, Filtro
FROM Config_InterfaceSteps
WHERE InterfaceID = 16 AND EsActivo = 1
ORDER BY OrdenPaso;

SELECT ReconciliacionID, EndpointID_Destino, CampoDestino, RutaDestino,
       EndpointIDOrigen, NombreCampoOrigen, ValorConstante, Transformacion
FROM Config_TransformMappings
WHERE InterfaceID = 16 AND EsActivo = 1
ORDER BY ReconciliacionID, EndpointID_Destino, Orden;
```
