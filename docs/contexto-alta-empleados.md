# Contexto vivo — Demo de Alta/Modificación de Empleados SAP → Visma

> **Propósito:** este archivo concentra el **estado del análisis y las decisiones** de la línea
> "empleados SAP → Visma" para que **otra sesión de Qoder u otra computadora** pueda retomar
> sin depender de la memoria del asistente (que vive fuera del repo). Es documentación
> **versionada y viva**: actualizala a medida que se resuelvan los pendientes.
>
> **Revisión documental:** 17/11/2026. **Referencia de la demo y evolución del código:** §10. El relevamiento de configuración del 12/11 no se repitió; F3 y la limpieza posterior no se desplegaron ni se aplicaron a la base aislada operativa.
> Las secciones 2–9 conservan el análisis y las pruebas del 02/11/2026; sus PIDs, activación, conteos y pendientes no describen el estado operativo actual. La referencia histórica era rama `master`, tag `integrarh` (→ `59164ae`). No ejecutar sus semillas o comandos como procedimiento vigente.

---

## 1. Cómo retomar el proyecto en otra PC / sesión

1. Seguir **README §17 "Llevar el proyecto a otra computadora"** (requisitos, qué no viaja por git,
   provisión de la base, cifrado/DPAPI).
2. Leer **este documento** para el estado del análisis de la demo de empleados.
3. Leer primero §10 y luego el [análisis de escenarios por subrecurso](escenarios-integracion-rrhh.md), que distingue propuestas de configuración efectiva.
4. Estado general del producto y pendientes: `docs/documentacion-tecnica.md` (§9 pendientes, §10 ruta SaaS).
5. **Ojo:** las memorias de Qoder y el transcript de chat **NO** viajan con la carpeta; este `.md`
   es el reemplazo duradero de ese contexto.

---

## 2. Terminología de aislamiento (decidida)

Tres niveles, de arriba hacia abajo. **No reusar "tenant" para el nivel genérico.**

- **Cliente** = cuenta / organización SaaS. Nivel de login y facturación (lo que el usuario elige al entrar).
- **Entorno / Instalación** = la **celda aislada** con su propia base (producción, sandbox, dev).
- **Tenant** = queda **reservado y solo aplica a Visma**: `Config_Tenants` claveado por `AuthID`,
  es una unidad de negocio/credencial **dentro** de un Entorno. No todos los sistemas exponen este concepto.

## 3. Estrategia de publicación (SaaS)

> Propuesta histórica, no producto SaaS implementado. La marca visible IntegraRH ya se aplicó a esta aplicación; los internos IntegraRH se conservan (§10). Disponibilidad de marca y plazos no fueron revalidados.

- **Ruta A (elegada conceptualmente):** una **celda por cliente** (Web+Engine aislados + una base
  **SQLCipher** por cliente), con un *front-door* global para login/selector de Cliente. Conserva el
  cifrado at-rest. **No** requiere `tenant_id` en todas las tablas.
- **Ruta B (descartada por ahora):** base compartida con `tenant_id` en todas partes + Postgres + cuotas. Meses.
- **Baseline actual congelado** con tag `integrarh`. La próxima línea es un **proyecto nuevo aparte**
  llamado **`IntegraRH`** (marca de la consultora **BlatoRH**, partner SAP de RRHH; nombre verificado
  disponible en INTI). El **rename de internos** (namespaces, solución, ensamblados, tablas, `.db`,
  prefijos `IntegraRH__*`) se hará limpio en el proyecto nuevo, **no** sobre este baseline.

---

## 4. La demo: objetivo y estado actual

**Objetivo:** obtener empleados de **SAP SuccessFactors Sandbox** (`apisalesdemo8`, AuthID 4) y pasarlos a
**Visma** (tenant demo **3710**, AuthID 6 "Visma Latam"), **identificando automáticamente** qué empleado de
SAP **no está** en Visma para decidir llamar al alta (o a la modificación). A futuro esto es una interface automatizada.

### 4.1 Interface existente #6 `Empleados Visma BlatoRH Demo` (activa en la base principal)

Pasos actuales:
- Paso 1 `INBOUND` ep **4** (SAP `EmpEmployment SinExpand`).
- Paso 2 `INBOUND` ep **16** (Visma `Consulta de Colaboradores` = `search-engines/employees`, TenantId **3710**).
- Paso 3 `CONSOLIDATE_TRANSFORM` → **sin handler ni destino**.
- Paso 4 `OUTBOUND_API` → **sin endpoint**.

Es decir: **ya ingiere los dos conjuntos** (SAP + Visma). Falta el corazón (transform de anti-join) y el endpoint de alta.

### 4.2 Endpoints relevantes (base principal)

| ID | Sistema | Qué | AuthID | Notas |
|---|---|---|---|---|
| 4 | SAP_SF_SBX | `EmpEmployment` (GET) | 4 | `personIdExternal`, `userId`, `startDate` |
| 8 | SAP_SF_SBX | `PerPersonal` (GET) | 4 | datos personales |
| 9 | SAP_SF_SBX | `PerPerson` (GET) | 4 | nombre, `gender`, `birthDate` |
| 10 | SAP_SF_SBX | `PerNationalId` (GET) | 4 | **documento** (`nationalId`) |
| 12 | SAP_SF_SBX | `EmpJob` (GET) | 4 | posición / hire |
| 16 | Visma Empleados | `Consulta de Colaboradores` (GET `search-engines/employees`) | 6 | devuelve `document`, `name`, `active`, `IdEmployee` |
| (por crear) | Visma | **Alta** `POST /person/api/basic-employees` | 6 | ver §7 |

### 4.3 El problema de la clave (evidencia real)

- **SAP** `personIdExternal`/`userId` = `dowens`, `41000010` (usuario/legacy). **NO es documento.**
- **Visma** `document` = `27-24130689-0`, `10225556` (CI/DNI, formato uruguayo con guiones/dígito verificador).
- ⇒ `personIdExternal` **jamás** iguala a `document`. El anti-join entre esas dos marcaría **todos** como nuevos. **Descartado.**
- **Único identificador compartido real = el documento nacional**: SAP lo tiene en **`PerNationalId` (ep10)**,
  no en `EmpEmployment`. Visma en `document` (ep16) y en el alta como `documents[].number`.

**Regla de correlación adoptada:**
- **Clave primaria:** documento **normalizado a dígitos** (`27-24130689-0` → `2724130689`) → `PerNationalId.nationalId` ↔ `document`.
- **Idempotencia:** al alta, **sellar** `personIdExternal` de SAP en un atributo propio de Visma
  (p. ej. `additionalAttributes.codigoSap`; **no** usar `IdEmployee`, que Visma reserva para su id interno).
- **Tenant-scoped:** la clave solo es única dentro de un tenant (X-Tenant-Id 3710).

### 4.4 Fuente del documento en SAP — VERIFICADO en vivo (2026-11-02)

Extracción real desde `apisalesdemo8` (AuthID 4, **BASIC** `base64(user:pass)`) confirma que el documento
**sí se puede traer hoy** con endpoints ya configurados:

- **`PerNationalId` (ep10)** → `$.nationalId` = el documento; además `$.personIdExternal`, `$.country` (ISO3),
  `$.cardType`, `$.isPrimary`. Devolvió **943 filas** en el sandbox.
- **Varias filas por persona** (ej. `103310`: `DNI 73.412.220` con `isPrimary=False` + `cuil 20-07341220-0`
  con `isPrimary=True`). El transform debe **quedarse con una** por `personIdExternal` (regla: `isPrimary=True`,
  y para AR priorizar `cardType='cuil'` porque Visma AR usa DNI/CUIL).
- **Nombre/sexo/estado civil** viven en **`PerPersonal` (ep8)** (`firstName`,`lastName`,`gender`,`maritalStatus`),
  **NO** en `PerPerson`. `PerPerson` (ep9) solo da `dateOfBirth` y `countryOfBirth` top-level (los nombres por
  `personalInfoNav` vienen vacíos en este modelo). → la cadena de consolidación es **ep9 ⊕ ep8 ⊕ ep10** por `personIdExternal`.
- **⚠️ Fechas OData de SF:** el staging guarda el **envoltorio JSON de .NET** `/Date(1743465600000)/`
  (milisegundos UTC desde el epoch), **no** `MM/DD/YYYY`. Verificado sobre el lote 639: el 100 % de las fechas
  no vacías llegan así (ep9 `dateOfBirth` 1460/1460, ep4 `startDate` 1353/1353, ep8 `startDate` 1482/1482);
  **cero** filas `MM/DD/YYYY`.
  El token `sfdate_mdyyyy_iso` acepta **ambos** (envoltorio primero, luego `MM/DD/YYYY` — mes/día, no día/mes).
- **⚠️ DNI vs CUIL no comparten el núcleo** de forma limpia en datos de prueba (`73.412.220` vs `07341220`).
  Decisión: correlar por el **`number` tal como se guarda** (el documento `isPrimary`), no por núcleo DNI derivado.

**Cruce Visma↔SAP (hallazgo):** los 6 `document` del tenant 3710 **NO** aparecen en `PerNationalId` → en el
sandbox son **poblaciones independientes**; el anti-join clasificaría **todo SAP como C1 (nuevo)**. Aceptable
para la demo (basta elegir un SAP real y darle alta).

**Ejemplo E2E ejecutado (empleado real `103310`):**

| campo | origen SAP | valor enviado | resultado Visma |
|---|---|---|---|
| fileNumber | personIdExternal | 103310 | fileNumber 103310 |
| name/lastName | PerPersonal | MAX / POWERS | MAX POWERS |
| dateOfBirth | PerPerson (05/12/1956) | 1956-12-05 | creado |
| documents[].number | PerNationalId primary (cuil) | 20-07341220-0 | document 20-07341220-0 |
| hireDate | EmpEmployment startDate | 2025-11-03 | creado |
| idType / idOrganizationModel | catálogo | 5 / 3 | OK |

→ **`HTTP 200`, `idPerson=2196`** creado y dejado a propósito. El search pasó **6→8** y ya contiene
`20-07341220-0`, así que en la próxima corrida 103310 es **C2 (existe)** y **no se re-crea**.

---

## 5. Modelo de correlación entre pasos (la primitiva — **implementada**, ver §8)

### 5.1 Qué existe hoy (tres nociones de clave)

| Concepto | Dónde | Qué hace | Tipo |
|---|---|---|---|
| `EsClaveNegocio` | `Config_FieldMappings` | Dedup **temporal** (¿cambió vs corrida anterior del MISMO endpoint?); obligatorio si `ModoIncremental` | vertical/tiempo |
| `EsClaveConsolidacion` | `Config_TransformMappings` | Merge **N:1** (une filas de varios endpoints en una entidad, mismo lote, por nombre+valor) | vertical/entre endpoints |
| `Filtro` | `Config_InterfaceSteps` | Predicado sobre campos **propios** (`= != ~= < <= > >= in`; ausente = vacío) | unario |

**Hueco:** nada expresa **correlación horizontal** ("¿esta entidad del paso A existe en el conjunto del paso B?")
ni clasifica nuevo/modificado/ausente. Por eso `StagingToJson` **no puede** hacer anti-join → hace falta un
`ITransformStep` custom (o una generalización declarativa).

### 5.2 Catálogo de instancias (C1–C16)

> Catálogo conceptual histórico, no dieciséis ramas implementadas. La **C6 actual significa derecha sin claves útiles**, no duplicado izquierdo. C8–C16 describen preocupaciones de diseño; véase §10 y el manual técnico.

A = origen (SAP), B = destino (Visma), correlacionados por la clave.

- **C1** `a∈A, a∉B` → **NUEVO** → alta.
- **C2** `a∈A, a∈B`, campos iguales → **SIN CAMBIO** → omitir.
- **C3** `a∈A, a∈B`, campos difieren → **MODIFICADO** → update.
- **C4** `b∈B, b∉A` → **AUSENTE EN ORIGEN** → **default NO-TOCAR** (riesgo reverse-sweep, ver pitfall de tenants).
- **C5** clave null/vacía en A → **cuarentena**, nunca alta.
- **C6** clave duplicada dentro de A → dedup/consolidar antes.
- **C7** `a` matchea >1 en B → **ambiguo** → cuarentena + log.
- **C8** N:1 dentro de A (varios endpoints SAP por persona) → consolidar por `EsClaveConsolidacion` antes de correlacionar.
- **C9** 1:N (una persona SAP = varios colaboradores Visma) → dato sucio → cuarentena.
- **C10** formato distinto de la misma identidad → **normalizar** antes de comparar.
- **C11** sin clave natural compartida → puente (PerNationalId) o código sellado.
- **C12** clave única solo dentro de un tenant → correlación **tenant-scoped**.
- **C13** registro inactivo en B (`active=false`) → ¿existe = está? puede requerir reactivación, no alta.
- **C14** B se **re-lee cada corrida** (estado actual, no staging del lote pasado) → costo de traer todos los colaboradores (hoy ~625).
- **C15** idempotencia de la alta: si esta corrida creó y aún no lo ve en B (consistencia eventual) → riesgo de doble alta.
- **C16** fallo parcial: las altas ok deben quedar correlacionables la próxima (por eso el **sellado** importa).

### 5.3 Propuesta de primitiva declarativa ("relación de filtro")

**Clave de Correlación (EntityKey)** = identidad declarada, normalizada y tenant-scoped, con cadena de
fallback, que relaciona unívocamente registros entre pasos. Configurable por paso de reconciliación:
- izquierda (endpoint/campo), derecha (endpoint/campo), normalización (`digits`/`upper`/`trim`/`regex`),
  fallback, operador de relación (`=`, `~=`, y nuevos **`in`/`notin`** contra el conjunto de claves del otro paso),
  política null, matriz de acción (nuevo→alta, modificado→update, ausente→no-tocar, ambiguo→cuarentena).

### 5.4 Enrutamiento C1 vs C3 — **decidido: Opción A**

**Una sola interface**, el transform clasifica y enruta; **dos pasos `OUTBOUND_API`** (uno por destino).
Fundamento mecánico: el paso `OUTBOUND_API` drena **exactamente un** `EndpointID_Outbound`
(`DispatchAsync`→`GetPendingOutboundAsync(endpointIDDestino)`), pero el transform puede encolar a **cualquier**
`endpointIdDestino`. Por eso se necesitan dos pasos outbound.

- Se descartó la Opción B (dos interfaces) porque **ambas deberían recalcular la misma reconciliación**
  (doble ingest) y con **snapshots distintos** → carrera (un registro podría verse C1 en una y C3 en la otra).
- **C3/Update arranca desactivado**: el paso OUTBOUND de update se deja `EsActivo=0` hasta tener el contrato
  del endpoint de actualización. El transform ya encola a ambos; al activar el paso, funciona.
- **Campos de comparación ≠ clave**: para distinguir C2 de C3 hace falta una **segunda lista** (campos de estado
  que definen "modificado"), distinta de la `EntityKey`.

---

## 6. Ambiente de prueba AISLADO (registro histórico)

Instancia dedicada sobre una **copia local** de la base. Esto separa los datos locales del entorno principal, pero **no aísla las APIs remotas ni convierte la ejecución en simulación**.

> Los procesos y procedimientos siguientes son evidencia del 02/11, no instrucciones actuales. El arranque habitual es `subir-aislado.bat` (§10); no reutilizar PIDs, republicar DLL ni reaplicar semillas históricas. Desactivar programación no resuelve el descubrimiento automático de novedades.

| Rol | Proceso | Puerto / Base |
|---|---|---|
| Web principal | 22860 (via `dotnet run` 7660) | `https://localhost:53010` · `integrarh.db` |
| Engine principal | 6136 | `integrarh.db` |
| **Engine dedicado** | 11012 | `deploy\engine-alta\integrarh-alta-test.db` (copia de trabajo) |
| **Web dedicado** | 24328 | `https://localhost:53020` (http 53021 redirige a https) · **misma base** del Engine dedicado |

- **Copia:** `src\IntegraRH.Engine\integrarh-alta-test.db` (hecha con `VACUUM INTO`; gitignoreada por `*.db`).
  **Desde 2026-11-02 el trabajo corre sobre `deploy\engine-alta\`**: un folder con el `bin` del Engine + los
  `IntegraRH.*.dll` recompilados + esa base. Se hizo así porque el Engine principal (6136) **tiene bloqueados**
  los DLL de `src\IntegraRH.Engine\bin\Debug\net8.0` y no se los puede sobrescribir.
- **En la copia:** todas las interfaces `EsActivo=0`; creada la interface **#8 `ALTA_TEST_Empleados`** (`EsActivo=0`, `MINUTOS`/15).
- **Prueba de aislamiento:** el Engine dedicado reporta *"No hay interfaces pendientes disponibles"* (leyó la copia apagada);
  la base principal sigue con #6 activa intacta.
- **Levantar el dedicado** (si hay que reiniciarlo):
  ```powershell
  # 1) Recompilar sin pisar el bin bloqueado por el Engine principal
  dotnet build src\IntegraRH.Engine\IntegraRH.Engine.csproj -c Debug `
    "-p:BaseOutputPath=c:/Proyectos/API Integrator/IntegraRH/buildcheck/bin"
  # 2) Copiar los DLL frescos al folder de despliegue (deja de llamarse bin\Debug\net8.0: es "binDebug")
  Copy-Item buildcheck\binDebug\net8.0\IntegraRH.*.dll deploy\engine-alta\ -Force
  # 3) Arrancar el Engine dedicado sobre la copia de trabajo
  $env:DOTNET_ENVIRONMENT='Development'
  $env:IntegraRH__DatabasePath='C:\Proyectos\API Integrator\IntegraRH\deploy\engine-alta\integrarh-alta-test.db'
  Start-Process dotnet -ArgumentList 'IntegraRH.Engine.dll' `
    -WorkingDirectory 'C:\Proyectos\API Integrator\IntegraRH\deploy\engine-alta' -WindowStyle Hidden
  ```
  **Verificar que está vivo:** `Get-CimInstance Win32_Process -Filter "Name='dotnet.exe'" | Where-Object { $_.CommandLine -like '*IntegraRH.Engine.dll*' }`.
- **Levantar el Web dedicado** (misma idea: folder propio porque el Web principal bloquea su `bin`):
  ```powershell
  dotnet build src\IntegraRH.Web\IntegraRH.Web.csproj -c Debug `
    "-p:BaseOutputPath=c:/Proyectos/API Integrator/IntegraRH/buildcheck/bin"
  Copy-Item src\IntegraRH.Web\bin\Debug\net8.0 deploy\web-alta -Recurse -Force
  Copy-Item buildcheck\binDebug\net8.0\IntegraRH.*.dll deploy\web-alta\ -Force
  $env:ASPNETCORE_ENVIRONMENT='Development'
  $env:IntegraRH__DatabasePath='C:\Proyectos\API Integrator\IntegraRH\deploy\engine-alta\integrarh-alta-test.db'
  Start-Process dotnet -ArgumentList 'IntegraRH.Web.dll','--urls','https://localhost:53020;http://localhost:53021' `
    -WorkingDirectory 'C:\Proyectos\API Integrator\IntegraRH\deploy\web-alta' -WindowStyle Hidden
  ```
  Apuntando a la **misma base** que el Engine dedicado (SQLite lo soporta). El certificado dev es auto-firmado:
  hay que aceptarlo en el navegador; `curl.exe -sk https://localhost:53020/interfaces` valida del lado servidor.
- **Dónde se ve cada cosa:** `/interfaces` (pasos, `TenantId`, `TransformHandler`, columna **Filtro**),
  `/transforms` (las 19 filas del body del alta, ahora con columnas **Valor constante** y **Transformación**;
  el selector de interfaz también muestra las inactivas con sufijo *· inactiva*), `/endpoints`, `/mappings`,
  `/logs/{lote}` (embudo Entrada/Salida/Descartados del paso `TRANSFORM_Reconcile`).
  **La matriz de reconciliación no tiene pantalla** (ver §8.3).
- **Bajar el aislado:** `Stop-Process -Id <PID del dedicado>` (nunca 6136). El principal no se toca.
- **Aplicar/reaplicar la semilla de la #8:** `sqlite3.exe <base> ".read sandbox\seed-alta-test.sql"`
  (los `ALTER TABLE` fallan si ya corrió una segunda vez; se toleran). **Hay que detener el Engine antes**,
  si no la base está bloqueada para escritura.
- **Disparo controlado:** el Engine **no tiene** comando "correr una interface una vez" (solo `autoconfig`/`fields`).
  La pipeline corre por el scheduler o por "Ejecutar ahora" del Web (que pone `ProximaEjecucion=NULL`).
  En la demo: **correr una vez y desactivar** para evitar altas repetidas (aunque el anti-join da idempotencia natural, ver C15).
- **Utilidades SQL de la corrida** (todas contra la copia; `.\sqlite3.exe "deploy\engine-alta\integrarh-alta-test.db" ".read sandbox\<archivo>"`):
  - `state-alta.sql` → foto completa: #8 y sus 7 pasos (con `Filtro`), reconciliación/acciones/mapeos,
    cola del ep21 y snapshot ep16 por lote. Sirve para verificar sin abrir el Web.
  - `find-candidatos.sql` → anti-join ep10 (documento primario) vs ep16 (`document`) tomando **el último
    lote por endpoint** (no hay que editar el `LoteID` a mano): lista los empleados de SAP que todavía
    no están en Visma, o sea los candidatos reales a C1.
  - `armar-test-alta.sql` → deja la #8 lista para una corrida controlada: 7 pasos encendidos, `Filtro`
    fijado a **un solo** `personIdExternal` y la interface **apagada** (encenderla es el disparador).
    Se edita el número de empleado en el `UPDATE` del paso 6.

---

## 7. Contrato de alta en Visma (`basic-employees`)

- **`POST https://apim.vismalatam.com/person/api/basic-employees`** · **AuthID 6** (mismo host/token que la consulta).
- **Headers:** `Content-Type: application/json`; **`X-Tenant-Id`** (obligatorio) → lo inyecta el motor desde el
  `TenantId` del paso (**3710**), **no** se pone en headers del endpoint.
- **Body (primer nivel):** `fileNumber, name, secondName, lastName, secondLastName, dateOfBirth,
  idCountryOfBirth, idNationality, residesAbroad, idMaritalStatus, gender, idDisability, disabilityPension,
  educationLevelId, hireDate, terminationDate, idTerminationCause, idTerminationSubCause, active, idOrganizationModel`.
- **Body (segundo nivel):** `documents[] = { idType, number, main, idCountry }`.

### Regla de obligatoriedad (DECIDIDA)

> **Todos los campos de PRIMER NIVEL se toman como obligatorios; los de SEGUNDO NIVEL (`documents[]` y sus
> hijos) son la excepción** (se tratan como "expand"). **Salvedad confirmada:** igual **poblamos `documents[]`**
> porque su `number` es la **clave del anti-join** (y `idType`/`idCountry`/`main` lo acompañan).

**Confirmada empíricamente (2026-11-02, lotes 643 vs 644 sobre el mismo empleado):** la regla no es solo
criterio nuestro. `hireDate` **no** figura entre los `##...IsRequired##` del validador, pero mandarlo como
`null` devuelve `HTTP 500` con
`##Employee## Pablo Roemmers: ##SqlDateTime overflow. Must be between 1/1/1753 12:00:00 AM and 12/31/9999 11:59:59 PM.##`
— Visma acepta el body, traduce el `null` a `DateTime.MinValue` y **estalla en persistencia**, no en validación.
O sea: el campo obligatorio "de verdad" no es el que el validador señala, es **el que no admite null**.

⚠️ **Trampa asociada:** apagar un paso `INBOUND` **no** elimina el campo del payload. `EntidadJsonBuilder.AsignarEnRuta`
asigna sin filtro de nulo (`nodo[campo] = valor`), así que un origen ausente serializa **`"hireDate": null`**
(verificado leyendo el payload encolado, `OutboundID=1021`). Para que el campo no salga hay que desactivar su
**mapping** en `/transforms`, no el inbound. Y para que salga con valor hay que dejar el inbound encendido.

### Headers que exige el POST (VERIFICADO)

`Authorization: Bearer <token>` **+** `Ocp-Apim-Subscription-Key: <SubscriptionKey de AuthID 6>` **+**
`X-Tenant-Id: 3710` **+** `Content-Type: application/json`. **Sin la subscription key → 401/403** (APIM). El motor
ya inyecta los tres (auth + `SubscriptionKey` de `Config_AuthParams` + tenant del paso).

### Hallazgos del descubrimiento (RESUELTO 2026-11-02, POST real en tenant 3710)

El validador de Visma es **secuencial** (devuelve un `##Clave##` a la vez). Orden de exigencia observado y
códigos **válidos** para el tenant 3710:

- **Obligatorios de primer nivel** (si faltan → `##...IsRequired##`): `name`, `lastName`, `dateOfBirth`,
  `idNationality`, y el `documents[]` (pide `##IdCountryDocumentIsRequired##`).
- **Validados contra catálogo** (valor inválido → `##...NotExists##`):
  - `documents[].idType` → **`5` funciona** (`1..4` = `DocumentTypeNotExists`).
  - `idOrganizationModel` → **`3` funciona** (`1` y `2` = `IdOrganizationModelNotExists`).
- **NO validados por valor** (pasaron con placeholder `1`, solo se exige presencia+tipo entero):
  `idCountryOfBirth`, `idNationality`, `idMaritalStatus`, `idDisability`, `educationLevelId`, `documents[].idCountry`.
  ⚠️ Para el transform real conviene mandar **códigos correctos** igual (aunque pasen), o mapearlos desde SAP.
- **Obligatorios silenciosos** (el validador NO los señala con `##...IsRequired##`, pero un `null` revienta en
  persistencia con `HTTP 500`): `hireDate`, verificado por A/B en el mismo empleado (lotes 643/644, §8.2).
  Presencia + tipo no alcanzan: tiene que venir **valor real**.
- **Formatos aceptados:** fechas `"yyyy-MM-ddTHH:mm:ss"` (Visma las devuelve en `...Z`); `gender` `"M"`.
- **Alta con `active=true`** NO exigió `terminationDate`/`idTerminationCause/SubCause` (quedan para C13/bajas).

**Respuesta de éxito:** `HTTP 200` con el **`idPerson` creado como body plano** (p. ej. `2195`).

**Dummy dejado a propósito (para la prueba de update C3):**

| campo | valor |
|---|---|
| `idPerson` (id Visma) | **2195** |
| `fileNumber` | 990001 |
| `documents[].number` (clave) | **99000111** |
| `documents[].idType` / `idCountry` | 5 / 1 |
| `idOrganizationModel` | 3 |
| nombre | SAPTEST ALTA · active true |

- Detalle individual: `GET /person/api/employees/{idPerson}` (devuelve startDate/endDate/educationLevelId…).
- **Idempotencia demostrada:** tras el alta, `GET …/search-engines/employees` pasó de 6→**7** y ya contiene
  `document 99000111` → la próxima corrida lo clasifica **C2 (existe)** y **no vuelve a crearlo**.
- **Nota:** Visma autogeneró `expectedEndDate ≈ hireDate+3m` (período de prueba) al crear.

---

## 8. Primitiva implementada + E2E verificado (2026-11-02)

### 8.1 Qué se construyó

**`ReconcileTransform`** (`HandlerName = 'Reconcile'`) en `src\IntegraRH.Engine\Orchestration\`: primitiva
de reconciliación declarativa. La descripción siguiente corresponde al diseño inicial; actualmente existen convenciones explícitas de resolución de IDs SAP/Visma (§10). Pasos históricos:

1. Lee la config del paso (`Config_Reconciliaciones` por `InterfaceID`, `EsActivo=1`).
2. **Derecha** (estado actual del destino): construye `claveNormalizada → filas`, acotada por el
   `TenantId` **del paso** (`ctx.TenantPaso`, nuevo en `IntegrationContext`; si es `NULL` no acota).
3. **Izquierda** (candidatos): consolida por `EsClaveConsolidacion` de `Config_TransformMappings` (igual que
   `StagingToJson`), desempata múltiples filas del endpoint de clave con
   `CampoPreferencia_Izquierda == ValorPreferencia_Izquierda` (comparación **`OrdinalIgnoreCase` + Trim**:
   en SAP el valor real es `True`, no `true`), clasifica **C1/C2/C3/C5/C7** y encola según
   `Config_ReconciliacionAcciones` (`ENQUEUE`/`SKIP`/`CUARENTENA`/`NOTOUCH`).
4. `Filtro` del paso = guarda de volumen (se evalúa sobre los campos de la entidad, por `FiltroCondiciones`).

Soporte nuevo: **`EntidadJsonBuilder`** (constantes tipadas `bool`/`int`/`number`/`json`, segmentos de arreglo
`documents[]`, transformaciones) y **`Normalizacion`** (`digits`/`upper`/`trim`, `sfdate_mdyyyy_iso`).
`StagingToJsonTransform` fue refactorizado para usar el mismo builder (comportamiento anterior intacto).

**Esquema:** 3 tablas nuevas (`Config_Reconciliaciones`, `Config_ReconciliacionAcciones`,
`Config_ReconciliacionCampos`) + 2 columnas en `Config_TransformMappings` (`ValorConstante`, `Transformacion`).
Semilla de la demo: `sandbox\seed-alta-test.sql`.

**Embudo observable (2026-11-02):** el transform de reconciliación no ingesta, así que su `Entrada`/`Salida`
dejaba una diferencia invisible en el Monitor (había que leer la consola del Engine para saber dónde habían
parado las entidades). Ahora el paso persiste su propio desglose:

- `StepResult` pasó a tener `RegistrosNuevos` / `RegistrosModificados` / `RegistrosSinCambios` / `ResumenPaso`
  (todos `nullable`: un handler que no reporta desglose no pisa lo que traiga la auditoría de ingesta).
- `Orchestrator.ExecuteTransformAsync` los reenvía a `IExecutionLogger.FinalizarPasoAsync`, que los vuelca en
  `Log_ExecutionSteps`. El mapeo de clases: **C1→Nuevos**, **C3→Modificados**, **omitidas**
  (C2 / `SKIP` / `NOTOUCH` / clase sin acción)→**SinCambios**.
- `SqliteRepository.UpdateStepLogAsync` **anexa** el resumen al `ContextoPayload` (`CASE ... || ' | ' || ...`)
  en lugar de pisarlo, así sobrevive el `Handler: …; EndpointID destino: …` que se escribió al abrir el paso.
- Invariante: `Entrada = Salida + Descartados + SinCambios + Cuarentena`. La **cuarentena** y los
  **C4** (claves que solo existen en el destino) no tienen columna propia y viajan en el resumen, p. ej.
  `[C1:1, C2:1] encolados 1; omitidas 1; cuarentena 2; C4(no-tocar) 0`.
- `/logs/{lote}` documenta la cuenta en la leyenda y el detalle completo queda accesible en el `title` de la
  celda Detalle.

**Fix asociado — `Duracion_Ms` negativa:** las 6 sentencias de cierre del log (`Log_ExecutionBatches.TiempoTotal_Ms`,
`Log_ExecutionSteps.Duracion_Ms`, `Log_PaginacionInbound.Duracion_Ms` y las 3 equivalentes del barrido de lotes
huérfanos) calculaban la duración con `julianday('now')`. SQLite resuelve `'now'` con resolución de **un segundo**,
mientras `FechaInicio` lo escribe .NET con milisegundos ⇒ en pasos instantáneos la diferencia daba negativo (por
eso el `OUTBOUND_DISPATCH` del lote 639 mostraba `−8 ms`). Hoy el UPDATE usa `@FechaFin` — la hora con ms que el
`ExecutionLogger` ya ponía en el objeto, con fallback a `datetime('now')` si no vino— y `MAX(0, …)` como red de
seguridad. Los dos fragmentos están centralizados en `SqlFechaFin` / `SqlDuracionMs` para que las 6 sentencias no
driften. Tests: `DuracionLogTests` (3).

> Detalle del fix: `Microsoft.Data.Sqlite` **no** tolera parámetros sin bindear; al pasar a `@FechaFin` el barrido
> de huérfanos (que usa objetos anónimos de parámetros) rompió `LotesHuerfanosTests` hasta agregar `FechaFin` a los
> tres. Es la razón por la que el fix se corrió contra la suite completa, no solo contra el test nuevo.

### 8.2 Corrida real (copia aislada, interface #8, tenant 3710)

Se eligió **`personIdExternal=103308` (Ariel Mendez)** porque tiene **dos** filas en `PerNationalId`
(`DNI 25.963.262` `isPrimary=False` + `CUIL 20-25963262-6` `isPrimary=True`) y su CUIL **no** estaba en Visma:
pone a prueba el desempate por preferencia además del anti-join.

| lote | resultado |
|---|---|
| 636 | solo inbounds (transform apagado) → staging 1509 ep9 / 1482 ep8 / 943 ep10 / 1353 ep4 / **8** ep16 |
| 637 | `TRANSFORM_Reconcile` **EXITO**: `1509 entidades izquierda; 1 encolados; descartadas 1508; [C1:1]; C4=8` |
| — | payload generado (`OutboundID=1020`): `fileNumber=103308`, `name/lastName=Ariel/Mendez`, `gender=M`, `dateOfBirth=1976-09-18T00:00:00`, `hireDate=2025-04-01T00:00:00`, `active=true`(bool), `idOrganizationModel=3`(number), `documents[0]={idType:5, number:"20-25963262-6", main:true, idCountry:1}` → **el CUIL, no el DNI** ✅ |
| — | dispatch con solo el paso 7 activo → **`HTTP 200`, `idPerson=2197`**, estado `ENVIADO` |
| 639 | re-corrida completa (inbounds + transform con el mismo filtro) → `0 encolados; omitidas 1; [C2:1]` → **idempotencia demostrada** |
| 639 | snapshot Visma (ep16) pasó de **8 → 9** empleados y contiene `103308 / 20-25963262-6 / 2197` |
| 640 | corrida de **control del desglose** (filtro puesto a propósito en `103308`, que ya está en Visma ⇒ C2 ⇒ no genera alta real): paso 60 `1509 → 0`, `Descart 1508`, **Nuevos 0 / Modificados 0 / SinCambios 1** y Detalle `Handler: Reconcile; EndpointID destino:  \| [C2:1] encolados 0; omitidas 1; cuarentena 0; C4(no-tocar) 8` → la cuenta cierra en pantalla (`1509 = 0 + 1508 + 1`) sin leer la consola |
| 641 | corrida espontánea del scheduler **antes** de apagar la #8 en la tanda del desglose (filtro aún en `103308`): `[C2:1] encolados 0`, 0 despachados → inocua. Las `FechaInicio/FechaFin` del log están en **UTC** (19:15 Z = 16:15 local), fuente de confusión al ordenar lotes |
| 642 | **A/B del paso 4 apagado** (paso 7 apagado para no despachar): el transform clasificó `[C1:1] encolados 1; C4=9` y el payload `OutboundID=1021` salió con **`"hireDate":null`** → el inbound apagado no borra el campo, lo manda nulo |
| 643 | **dispatch real del 1021** (mismo empleado, `hireDate:null`) → **`HTTP 500`** `##Employee## Pablo Roemmers: ##SqlDateTime overflow…##`. El resultado se guardó como `OutboundID=1022` en estado `REINTENTO`; se canceló a mano (`CANCELADO`) porque el 500 es determinístico. Importante: el POST fallido **no creó nada a medias** — el lote siguiente volvió a ver 103305 como C1 |
| 644 | **contraste**: único cambio = paso 4 encendido (`hireDate` con valor real) → payload `OutboundID=1023` → **`HTTP 200`, `idPerson=2202`**, estado `ENVIADO` |
| 645 | re-corrida sobre 103305 ya creado → `[C2:1] encolados 0; omitidas 1`, **no duplicó el alta**; snapshot ep16 **9 → 10** empleados |

> Nota sobre la evidencia en BD: el `OutboundID=1020` (alta de 103308) **ya no está** en `Outbound_PayloadQueue`
> (la cola salta de 1019 a 1021); la corrida queda documentada en `Log_ExecutionSteps`. Motivo no investigado.
> Los payloads del A/B (**1022 `CANCELADO` / 1023 `ENVIADO`**) sí se dejaron en la copia como evidencia.

### 8.3 Pendientes de esta línea

> Lista del 02/11. No trasladar a IF16: el update y una lista comparada ya están configurados allí. El pendiente actual es ampliar y validar esa lista (§10), no crear por primera vez el mecanismo C3.

1. **UI de configuración de la primitiva**: sigue sin pantalla (`Config_Reconciliaciones`,
   `...Acciones`, `...Campos`); hoy la #8 se sembró por SQL (`sandbox\seed-alta-test.sql`).
   ✅ **Arreglado de paso (2026-11-02):** `/transforms` mostraba y guardaba solo
   `CampoDestino/Endpoint/Campo/Clave/Ruta/Orden`, y `SaveTransformMappingsAsync` hacía
   `DELETE`+`INSERT` **sin** `ValorConstante`/`Transformacion` → editar y guardar desde la UI
   **destruía silenciosamente** las 10 constantes tipadas y las conversiones de fecha de la #8.
   Ahora la grilla tiene ambas columnas (con `datalist` de tokens), el guardado las reescribe y
   `/transforms` también lista interfaces inactivas. Test de regresión:
   `SaveTransformMappings_Preserva_ConstantesYTransformaciones`.
2. **C3/update**: crear el endpoint de actualización y activar el segundo paso `OUTBOUND_API`
   (hoy la acción C3 está `EsActivo=0` sin destino). Hace falta la lista de **campos de comparación**
   (`Config_ReconciliacionCampos`, vacía ⇒ todo match es C2).
3. **Mapear enums reales** (`idNationality`, `idMaritalStatus`, `idCountryOfBirth`, `documents[].idCountry`)
   en lugar de las constantes placeholder que usó la demo.
4. ~~**Embudo del transform invisible**~~ → **CERRADO (2026-11-02)**, ver "Embudo observable" en §8.1.
5. Suite: **250** (24 de la primitiva: 22 + 2 del desglose persistido del embudo; 3 del cálculo de duración).
   El `Engine` dedicado queda apuntando a la copia; la #8 debe quedar `EsActivo=0` cuando no se esté probando.
6. **Guardia de nulos antes de encolar (nuevo, por el lote 643):** hoy un campo de primer nivel cuyo origen no
   llegó (inbound apagado, SAP sin dato, transformación que no resuelve) se serializa como `null` y **viaja hasta
   Visma**, que devuelve `500` opaco (`SqlDateTime overflow`) en vez de un error de mapeo. Conviene que el
   `ReconcileTransform`/`EntidadJsonBuilder` marque esas entidades como **C5/cuarentena** (con el nombre del campo
   en el detalle) cuando un mapping obligatorio resuelve a `null`, en lugar de encolar un payload que se va a caer.
   Implicación de diseño: hace falta una bandera **`EsObligatorio`** en `Config_TransformMappings` (hoy solo existe
   `EsClaveConsolidacion`), o reutilizar el conjunto de campos de comparación de la reconciliación.

### 8.4 Estado dejado para la próxima prueba (2026-11-02)

- Copia `deploy\engine-alta\integrarh-alta-test.db`: **#8 `EsActivo=0`** (disparador manual), los **7 pasos
  encendidos** y el paso 6 con `Filtro='personIdExternal=103305'`.
  ⚠️ **103305 ya está consumido**: se dio de alta en el tenant 3710 (`idPerson=2202`), así que una nueva
  corrida con ese filtro da **C2 (0 alta)**. Para probar otro alta C1 hay que cambiar el filtro a un
  candidato nuevo con `sandbox\find-candidatos.sql`. Sirve igual para lo contrario: ahora hay un empleado
  real que **existe en Visma y en SAP**, materia prima para la prueba de **update (C3)**.
- Cola del ep21: **0 pendientes/reintento**; quedan como evidencia `1022 CANCELADO` (el 500) y `1023 ENVIADO`
  (el 200). Snapshot ep16: **10** empleados.
- Instancias: Engine dedicado **`PID 14732`** (reemplazó al 1876, misma build 16:27) en polling sobre la copia,
  Web dedicado **`PID 1680`** en `https://localhost:53020`; el Engine principal `PID 6136` no se toca.
  **Para disparar:** encender la #8 con `ProximaEjecucion=NULL` (o "Ejecutar ahora" en `/interfaces`) y
  **apagarla después de cada corrida** — con `EsActivo=1` el scheduler la vuelve a correr solo (empíricamente
  cada ~3 min pese a `IntervaloTiempo=15 MINUTOS`; `SchedulerIntervalSeconds=10` de Development es el *poll*,
  no la cadencia, y la diferencia no está investigada).
- ~~`Duracion_Ms` negativa en pasos instantáneos~~ → **CORREGIDO y VERIFICADO EN REAL (2026-11-02)**: sobre los
  lotes 642–645, 221 pasos con `MIN(Duracion_Ms)=2` y **0 negativos**; el `OUTBOUND_DISPATCH` del lote 645 marca
  `2 ms` (antes `-8 ms`). La red de seguridad (`MAX(0, …)`) no llegó a actuar: la causa era el reloj de SQLite.

---

## 9. Hechos de referencia rápida

- **Tenant demo:** 3710 (aprobado para pruebas).
- **AuthIDs:** 4 = SAP_SF_SBX · 6 = Visma Latam (OAuth client-cred) · 7 = Visma Adium · 8 = Visma Timbó.
- **Commits de esta línea:** `a839c92` (clonar interfaces) · `59164ae` (breaker por host) · `12e0758` (README portabilidad)
  · `00b107c` (headers del dispatcher outbound) · `729c6c9` (primitiva `Reconcile`) · `cbae0c6` (`/transforms` con
  constantes/transformaciones) · `181d105` (docs E2E + formato de fechas) · `05a9dd0` (semilla y utilidades SQL)
  · `fac349a` (utilidades de armado/estado del test + candidatos corregidos) · `c3c03d7` (desglose persistido
  del embudo del `Reconcile` + fix de `Duracion_Ms` negativa).
- **Suite de tests:** 250/250 (24 corresponden a la primitiva de reconciliación, 3 al cálculo de duración).
- **Convención histórica de disparo manual:** `UPDATE Config_Interfaces SET ProximaEjecucion=NULL`. No garantiza ejecución en un tick: intervienen activación, ventana, claim y disponibilidad del Engine.

---

## 10. Referencia de la demo y evolución — revisión 17/11/2026

### 10.1 Identidad y objetivo acordado

- Marca visible **Integra·RH**, subtítulo **Integration Manager**, producto de **BlatoRH**. Solución, ejecutables, namespaces y claves conservan `IntegraRH`.
- La demo consiste en crear o modificar un empleado en SSFF, ejecutar manualmente la interfaz para **un legajo**, elegir **real/simulación** y comprobar el resultado en Visma.
- El legajo limita la población; **no selecciona el verbo**. La configuración decide alta, modificación, omisión o cuarentena.
- Se separan cuatro responsabilidades: programación/disparo, población/dependencias, detección de novedades y acción/entrega. El descubrimiento automático general está pospuesto; no se resuelve desactivando la programación ni quitando solamente el filtro de legajo.

### 10.2 IF16 / IF_LEGAJO: configuración contrastada el 12/11/2026

La base de referencia del relevamiento fue `deploy\engine-alta\integrarh-alta-test.db`. La tabla conserva las reconciliaciones y sus campos contrastados entonces; **no es una nueva consulta de la base ni certifica activación, cola o flags incremental/checkpoint actuales**. Para la evolución F3, ver §10.7 y [IF_LEGAJO paso a paso](if-legajo-paso-a-paso.md).

| Reconciliación | Identidad izquierda ↔ derecha | Atributos comparados activos |
|---|---|---|
| 3 Empleado | personIdExternal ↔ fileNumber (trim) | nationalId ↔ document |
| 4 Familiares | firstName;lastName ↔ name;lastName (upper) | firstName ↔ name; lastName ↔ lastName |
| 5 Domicilio | addressType ↔ idAddressType (map:home=2 / trim) | Calle_principal ↔ street; Entre_Calles ↔ streetNumber; zipCode ↔ zipCode |
| 6 Documento | nationalId ↔ documentIdentifier (digits) | nationalId ↔ documentIdentifier |

IF8 histórica identifica al empleado por documento; **IF16 lo identifica por legajo**. Los identificadores internos `idPerson` e `idEmployee` de Visma son conceptos diferentes.

**Pendiente acordado:** incorporar `firstName ↔ name` y `lastName ↔ lastName` a la comparación del empleado. Los campos ya pueden aparecer en extracción/payload sin participar en la detección de cambios. No se modificaron durante esta revisión documental.

Antes de ampliar comparaciones, validar payload completo y constantes, nulos, fechas y catálogos. C3 no genera un parche de diferencias: puede sobrescribir atributos adicionales. La comparación no hereda las normalizaciones del payload; utiliza la normalización explícita del par comparado. En la configuración documentada se usa `digits` para los documentos de empleado/subrecurso, por lo que sus diferencias de puntos o guiones no bastan para disparar C3.

### 10.3 Comportamiento implementado y límites

- `Reconcile` trabaja con staging del lote actual y admite varias reconciliaciones por interfaz. La selección explícita es por `ReconciliacionID`, con fallback a la activa de la interfaz.
- C1/C2/C3: nuevo, igual o diferente; C5: clave de correlación vacía; C6: derecha sin claves útiles; C7: match múltiple. Las filas sin clave de consolidación pueden excluirse antes de clasificar.
- C6 requiere una política explícita si hay candidatos; sin ella falla antes de encolar. No prueba que falte el empleado padre.
- C4 registra NO-TOCAR; configurar C4→ENQUEUE no habilita bajas. C8–C16 no son ramas adicionales implementadas.
- Actualización vigente: `collect` se acota al lote actual cuando el motor informa ese contexto; no recicla staging anterior si el origen está vacío. Los consumidores legacy sin lote conservan el último lote con datos por endpoint. `@alta` puede resolver una alta ENVIADA de una corrida anterior.
- F3 sustituyó las convenciones EP16/EP21 por variables declaradas por interfaz: snapshot del lote actual, endpoint/tenant exactos y correlación, con cardinalidad uno. Cero filas deja el ID pendiente; múltiples filas son ambiguas aunque repitan el mismo ID. El fallback opcional admite solo un alta actual confirmada y persistida con procedencia acreditada; no utiliza el legacy `@alta` ni recupera IDs históricos. IF16 actual no configura ese fallback: `idPersonInicial` lee ep16 para modificar al empleado y `idPerson`/`idEmployee` leen ep53 en el paso 9 explícito posterior a las salidas. Son 24 pasos (§10.10), sin soporte general multiempleado por quitar el filtro ni lógica especial nueva en el Engine. No acredita todavía UAT.
- En REAL, la cola se drena por endpoint destino y puede contener otros lotes/interfaces; SIMULACIÓN solo procesa pendientes del lote actual. ERROR no se reintenta automáticamente; la UI no permite reencolar ni cancelar.

### 10.4 Operación y simulación

El arranque habitual local es `subir-aislado.bat`, ahora **versionado como herramienta de desarrollo/demo**: usa DLL absolutas existentes de `deploy\engine-alta` y `deploy\web-alta`, sin compilar ni publicar. Web: `https://localhost:53020` / `http://localhost:53021`. Comprueba `dotnet`, ambas DLL y base antes de iniciar; ese control de presencia no valida publicación completa, salud ni evita instancias duplicadas. Configura Development y cifrado local desactivado; no es el modelo de entrega al cliente ni garantiza SIMULACIÓN.

`bajar-aislado.bat -SoloConsultar` lista las instancias identificables y `bajar-aislado.bat -WhatIf` anticipa la parada sin ejecutarla. Sin esas opciones, el helper pide confirmación para una **parada forzada**, que puede interrumpir trabajo. Solo reconoce rutas absolutas previstas de esta copia del repositorio; no administra servicios del cliente ni garantiza ausencia de otras instancias. Herramientas principal/aislada y límites completos: [manual técnico §7](documentacion-tecnica.md#7-pruebas-y-desarrollo-local).

Los parámetros manuales se guardan en `Config_Interfaces.ParametrosEjecucion` y se consumen al abrir el lote. No se heredan en la próxima corrida y no constituyen una cola durable de solicitudes. Su ausencia no significa «todos los empleados».

SIMULACIÓN evita entrega HTTP/archivo/SQL Server, pero sí consulta APIs, escribe staging/logs y puede actualizar hash/checkpoint. Desde F2.5 solo marca como SIMULADO pendientes del lote actual y conserva los ajenos; el log incluye JSON. Los pasos dependientes de IDs de un alta real pueden quedar OMITIDO. REAL indica modo, no acredita envíos.

### 10.5 Evidencia anterior y aceptación pendiente

- IF8: las altas y relecturas del 02/11 permanecen documentadas en §8; no son evidencia de un alta real de empleado por IF16.
- IF16: el relevamiento previo encontró updates de empleado EP39 (lotes 729–731), domicilio EP42 (730), documento EP45 (731) y altas de familiares EP37 (735), con respuestas HTTP 200. No demuestra una modificación aislada de nombre/apellido.
- En ese relevamiento, el alta de empleado EP21 por IF16 solo tenía simulaciones; el PUT de familiares EP38 estaba configurado, pero sin entrega real IF16 verificada.
- Los casos C3 por formato de documento y posteriores C2 no sustituyen la prueba acordada de nombres. Para aceptar la demo se requiere comparar valores antes/después en Visma, además del estado de cola y lote.
- El relevamiento documental del 12/11 y la actualización de este documento **no ejecutaron integraciones ni una nueva suite de aplicación**. Los ensayos F3 y pruebas de limpieza posteriores tienen su propia evidencia (§§10.7–10.8); no son UAT. Los conteos, PIDs, datos personales y estados de §§2–9 se conservan como historia, no como instrucciones ni fotografía actual.

### 10.6 Etapa anterior de Catálogos del 17/11/2026

Evidencia previa a F3, conservada con su alcance original. Se corrigió la reposición MANUAL idéntica y se actualizó XML a 8.0.5, con firma SAML efímera verificada. La solución compiló y la suite pasó 496/496. Se preparó una migración incremental, sin reaplicar semillas, y se capturaron sobre copia los ocho maestros (4.252 filas, 16 GET, sin scheduler/outbound). La configuración preparada dejó las interfaces para uso a demanda, inactivas.

La captura registró 203 nacionalidades: Argentina = 1 y SIN DATOS ausente. Países tenía SIN DATOS = 1 y Argentina = 3. En esa etapa se difirió nacionalidad/nacimiento del empleado y no se cambiaron los mappings 625/626/637/694, familiares, comparaciones ni históricos. **En esa etapa la decisión de diferir los cuatro mappings quedó superada solo en código y ensayo por F3 (§10.7); su aplicación operativa posterior se registra en §10.9.** La captura validada en copia no prueba aplicación en la base aislada; verificar el registro de despliegue local.

### 10.7 Etapa inicial F3: variables y ausencias implementadas

F3 incorpora `Config_InterfaceVariables`, tokens `{{var:nombre}}` y alias configurables `{{idPerson}}`/`{{idEmployee}}`, además de `ExigirEquivalencia` y `TratamientoVacio` (`LEGACY`, `OMITIR`, `NULL`, `BLOQUEAR`). Los defaults conservan comportamiento legacy; se exige configuración explícita para adoptar las nuevas políticas. Los obligatorios se validan sobre el JSON final y una entidad inválida se excluye sin impedir las válidas.

En la migración IF_LEGAJO ensayada, `ep47.nationality` se traduce mediante `xlate:nationality:idNationality`: ARG → 1; vacío o desconocido bloquea, sin Argentina por defecto ni SIN DATOS ficticio. `ep46.countryOfBirth` usa `xlate:country:idCountryOfBirth`: ARG → 3; vacío → 1 mediante equivalencia explícita SIN DATOS; desconocido bloquea. No se alteran familiares, documentos, estado civil, comparaciones ni históricos. Cambiar un mapping no fuerza salida si la entidad queda C2.

La etapa F3 compiló la solución y pasó 594 pruebas; repitió la migración en copia con captura de 203 nacionalidades en nueve páginas. No hubo interfaces REAL, consulta post-alta, arranque de hosts ni aplicación a la base aislada operativa. Los detalles y requisitos de procedencia están en [IF_LEGAJO paso a paso](if-legajo-paso-a-paso.md) y la [guía de Catálogos](guia-uso-catalogos.md).

### 10.8 Limpieza posterior y última validación de código

El cierre posterior corrigió las cuatro advertencias de F3 y añadió dos pruebas DPAPI: **596/596 pruebas .NET**, cero fallos/omisiones, solución y F3Verification compiladas con `--warnaserror` sin advertencias, más **72 comprobaciones PowerShell** con dobles. Es evidencia de código en Windows, no aceptación de la demo ni validación visual.

Se versionaron los cuatro batches, el helper de parada, sus pruebas y herramientas acotadas. De los 287 archivos originalmente sin versionar, 186 artefactos quedaron ignorados, seis fuentes se incorporaron y 95 históricos permanecieron locales, visibles y sin versionar; no se eliminaron. En el versionado posterior se incorporan 15 consultas SQL de solo lectura, comprobadas sobre esquema vacío en memoria, quedando 80 históricos locales. Sus IDs y salidas requieren cautela: no se ejecutaron contra la base operativa ni se incorporan resultados con PII. Inventario, lista y límites en [manual técnico §7](documentacion-tecnica.md#7-pruebas-y-desarrollo-local).

Ni el ensayo inicial F3 ni la limpieza desplegaron binarios o modificaron las bases principal/aislada operativa. Su cierre documental solo corrigió documentos y sus Word. La aplicación posterior se registra a continuación; la aceptación pendiente de nombre/apellido y la comprobación antes/después en Visma siguen siendo trabajo autorizado del operador.

### 10.9 F3 aplicado al aislado — 17/11/2026

Con autorización del usuario se respaldaron la base aislada y 216 archivos; se publicó el candidato `9c7c918`, recompilado sin advertencias y con 596/596 pruebas correctas. Se capturó nacionalidades directamente en la base aislada: lote local 785, 203 identidades y nueve GET, contexto SIMULACIÓN, sin envíos de empleados. Es evidencia propia, distinta del lote homónimo de la copia de ensayo.

Tras repetir la migración en una copia y verificar idempotencia e invariantes, se aplicaron esquema/configuración F3 al archivo aislado original y 183 artefactos de Web/Engine. Se verificaron 18 assets sin servidor, configuración/claves preservadas, `integrity_check=ok` y cero referencias FK nuevas (83 anteriores, 79 posteriores). Las 18 interfaces quedaron inactivas; agenda, parámetros, cola e históricos se conservaron. No se inició Web/Engine ni se abrió la base principal.

Respaldos, manifiesto y evidencia local: `buildcheck/f3-despliegue-20261117/`; detalle en [manual técnico §3.8.4](documentacion-tecnica.md#384-aplicación-f3-al-entorno-aislado--17112026). Son artefactos protegidos e ignorados, no un paquete para cliente. Al cerrar ese despliegue, el siguiente ensayo F3 previsto era `10000002` en SIMULACIÓN; el usuario lo ejecutó después (lote 786). Ese resultado y la nueva configuración de identidades se registran en §10.10. Las corridas REAL siguen a cargo del usuario.

### 10.10 Simulación 786 y adaptación de IF16 a 24 pasos

El usuario ejecutó `10000002` en SIMULACIÓN con los 23 pasos anteriores. El lote 786 terminó
COMPLETADO, con 19 filas de staging y cero errores de validación; payload 1167 de alta ep21
SIMULADO, sin envío HTTP outbound. El snapshot ep16 devolvió 15 empleados y ninguna
coincidencia para ese legajo. Las consultas SSFF de familiares/domicilio devolvieron cero
filas, y los subrecursos dependientes de IDs quedaron sin validación integral.

Ante el objetivo de probar toda la interfaz, se aplicó una adaptación de configuración:

- Se conserva la lectura inicial ep16 y se agrega `idPersonInicial` para `person.id` en la modificación (mapping 631).
- El nuevo paso 9 (StepID 1570) consulta ep53 «LEGAJO Visma Snapshot Posterior», después de las salidas 7/8; los anteriores 9–23 pasan a 10–24 conservando StepID.
- ep53 clona ep16 y sus 13 field mappings: mismo GET paginado del tenant completo, sin checkpoint y no incremental. La correlación por `fileNumber`/`empleado` es local; no se agregó filtro HTTP por legajo.
- `idPerson` e `idEmployee` pasan a ep53. Las tres variables son INTEGER, activas y sin fallback. Separar endpoints evita duplicar coincidencias al insertar dos snapshots en el mismo lote.

El operador `tools/IF16PostRead` pasó 20 comprobaciones locales en copia, idempotencia e
invariantes; aplicó transaccionalmente sobre la base aislada original con respaldo consistente.
`integrity_check=ok`, 79 FK inválidas preexistentes antes/después, cero nuevas. Evidencia:
`buildcheck/if16-postread-20261118-025405824/resultado.json`, fase APLICADO; el nombre usa UTC.
El respaldo y ensayo son locales, protegidos y fuera de Git. No repetir la aplicación ni
reaplicar las semillas F3 anteriores sobre este nuevo baseline.

No se modificó código productivo, desplegaron binarios, operaron hosts ni hicieron llamadas
HTTP o nuevas corridas durante el ajuste. IF16 estaba activa y permaneció así, con agenda
`2026-11-18 18:39:00` según la base, parámetros/lease/reserva nulos y último lote 786 al aplicar.
En una lectura final posterior apareció inactiva, con agenda `2026-11-18 19:39:00` y StepID
regenerados (paso 9: 1579). Se cotejaron los 24 pasos contra el ensayo excluyendo solo StepID:
cero diferencias o faltantes; variables y ep53 siguen correctos. No se sobrescribieron esos
cambios posteriores ajenos al operador. La última lectura mantuvo lote 786, cero interfaces
activas, cola/corridas/reservas pendientes e integridad OK. Son fotografías de estado,
no garantías para futuros arranques del scheduler.

La prueba REAL integral sigue pendiente. SIMULACIÓN no crea el empleado y puede dejar hijos
OMITIDOS aun con la nueva lectura; en REAL puede faltar visibilidad inmediata, sin espera ni
reintentos nuevos. No se crean datos SSFF ausentes ni se validan/cambian constantes de negocio
por esta adaptación. Se debe comprobar cada entidad y luego C2/idempotencia end-to-end.

Guion operativo: [guía de configuración](guia-configurar-interfaz.md). Registro de aplicación:
[manual técnico §3.8.5](documentacion-tecnica.md#385-adaptación-if16-con-snapshot-posterior).
Comportamiento de referencia: [guía de Catálogos](guia-uso-catalogos.md) e
[IF_LEGAJO paso a paso](if-legajo-paso-a-paso.md).
