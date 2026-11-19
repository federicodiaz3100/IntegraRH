# IntegraRH — Documentación Técnica

**Versión del documento:** 1.8 — 17 de noviembre de 2026
**Identidad:** Integra·RH — Integration Manager. Un producto de BlatoRH.
**Estado actual — F3 aplicado al aislado:** publicación del commit `9c7c918` y migración de esquema/configuración verificadas el 17/11/2026 (§3.8.4). El candidato volvió a compilar con `--warnaserror` y pasó **596 pruebas .NET**, cero fallos/omisiones. Las 72 comprobaciones PowerShell y la compilación de F3Verification corresponden al cierre de limpieza anterior (§7), no a una nueva ejecución. Ese cierre dejó hosts detenidos y 18 interfaces inactivas, sin corrida REAL de empleados. Posteriormente el usuario ejecutó la SIMULACIÓN 786 de IF16 y se aplicó la adaptación de 24 pasos con snapshot posterior (§3.8.5), sin cambios al Engine ni nuevas corridas durante el ajuste. La aplicación preservó IF16 activa con su agenda; una lectura final posterior la encontró inactiva y con StepID regenerados, conservando los 24 pasos equivalentes al ensayo (§3.8.5).
**Etapa F3 anterior:** 594 pruebas correctas, cero fallos/omisiones y cuatro advertencias, corregidas después en la limpieza. Migración repetida en copia e ingesta exclusiva de 203 nacionalidades en nueve páginas, contexto SIMULACIÓN. En esa etapa F3 no se aplicó a la base aislada operativa; la aplicación posterior se registra en §3.8.4. Las 496 pruebas, auditoría NuGet y captura de ocho maestros del bloque previo, así como §10.6, conservan su alcance histórico. Ninguna de esas evidencias ni el despliegue posterior acreditan UAT.
**Audiencia:** desarrolladores y maintainers del proyecto.
**Nombre del producto:** IntegraRH (marca visible). Los identificadores internos —
namespaces, proyectos, archivos— conservan la denominación técnica `IntegraRH` por decisión
explícita: el renombrado fue solo de cara visible.

Documentos relacionados: *Resumen Ejecutivo*, *Resumen de alcance (institucional)*,
*Documentación Funcional* y *Instructivo de implementación en cliente* (todos en `docs/`).

---

## Índice

1. [La solución y sus convenciones](#1-la-solución-y-sus-convenciones)
2. [Modelo de datos](#2-modelo-de-datos)
3. [Motor de ejecución (IntegraRH.Engine)](#3-motor-de-ejecución-integrarhengine)
4. [Autenticación](#4-autenticación)
5. [Seguridad implementada (IntegraRH.Data/Security)](#5-seguridad-implementada-integrarhdatasecurity)
6. [Interfaz web (IntegraRH.Web)](#6-interfaz-web-integrarhweb)
7. [Pruebas y desarrollo local](#7-pruebas-y-desarrollo-local)
8. [Guía de extensión](#8-guía-de-extensión)
9. [Deuda conocida y pendientes](#9-deuda-conocida-y-pendientes)
10. [Ruta de publicación como SaaS](#10-ruta-de-publicación-como-saas)

---

## 1. La solución y sus convenciones

### 1.1 Stack

| Componente | Elección | Nota |
|---|---|---|
| Runtime | .NET 8 / C# | Un solo lenguaje para motor, UI y datos |
| UI | Blazor Server | Interactivo por circuito SignalR; sin API HTTP propia |
| Motor | Worker Service | `Microsoft.Extensions.Hosting.WindowsServices`; publicable como exe self-contained |
| Datos | SQLite + Dapper 2.1.35 | Sin ORM: SQL escrito a mano en el repositorio |
| Cifrado en reposo | SQLCipher (`SQLitePCLRaw.bundle_e_sqlcipher` 2.1.11) | Provider global, transparente para Dapper |
| HTTP | `IHttpClientFactory` + Polly 8.5.2 | Reintentos y timeouts en el motor |
| Pruebas | xUnit 2.9.2 sobre bases SQLite temporales | Ver §7 |

### 1.2 Proyectos y dependencias

```
IntegraRH.Core          dominio puro: modelos, enums, interfaces (IRepository,
   (sin dependencias)   IAuthProvider, IHttpEngine, ITransformStep, IExecutionLogger)
        ▲
IntegraRH.Data          acceso a datos + seguridad
   Dapper, Microsoft.Data.Sqlite.Core, SQLCipher, DPAPI
        ▲
   ┌────┴─────┐
IntegraRH.Engine   IntegraRH.Web
worker/service      Blazor Server
orquestación        (UI admin/monitoreo)
```

- `IntegraRH.sln` agrega además `tests/IntegraRH.Data.Tests`.
- Cada proyecto expone un `ServiceCollectionExtensions` con un método `Add…` que registra
  sus servicios; los `Program.cs` de Engine y Web solo componen esos registros.

### 1.3 Paquetes por proyecto (versiones actuales)

| Proyecto | Paquetes |
|---|---|
| Core | ninguno (dominio puro) |
| Data | `Microsoft.Data.Sqlite.Core` 8.0.10, `SQLitePCLRaw.bundle_e_sqlcipher` + `.core` 2.1.11, `Dapper` 2.1.35, `System.Security.Cryptography.ProtectedData` 8.0.0, abstracciones DI/Logging 8.0.x |
| Engine | `Microsoft.Extensions.Hosting.WindowsServices` 8.0.1, `Microsoft.Extensions.Http.Polly` 8.0.10, `Polly` 8.5.2, `System.Text.Json` 8.0.5, `System.Security.Cryptography.Xml` 8.0.5 (firma SAML), `Microsoft.Data.SqlClient` 7.1.1 (destino BD) |
| Web | `Blazor.Bootstrap` 3.3.0 (+ Bootstrap Icons y CSS propio en `wwwroot/`) |

### 1.4 Convenciones del código

- **Comentarios y strings de UI en español neutro** (sin voseo). Los mensajes de error del
  motor también.
- **Valores de enumeración en la base van en UPPER_SNAKE** (`COMPLETADO`, `INBOUND_API`);
  los enums C# en PascalCase con conversión explícita en los repositorios.
- **Las operaciones de configuración y ejecución usan `SqliteRepository`**, única implementación de `IRepository`. El bootstrap, las migraciones y las utilidades de seguridad también abren conexiones para sus controles específicos.
- **Schema publicado:** `src/IntegraRH.Data/Migrations/schema_sqlite.sql`, copiado por el `.csproj` a `schema_sqlite.sql` en la raíz de salida. `database/schema_sqlite.sql` es la otra fuente de desarrollo que debe mantenerse alineada, junto con migraciones y fixture (§2.4).
- Existen migraciones idempotentes de arranque y scripts SQL de configuración. No aplicar semillas históricas como procedimiento de actualización de una base operativa.
- Namespaces y nombres de archivo conservan `IntegraRH.*` a pesar de la marca IntegraRH.

---

## 2. Modelo de datos

Una base operativa SQLite (`integrarh.db`, ruta configurable), organizada en configuración, trabajo y bitácora. Los scripts SQL Server no constituyen un repositorio operativo SQL Server; SQL Server sí está implementado como destino outbound.

### 2.1 Configuración (editada por el administrador, vía UI)

| Tabla | Propósito | Claves / columnas críticas |
|---|---|---|
| `Config_Tenants` | Catálogo de empresas del sistema origen | `TenantID` (INTEGER, PK interna), `AuthID` + `TenantCode` (identidad externa única por auth), nombre, actividad y estado de salud |
| `Config_Authentication` | Definiciones de autenticación | `TipoAuth`, token cacheado + expiración, `SistemaOrigen` (clave del provisionamiento de secrets) |
| `Config_AuthParams` | Parámetros clave/valor por auth | convención de nombres por tipo (`BodyFormat`, `KeyHeaderName`, `SubscriptionKey`, `TenantHeader`…); soporta `TenantId` para valores por empresa |
| `Config_Endpoints` | Definición genérica de llamada HTTP **o destino de salida** | `MetodoHTTP`, `URL_Base` (con `{{placeholders}}`; esquemas especiales `file://…` y `sqlserver://…` lo convierten en destino de entrega), `TipoBody`, `BodyTemplate`, `JSONPath_NodosDatos`, paginación (`TipoPaginacion`, `NombreParamPagina`, `NombreParamTamano`, `TamanoPagina`…), `AuthID` |
| `Config_EndpointHeaders` | Cabeceras fijas por endpoint | nombre/valor; se fusionan con las que aporta el provider de auth |
| `Config_EndpointParams` | Parámetros adicionales por endpoint | clave/valor por `EndpointID`; también transportan la configuración de entrega: `PayloadPorLote`, `EnvelopeInformativo` (destinos `file://`) y `TargetTable` (destinos `sqlserver://`) |
| `Config_FieldMappings` | Mapeo JSON→staging por endpoint | `JSON_Path`, `ColumnaStaging` (`ValueNNN`), `NombreCampoDestino`, `EsActivo`, `EsClaveNegocio` |
| `Config_EndpointColumnMappings` | Mapeo payload→columna para destinos BD | `RutaJSON` (dot-path sobre el payload), `NombreColumna`, `TipoDato` (TEXT/INT/DECIMAL/DATETIME/BIT), `EsClave` (al menos una) — alimenta el MERGE/UPSERT (§3.8) |
| `Config_Interfaces` | Integración: periodicidad y activación | `IntervaloTiempo` + `TipoUnidadTiempo`, `EsActivo` |
| `Config_InterfaceSteps` | Pasos del pipeline | `TipoPaso`, `OrdenPaso`, `EsActivo`, `EndpointID_Inbound/_Outbound`, `TenantId` (override), `ModoIncremental`, `CamposClaveJson`, `TransformHandler`, `BodyTemplate` (override, reemplazo total), `Filtro` (condiciones de entrega del transform, §3.7) |
| `Config_TransformMappings` | Definición del JSON de salida | `NombreCampoOrigen`, `CampoDestino`, `RutaDestino`, `EsClaveConsolidacion`, `EsArreglo`, `ValorConstante`, `Transformacion`, `ReconciliacionID`, `EndpointID_Destino`, `ExigirEquivalencia` (false), `TratamientoVacio` (LEGACY), por `InterfaceID` |
| `Config_InterfaceVariables` | Variables configurables F3 por interfaz | `InterfaceVariableID`, `InterfaceID`, `Nombre`, `EndpointIDOrigen`, `CampoOrigen`, `CampoFiltro`, `ParametroCorrelacion`, `TipoDato`, `EndpointIDFallback`, `CampoCorrelacionFallback`, `RutaRespuestaFallback`, `EsActivo` |

También intervienen `Config_Reconciliaciones` (identidad, normalización, endpoints izquierdo/derecho), `Config_ReconciliacionCampos` (pares comparados), `Config_ReconciliacionAcciones` (código → acción/destino) y `Config_InterfaceCheckpoint` (avance por interfaz/endpoint). `Config_Interfaces` guarda claim/lease y `ParametrosEjecucion`; `Config_InterfaceSteps.ReconciliacionID` permite varias reconciliaciones en el mismo pipeline.

### 2.2 Datos de trabajo

| Tabla | Propósito | Notas |
|---|---|---|
| `Staging_GenericData` | Filas extraídas: `LoteID` + `EndpointID` + `Value001…Value200` + `TipoNovedad` (`NUEVO`/`MODIFICADO`; NULL en ingesta no incremental) | Histórica: se purga desde Mantenimiento |
| `Staging_RecordState` | Estado actual por clave de negocio (hash del contenido) para el modo incremental | Upsert por `(EndpointID, TenantId, ClaveNegocio)`; tenant nulo se normaliza a cadena vacía |
| `Outbound_PayloadQueue` | Cola FIFO de payloads a entregar | `Estado`: `PENDIENTE → REINTENTO → ENVIADO \| ERROR` (dead-letter); `CANCELADO` existe como estado aplicado a mano, no lo escribe el dispatcher. `Intentos`, `HTTP_StatusCode`, `RespuestaDestino` (en destinos `file://` guarda la ruta del archivo escrito), `FechaEnvio`, `DetalleError` — es también la traza de entrega que consumen el Monitor (§6.5) y `/cola` (§6.6) |

`SIMULADO` es un estado de cola terminal fuera del conjunto de pendientes. `PathVariables` conserva variables de ruta outbound. El alcance de consulta de pendientes es el endpoint destino, no el lote ni el tenant.

### 2.3 Bitácora (auditable, purgable)

| Tabla | Granularidad |
|---|---|
| `Log_ExecutionBatches` | Una fila por ejecución de interfaz (el "lote" que se ve en `/logs`) |
| `Log_ExecutionSteps` | Una fila por paso del pipeline: `PasoNumero`, estado, tiempos, `ContextoPayload` (handler y `EndpointID destino`), `RegistrosAfectados` y el **embudo** `RegistrosEntrada` / `RegistrosSalida` / `RegistrosDescartados` (NULL = el tipo de paso no lo reporta) |
| `Log_PaginacionInbound` | Una fila por llamada HTTP de extracción (página, status, recibidos/nuevos/modificados/sin cambios/insertados) |

`Log_ReconciliacionDetalle` registra clasificación, acción y motivo por entidad. Su escritura es observabilidad de mejor esfuerzo: un fallo al insertar el ledger no revierte el encolado. `Log_ExecutionBatches.ModoEjecucion` guarda `SIMULACIÓN`; NULL se presenta como REAL, sin implicar que haya entregas.

`PasoNumero` no es secuencial de inserción sino **derivado de la configuración**: cada paso
no-inbound se numera `OrdenPaso × 10`, y cada página inbound `OrdenPaso × 10 + número de
página` (el orquestador pasa `pasoBase` al `PaginationEngine`). Así el orden de lectura del
rastro coincide con el orden real de ejecución aunque los rows se escriban en otro momento.

### 2.4 Migraciones de esquema

`SqliteRepository.EnsureSchemaAsync` corre al arrancar sobre una base previamente inicializada; sus migraciones explícitas son **idempotentes**, pero no reconstruye cualquier esquema incompleto:

1. Solicita y comprueba WAL/foreign keys. Verifica la existencia de `Config_Authentication`, `Config_Interfaces` y `Config_Endpoints`; si falta alguna, falla indicando inicialización externa. No ejecuta automáticamente el archivo de schema.
2. Sanea la columna histórica de ventana horaria y agrega las columnas enumeradas por `MigrarColumnasAuditoriaAsync`, previa consulta de metadatos. Incluye `BodyTemplate`, `Filtro`, `ReconciliacionID`, parámetros/claim y contadores.
3. Amplía staging hasta `Value200` y crea explícitamente checkpoint y ledger de reconciliación con su índice cuando faltan.
4. `Schema_Version` recibe la versión inicial desde el script SQL; este método no mantiene un historial versionado de todas las migraciones.

**Regla práctica:** agregar una columna requiere tocar 4 lugares —
`database/schema_sqlite.sql`, `src/IntegraRH.Data/Migrations/schema_sqlite.sql`, la lista de
`MigrarColumnasAuditoriaAsync`, y `tests/…/TestDbFixture.cs` (su subset de schema debe
incluir las columnas que las queries del repositorio seleccionan; si falta una, los tests
fallan con "no such column" al ejecutar `GetAll…Async`).

---

## 3. Motor de ejecución (IntegraRH.Engine)

### 3.1 Composición (Program.cs)

- Corre como consola o Windows Service (`IsService()` detecta por `ParentProcessName`).
- Registra como hosted services: **EngineWorker** (scheduler maestro), **TokenRefreshWorker**,
  **SalidaJsonCleanupWorker** y **PurgaHistoricaWorker** (retención de histórico en BD, §3.11).
  El resto del grafo es singleton: `HttpEngine`,
  `AuthProviderFactory`, `TokenRefreshService`, `PaginationEngine`, `OutboundDispatcher`,
  `TenantSyncEngine`, `FieldMappingAutoConfigurator`, `StagingToJsonTransform` y `ReconcileTransform` (handlers `StagingToJson` y `Reconcile`), `Orchestrator`. `TokenRefreshWorker` se registra solo con intervalo positivo.
- **CLI embebida** (el mismo exe):
  - `IntegraRH.Engine autoconfig <endpointID> [--force] [--tenant <id>]` — descubre campos
    contra la API real y genera `Config_FieldMappings`.
  - `IntegraRH.Engine fields <endpointID> [--tenant <id>] [--json]` — lista campos detectados
    (`--json` emite entre marcadores parseables; es lo que invoca la UI, ver §6.3).

### 3.2 Configuración operativa (appsettings `IntegraRH:`)

| Clave | Default | Función |
|---|---|---|
| `DatabasePath` | `integrarh.db` | Relativa → resuelve contra `AppContext.BaseDirectory` (no el CWD) |
| `CifradoEnReposo` | `true` | Gate del bootstrapper de cifrado (§5) |
| `SchedulerIntervalSeconds` | 30 | Tick del programador |
| `MaxInterfacesEnParalelo` | 1 | Huecos de ejecución simultánea (§10.6). `1` = loop serial de siempre |
| `LeaseEjecucionSegundos` | 300 | Vigencia de la reserva de trabajo; el latido la extiende cada tercio (mín. 15 s) |
| `TokenRefreshIntervalSeconds` | 300 | Tick del refresco de tokens |
| `TokenRefreshUmbralMinutos` | 15 | Ventana de refresco proactivo |
| `SalidaJsonDiasRetencion` | 30 | Días de vida de archivos JSON de salida (0 desactiva) |
| `LotesDiasRetencion` | 0 | Retención de lotes históricos en BD para el worker automático (§3.11). `<= 0` desactiva (opt-in); solo DELETE, sin VACUUM |
| `Modo` (solo Web) | `Desarrollo` | `Desarrollo` / `Cliente` (§6.2) |

### 3.3 Ciclo del scheduler (EngineWorker)

Cada tick (`SchedulerIntervalSeconds`: 30 s en producción, 10 s en desarrollo) toma hasta
`MaxInterfacesEnParalelo` **huecos** de un semáforo y despacha una corrida por hueco libre. El
tick **no espera** a que terminen. Con más de un hueco disponible, otra interfaz puede avanzar mientras una espera su API; con tope 1, las corridas siguen siendo seriales. Al apagar, se cancela y se esperan las corridas en vuelo.

Cada corrida empieza con una **reserva de trabajo atómica** (`ReclamarInterfacePendienteAsync`):
un solo `UPDATE ... RETURNING` elige la próxima pendiente, le fija dueño (`EjecutandoPor`,
`"máquina:pid"`) y vencimiento (`LeaseHasta`, UTC), y devuelve el id. SQLite serializa los
escritores, por lo que dos reclamantes no obtienen simultáneamente una reserva vigente de la misma interfaz. Un latido intenta extender el lease cada tercio de su duración (mínimo 15 s). Si vence y se reclama mientras la corrida anterior sigue viva, puede haber solapamiento: el claim no garantiza entrega exactamente una vez.

Una interfaz está pendiente si `EsActivo = 1`, está libre (`EjecutandoPor IS NULL` o
`LeaseHasta` vencido), y (`ProximaEjecucion IS NULL` o `datetime('now') >= ProximaEjecucion`), y
la hora local está entre `HoraInicio` y `HoraFinPermitida`. El orden es `ProximaEjecucion ASC`,
con las `NULL` (disparo manual) primero.

El **disparo manual** no usa RPC: `TriggerInterfaceAsync` actualiza `ProximaEjecucion=NULL` y `ParametrosEjecucion` con JSON (o NULL) solo si la interfaz está activa. El scheduler respeta claim y ventana. La UI bloquea el disparo si `EstaEnEjecucion`.

`ConsumeParametrosEjecucionAsync` lee y limpia el JSON dentro de una transacción al abrir el lote. No se heredan parámetros en la siguiente corrida. Es un campo efímero, **no una cola durable de solicitudes**: no garantiza conservar disparos simultáneos o recibidos durante un cierre que recalcula agenda.

`GetParametrosInterfazAsync` descubre `{{param:clave}}` en `RutaEndpoint`, `BodyTemplate` del endpoint y override del paso activo; no escanea `Filtro`, `URL_Base` ni `Config_EndpointParams`. La UI muestra el modal de parámetros y modo cuando detecta claves.

El camino explícito `Orchestrator.ExecuteAsync(interfaceID)` también reserva mediante `ReclamarInterfaceAsync`. Elegir cuándo ejecutar no selecciona por sí mismo qué población procesar.

Al terminar, el `finally` del `Orchestrator` cierra el lote y **reprograma en la misma sentencia**
(`ActualizarProximaEjecucionAsync` fija `ProximaEjecucion` y limpia `EjecutandoPor`/`LeaseHasta`),
así que liberar la reserva no depende de un camino aparte que se pueda perder. Ese cierre usa su
propio `CancellationTokenSource` (30 s) en lugar del token del servicio, para que un apagado no
deje el lote colgado.

Qué garantiza y qué no:

- La UI muestra claim/lease y bloquea el botón de ejecución durante una reserva vigente. Un lease vencido permite reclamar otra corrida; no significa reanudar el paso interrumpido ni garantiza exactly-once.
- `EngineWorker` barre lotes huérfanos y los marca `INTERRUMPIDO` cuando la interfaz no tiene lease vigente (§10.6).
- `CalcularProximaEjecucion` usa UTC: `HORAS`/`DIAS` = base + intervalo; en `MINUTOS` trunca segundos y suma `(minuto / intervalo + 1) * intervalo - minuto` minutos (división entera). Intervalos no positivos se toman como 1. Se aplica al guardar y al cerrar, con base en el momento actual; no reproduce todas las ejecuciones vencidas. Ejemplo 10:48 con 10 minutos → 10:50.
- SQLite conserva un escritor por base. El breaker de `IntegraRH.Api` está aislado **por host** mediante `HostCircuitBreakerRegistry`; los rate limits del proveedor siguen siendo compartidos. Los mutex de auth/cola son internos al proceso.


### 3.4 Pipeline (Orchestrator)

`EjecutarInterfaceAsync` itera `Config_InterfaceSteps` por `OrdenPaso`, saltando pasos
`EsActivo = 0`, y por tipo:

| `TipoPaso` | Ejecutor | Efecto |
|---|---|---|
| `SYNC_TENANTS` | `TenantSyncEngine` | Llama el endpoint inbound y hace upsert de `Config_Tenants` |
| `AUTH_REFRESH` | `TokenRefreshService` | Renueva OAuth dentro del umbral (bootstrap de conexiones) |
| `INBOUND_API` | `PaginationEngine.IngestAsync` | Extrae `EndpointID_Inbound` a staging para el lote actual; aplica overrides del paso: `TenantId`, `ModoIncremental`, `BodyTemplate` |
| `CONSOLIDATE_TRANSFORM` | `ITransformStep` desambiguado por `TransformHandler` | Lee staging del lote, aplica `Filtro` del paso y encola payloads (§3.7) |
| `OUTBOUND_API` | `OutboundDispatcher.DispatchAsync` | Entrega los pendientes del `EndpointID_Outbound` por el transporte que declare el endpoint (§3.8) |

Cada paso deja su `Log_ExecutionSteps` — con su embudo cuando el tipo de paso lo reporta
(transform: consolidadas → entregadas → descartadas; salida: payloads en cola → enviados) —
y se numera según §2.3. Un paso fallido no aborta el resto del lote (el batch queda
`CON_ERRORES`), salvo errores de configuración que impidan continuar.

### 3.5 Extracción paginada (PaginationEngine)

Por página: construye la URL (`UrlBuilder` aplica `{{page}}`/`{{pageSize}}`/cursor y
query-params configurados), resuelve collect en la URL, obtiene el token del provider de
auth, llama `HttpEngine` (Polly: reintentos en 429/5xx y timeouts), extrae los nodos de
datos vía `JSONPath_NodosDatos`, aplica `Config_FieldMappings` (aplanado JSON→`ValueNNN`
con `JsonFieldFlattener`), evalúa incremental contra `Staging_RecordState` si el paso lo
requiere, y escribe `Staging_GenericData` + `Log_PaginacionInbound`. Cada página deja además
su propio step `INBOUND_PAGE_{n}` en `Log_ExecutionSteps` (numerado `pasoBase + n`), que es lo
que permite al Monitor agrupar páginas bajo el renglón inbound (§6.5). Termina cuando una
página devuelve menos filas que `PageSize` o se agota el máximo configurado.

**Modo incremental:** `InsertStagingAsync` toma la clave de los mappings activos `EsClaveNegocio`, concatenados con `||`; no recibe `CamposClaveJson`. Calcula SHA-256 sobre **todos los valores mapeados** ordenados por `MappingID`, separados por U+001F. Busca estado por endpoint, tenant y clave. Si coincide el hash, suma `SinCambios` y no inserta staging; si no, escribe `NUEVO`/`MODIFICADO` y actualiza estado **durante la ingesta**, antes de entregar. En modo completo `TipoNovedad` queda NULL. No sustituye la comparación contra destino ni asegura reenvío tras un fallo de entrega.

### 3.6 Plantillas de solicitud (TemplateResolver)

Resuelve, en URLs y bodies, en este orden: `{{startDate}}`/`{{endDate}}` (yyyyMMdd, ayer→hoy),
`{{startDateTime}}`/`{{endDateTime}}` (yyyyMMddHHmmss), `{{page}}`/`{{pageSize}}` y luego
`{{collect:<endpointID>:<campo>[|<campo> <op> <valor>;…]}}`:

- `GetStagingFieldValuesAsync` devuelve valores distintos no vacíos del endpoint fuente. Cuando recibe `loteActual`, consulta exclusivamente ese lote: una ingesta vacía no recicla staging anterior. Sin ese argumento, los consumidores legacy conservan `MAX(LoteID)` con filas. No añade un filtro independiente de tenant.
- El nombre del campo se traduce a `ValueNNN` vía `Config_FieldMappings` y se **valida contra
  `^Value[0-9]{3}$` antes de interpolarlo en SQL** (anti-inyección de identificadores); los
  valores van siempre como parámetros Dapper.
- Operadores de filtro: `=` `!=` `~=` (contiene; `LIKE` con `ESCAPE '\'` y comodines del
  valor escapados) `>` `>=` `<` `<=` (comparación textual — válida sobre fechas `yyyyMMdd`)
  e `in` (lista separada por comas → `IN (…)` con parámetros nombrados). Múltiples filtros
  se combinan con AND. El parseo divide por la **primera** coincidencia del regex de
  operador, de modo que un valor con `=` no se trunca; `IN` se normaliza a minúsculas.
- Sin valores y sin `@alta`, las directivas `@oreq`/`@quote` emiten el centinela `__integrarh_collect_vacio__` para obtener cero coincidencias. El formato RAW sigue abortando; los errores de configuración también. Un `@alta` declarado sin alta ENVIADA lanza `AltaIdPendienteException`, que permite omitir el dependiente en SIMULACIÓN.

La extensión legacy `@alta` puede resolver desde una alta `ENVIADA` anterior por endpoint/legajo; no impone pertenencia al lote actual. Sigue disponible para sus consumidores, pero F3 no utiliza `ObtenerIdDesdeAltaAsync`: elimina `ResolverIdsVismaAsync` y sus convenciones EP16/EP21, sustituyéndolas por configuración de interfaz. No implica soporte de múltiples empleados por quitar el filtro.

#### 3.6.1 Variables scoped y evidencia de fallback F3

`InterfaceVariableResolver` es compartido por Reconcile (valores del JSON y variables de ruta) y PaginationEngine (rutas/body templates inbound). Admite `{{var:nombre}}` y alias `{{idPerson}}`/`{{idEmployee}}`; todos consultan `Config_InterfaceVariables`. Nombre único case-insensitive por interfaz, identificadores simples, INTEGER/STRING, igualdad parametrizada. No admite SQL, scripts, expresiones, referencias entre variables ni colecciones en fallback; `$` lee escalar y `$.data.id` propiedades.

`SqliteRepository.Variables.cs` valida endpoints/campos activos y fallback completo al guardar y ejecutar. `GetVariableSnapshotAsync` abre lectura transaccional, comprueba pertenencia del lote a la interfaz y filtra por lote actual + endpoint + tenant exacto + correlación. Tenant vacío es ámbito sin tenant. No usa catálogo ni MAX(LoteID); LIMIT 2 sin DISTINCT detecta ambigüedad aunque los IDs coincidan. Cero/nulo → pendiente; varias filas o tipo inválido → no utilizable. Solo hay caché positiva por invocación, no ausencias compartidas entre pasos.

`IntegrationContext.RespuestasConfirmadas` guarda registros `RespuestaOutboundConfirmada` con interfaz, lote de origen/ejecución, endpoint, tenant efectivo y JSON de correlación/respuesta. OutboundDispatcher los añade únicamente después del éxito HTTP y de persistir `FinalizarDespachoAsync`; exige payload de la interfaz/lote actuales. No acredita SIMULADO, ERROR, respuesta vacía, archivo/SQL ni payload heredado. `TenantHeaderScope` contrasta declaraciones de auth/paso/headers estáticos y headers efectivos, case-insensitive en nombres; discrepancias o ambigüedad impiden usar el fallback. Inbound tampoco atribuye snapshot a un tenant contradictorio. No reconstruye tenant de respuestas históricas; al reiniciar se pierde la evidencia y hace falta nueva consulta.

La sustitución JSON usa JsonNode, no reemplazos textuales: token completo conserva tipo, embebido es texto escapado; no se admiten variables en nombres de propiedades. PathVariables conserva valores crudos; el dispatcher codifica con `Uri.EscapeDataString` en una pasada. La normalización de URL recupera solo sintaxis de tokens codificados, sin decodificar sus datos. Variables no pueden cambiar host/esquema, nombres de query ni fragmentos; se rechazan segmentos relativos y sintaxis inválida.

En IF_LEGAJO actual, `idPersonInicial` lee ep16 para construir la modificación del empleado; `idPerson` e `idEmployee` leen el snapshot posterior ep53, configurado como paso 9 (§3.8.5). Las tres variables usan `fileNumber` correlacionado con `empleado`, sin fallback. La migración F3 inicial sí configuraba fallback del alta para `idPerson`; esa configuración fue superada, no su capacidad genérica. Un ID pendiente omite la operación dependiente y no revierte una alta confirmada. SIMULACIÓN distingue ausencia esperada (OMITIDO) de configuración inválida; REAL queda con incidencias. PaginationEngine cierra las trazas de errores de variables sin cambiar la propagación legacy de collect. Se conservan dependencias por reconciliación; no hay replanificación general por entidad ni espera/reintentos nuevos por consistencia eventual.

### 3.7 Consolidación (StagingToJsonTransform)

Implementa `ITransformStep` (handler `StagingToJson`, referenciado por
`Config_InterfaceSteps.TransformHandler`). Toma los datos inbound del lote actual y arma un
JSON por entidad de negocio según `Config_TransformMappings`:

- Con `EsClaveConsolidacion`: agrupa por valor del campo clave y **combina endpoints por
  igualdad de nombre de campo** (join N:1 tomando la primera fila por endpoint); los orígenes
  1:N se envuelven con `EsArreglo`. Sin clave para un endpoint, sus campos quedan `null`
  (join left explícito: la entidad no se descarta).
- Sin mappings `EsClaveConsolidacion`, falla. Filas sin alguna parte de la clave quedan fuera; si no puede formar ningún grupo con datos, falla.
- `RutaDestino` con puntos anida objetos (`Campos.Hora1`).

**Unidad de entrega**, declarada en el endpoint destino (`Config_EndpointParams`):

| Parámetro | Efecto |
|---|---|
| *(ausente)* | Un payload por entidad consolidada — el caso de un destino HTTP, donde cada registro es una petición |
| `PayloadPorLote` = `true`/`1`/`si`/`yes` | **Un solo payload** con el array JSON de todas las entidades del lote — pensado para `file://`, que así produce un archivo por corrida |
| `EnvelopeInformativo` = `true`/`1`… | Solo en modo lote: el array se envuelve en `{ meta, registros }`. `meta` lleva `loteID`, `interfaz`, `generadoEn` (UTC) y los contadores `recibidos/nuevos/modificados/sinCambios/entidadesEntregadas/descartadasPorFiltro` para que el consumidor reconcilie el archivo contra la bitácora. **Se ignora en modo entidad**, y ausente el parámetro el payload sigue siendo el array crudo (contrato estable) |

**Filtro por paso** (`Config_InterfaceSteps.Filtro`, evaluado por `FiltroCondiciones` sobre
la entidad ya consolidada, antes de encolar): condiciones `campo op valor` separadas por `;`
combinadas con AND; operadores `=` `!=` `~=` (contiene, sin distinguir mayúsculas)
`>` `>=` `<` `<=` (comparación textual) e `in` (lista por comas). Vacío = sin filtro. Es la
forma de acotar la entrega cuando la API de origen no ofrece filtro propio — no convierte al
motor en un ETL. Una expresión mal formada **hace fallar el paso** con
`[Transform] Filtro inválido …`; un filtro que descarta todo no genera archivo.

El handler reporta el embudo del paso (`RegistrosEntrada` = entidades consolidadas,
`RegistrosSalida` = entregadas, `RegistrosDescartados` = filtradas), que el Monitor usa para
el renglón Transform (§6.5).

#### 3.7.1 Reconciliación (ReconcileTransform)

Selecciona `ctx.ReconciliacionID` o, en su ausencia, la activa por interfaz. Requiere mappings y clave de consolidación. Lee staging **del lote actual**, acota izquierda por `EndpointsIzquierda` cuando existe y derecha por endpoint y `TenantPaso` informado. Resuelve parámetros del filtro antes de evaluarlo.

La identidad usa `CampoClave_Izquierda`/`Derecha` y su normalización; las claves compuestas separan partes con `;` en configuración y `||` en la clave resultante. Los atributos se comparan exclusivamente desde los pares activos de `Config_ReconciliacionCampos`.

- C1: clave válida no encontrada en una derecha con claves.
- C2: match único sin diferencias o sin campos comparados.
- C3: match único con diferencias.
- C5: clave normalizada vacía; filas sin clave de agrupamiento pueden excluirse antes.
- C6: derecha sin claves. Si hay candidatos y falta acción C6, falla **antes de encolar**.
- C7: múltiples matches derechos.
- C4: derecha no vista desde izquierda, incluida la influencia del filtro. Solo inserta ledger **NO-TOCAR**; no enruta la acción C4 ni implementa bajas.

C8–C16 son escenarios del análisis histórico, no ramas adicionales implementadas. `ENQUEUE` requiere destino; `SKIP`, `NOTOUCH` y `CUARENTENA` no entregan. Sin acción o sin destino para ENQUEUE se registra `OMITIDA`.

`Diferencias` aplica `Normalizacion.NormalizarComparacion` según la columna `Normalizacion` del par comparado, seguida de `StringComparison.Ordinal`; ausente/null/vacío equivalen a `""`. No hereda las transformaciones del payload. IF16 declara `digits` en los pares de documento del empleado y del subrecurso. C3 construye **todo el payload** con mappings comunes y del destino, constantes y la fila derecha para IDs. Ampliar comparaciones puede reenviar constantes y sobrescribir campos no modificados.

La configuración IF16 consultada el 12/11/2026 correlaciona empleado por legajo (`personIdExternal ↔ fileNumber`) pero compara solo `nationalId ↔ document`. Agregar nombre/apellido sigue pendiente. Véase [contexto-alta-empleados.md](contexto-alta-empleados.md) para las cuatro reconciliaciones y la separación entre evidencia y pendientes.

### 3.8 Entrega outbound (OutboundDispatcher)

- `DispatchAsync(ctx, endpointID)` drena la cola FIFO por endpoint destino y devuelve
  `(EnCola, Enviados, FalloResumen)` para que el paso registre su embudo y errores. Estados:
  `PENDIENTE`/`REINTENTO` → `ENVIADO` o `ERROR` (dead-letter tras `MaxIntentos = 3`; los
  fallos de infraestructura marcan `REINTENTO` **sin** consumir intento).
- **Tres transportes**, elegidos por el esquema de `URL_Base` del endpoint (el mismo
  `Config_Endpoints` sirve para llamar APIs y para declarar destinos):

| Esquema | Clase | Comportamiento |
|---|---|---|
| `http(s)://` | (rama HTTP) | POST/PUT con el token del provider; `HTTP_StatusCode` y respuesta quedan en la fila de cola |
| `file://C:\ruta` o `file://\\servidor\share` | `FileDestination` | Escribe un `.json` por payload: `integrarh_{yyyyMMdd-HHmmss}_{OutboundID}.json`, UTF-8 sin BOM, indentado, **escritura atómica** (`.tmp` + rename) para que un consumidor nunca vea un archivo parcial; crea el directorio si falta y guarda la ruta escrita en `RespuestaDestino`. Un fallo de IO sigue la misma política de reintentos |
| `sqlserver://servidor[\instancia]/basedatos` | `SqlServerDestination` | **UPSERT por payload** con `MERGE … WITH (HOLDLOCK)` construido desde `Config_EndpointColumnMappings` (ruta JSON → columna, con `TipoDato` y al menos una `EsClave`); la tabla destino viene del parámetro `TargetTable`. Los identificadores se sanitizan (anti-inyección). Fallas de conexión o de datos caen al mismo `REINTENTO`/`ERROR` que HTTP |

- **Validación temprana de configuración** en el destino BD (tabla presente, al menos un
  mapeo con clave) antes de iterar la cola: un error de configuración falla el paso con un
  mensaje claro en vez de dead-letterear payload por payload.
- **El drenado es por endpoint destino, serializado** (`_porDestino`, un mutex por
  `EndpointID_Destino`): la cola no reserva filas, así que dos interfaces en paralelo con el mismo
  destino leerían las mismas filas y entregarían dos veces el mismo payload (§10.6).
- El worker **`SalidaJsonCleanupWorker`** purga cada 6 h los `integrarh_*.json` más viejos que
  `SalidaJsonDiasRetencion` en cada directorio `file://` declarado
  (`GetFileOutputDirsAsync` incluye endpoints **inactivos** a propósito, para no dejar
  huérfanos); nunca toca archivos ajenos al patrón.
- `/cola` es de solo lectura; `ERROR` no vuelve a ser pendiente por ejecutar otra corrida. Un reenvío requiere analizar efectos previos y un procedimiento autorizado.
- El mutex es **por proceso**, no distribuido. La consulta drena PENDIENTE/REINTENTO de cualquier lote/interfaz del mismo endpoint, sin partición por tenant; no garantiza exactly-once entre Engines.
- `ctx.EsSimulacion` (`dryRun=true`) consulta pendientes por endpoint **y lote actual** y los marca `SIMULADO` antes de preparar auth/transporte, sin entregar HTTP/archivo/SQL Server. No consume cola de otros lotes; escribe el JSON en el log. La simulación sí persiste staging, logs, estado incremental y, con lote COMPLETADO, checkpoint. Dependencias sin ID pueden quedar `OMITIDO`.

#### 3.8.1 Catálogos y captura a demanda

`Staging_Catalogo` conserva referencias por endpoint/tenant/clave, separadas del staging transaccional. `Config_CatalogoDominios` y `Config_CodigoEquivalencias` alimentan `xlate:`. LEGACY no estricto conserva raw con advertencia si falta equivalencia; F3 permite bloquear por mapping (§3.8.2). Las filas MANUAL retiradas se reponen explícitamente al guardar, incluso sin cambio de hash; AUTO no las repone ni sobrescribe.

`PaginationEngine` exige array de catálogo e identidad no vacía/única entre páginas. Valida metadatos configurados y cantidad final antes de retirar ausentes; un error interrumpe el catálogo sin retirar, aunque páginas anteriores pueden haberse persistido. El fin por número de páginas usa `paginaActual - PaginaInicial + 1`, compatible con base cero y uno.

`database/migrate_maestros_demanda.sql` requiere una transacción del ejecutor, respaldo y procesos detenidos; aborta por ambigüedad, lotes/leases activos o configuración ajena al alcance. Se ensaya dos veces y preserva mappings, reconciliaciones, crosswalk e históricos. Prepara seis maestros generales y dos de geografía Argentina, todos GET, tenant de demo verificado e interfaces inactivas (525600 minutos, próxima ejecución 2099). No inicia el scheduler ni captura por sí sola.

La captura del bloque anterior validó 4.252 filas de ocho maestros en copia. Nacionalidades exige nueve páginas desde cero (`$.paginatedList`, `$.quantity`) y no contiene SIN DATOS. F3 resuelve nacionalidad/nacimiento con políticas diferenciadas y una nueva captura exclusiva en copia (§3.8.3), sin atribuir esa captura al entorno operativo. Véase [guía de Catálogos](guia-uso-catalogos.md).

El parche XML requiere publicar también dependencias transitivas y manifiestos (`.deps.json`), no solo las DLL de producto. La auditoría se ejecuta con `dotnet list IntegraRH.sln package --vulnerable --include-transitive`, sin suprimir NuGet Audit. La prueba SAML verifica firma válida y rechazo de alteración, sin certificado ni autenticación productivos.

#### 3.8.2 Políticas de ausencia y equivalencia por entidad

`TransformMapping` añade `ExigirEquivalencia=false` y `TratamientoVacio=LEGACY`. Las políticas se validan y persisten en todas las lecturas/escrituras y se conservan al clonar. LEGACY no estricto sigue la construcción anterior, sin cambiar globalmente `map:` ni `xlate:`.

Para `xlate:` se busca primero una equivalencia explícita, incluida la clave vacía. Si un origen informado carece de traducción vigente en ese tenant y se exige equivalencia, se bloquea. Si el origen está vacío sin equivalencia: OMITIR elimina propiedad, NULL emite null, BLOQUEAR devuelve incidencia y LEGACY conserva comportamiento previo. Cero/false no son ausencia; `EsObligatorio` se valida sobre el JSON final y ninguna política lo elude. Los guardianes de arrays se mantienen.

`EntidadJsonBuilder.ConstruirValidada` devuelve entidad e incidencias estructuradas `IncidenciaMapping(Campo,Dominio,Motivo)`. Reconcile y StagingToJson excluyen solo la entidad inválida y contabilizan bloqueos; los arrays por lote contienen únicamente entidades válidas. El envelope informativo incluye `bloqueadasPorValidacion`. Las incidencias no vuelcan el payload ni afirman conservación de raw si se bloquea. C2 sigue sin construir payload.

#### 3.8.3 Migración explícita F3 y ensayo aislado

Esquema y configuración son operaciones separadas, transaccionales e idempotentes:

- `EnsureVariablesSchemaAsync` prepara solo la tabla de variables y las dos columnas de política; el bootstrap reutiliza esa migración. Se actualizaron las provisiones SQLite/SQL Server mantenidas, sin validar runtime SQL Server ni convertirlo en repositorio operativo.
- `F3LegajoMigration.AplicarAsync(conexionAbierta, loteNacionalidades)` aplica configuración en una única transacción. No forma parte del arranque ni ejecuta HTTP. Identifica IF_LEGAJO, reconciliación, endpoints y mappings por claves naturales y referencias de pasos, no por IDs operativos. Aborta ante ambigüedad, baseline distinto, endpoint compartido por otra interfaz, referencia ausente o conflicto MANUAL, sin cambios parciales.
- Siembra `idPerson` con fallback y `idEmployee` sin él; sustituye las tres rutas de lectura y conserva los cinco aliases de mappings. Crea `nationality` y únicamente ARG → 1 para `idNationality`, ARG → 3 y vacío → 1 para `idCountryOfBirth`, con tenant del paso y referencias vigentes. Preserva MANUAL coincidente y su auditoría.
- Los cuatro mappings del empleado usan fuentes `nationality`/`countryOfBirth`, sin constante, con `xlate:` estricto y BLOQUEAR. No crea equivalencia vacía de nacionalidad. La excepción de país vacío corresponde al código SIN DATOS verificado. En modificación, bloquear nacionalidad ausente es resguardo explícito, no evidencia de obligatoriedad contractual. No cambia familiares, documentos, estado civil, históricos ni comparaciones.
- Exige captura local completa de nacionalidades: nueve páginas exitosas 0–8, totales concordantes, lote COMPLETADO y filas AUTO vigentes con ese lote/tenant. No admite copiar filas de otra base atribuyéndoles un lote local inventado.

`tools/F3Verification` es un ejecutable de ensayo, no un host de Engine/Web. `--capturar` abre la fuente fija `deploy/engine-alta/integrarh-alta-test.db` en ReadOnly, crea backup consistente en `sandbox/f3-*`, prepara esquema y usa PaginationEngine/AuthProviderFactory con contexto SIMULACIÓN. El transporte permite solo autenticación configurada y GET del maestro de nacionalidades, sin redirecciones ni scheduler/dispatcher. `--verificar` no usa red y solo acepta una copia `sandbox/f3-*/ensayo.db` y su lote local.

```powershell
# Reensayo sin red sobre la copia F3 ya capturada; no aplica configuración a deploy.
dotnet run --project tools/F3Verification/F3Verification.csproj --no-restore -- `
  "C:\Proyectos\API Integrator\IntegraRH" --verificar `
  "C:\Proyectos\API Integrator\IntegraRH\sandbox\f3-20261117-215046312\ensayo.db" 785
```

Para una nueva captura de ensayo se usa `<repositorio> --capturar`; requiere autorización de lectura del maestro y nunca ejecuta interfaces REAL. No volver a ejecutar siembras históricas como actualización.

Evidencia local F3: 203 identidades únicas, páginas 0–8, Argentina = 1, lote 785 **solo en copia**. Dos aplicaciones por ensayo, firma de configuración idempotente e invariantes de datos ajenos, `integrity_check=ok` y cero errores FK nuevos. El reensayo sobre copia ya migrada registró 79 errores FK previos: no se afirma ausencia de deuda referencial. `resultado.json` conserva SHA256 fuente/copia; la fuente permaneció intacta. Los JSON por página y ese informe están junto a `ensayo.db`. Estas pruebas no acreditan aceptación de payloads de empleado por el proveedor.

La aplicación operativa requiere autorización específica: hosts detenidos, respaldo consistente y SHA256 de base/artefactos, candidato verificado, sin lotes/leases activos, publicación completa que preserve configuración y claves, y captura propia auditada antes de activar equivalencias. La aplicación autorizada del entorno aislado se completó como se registra a continuación; no convierte el ejecutable de ensayo en una herramienta de despliegue general. UAT y las corridas REAL quedan para el usuario.

#### 3.8.4 Aplicación F3 al entorno aislado — 17/11/2026

- **Alcance:** únicamente `deploy/engine-alta`, `deploy/web-alta` y `deploy/engine-alta/integrarh-alta-test.db`. No se inició ni detuvo Web/Engine, no se abrió la base principal ni se dispararon interfaces REAL. Se confirmó ausencia de hosts/listeners, lotes EN_PROCESO, leases y cola PENDIENTE/REINTENTO; las 18 interfaces estaban y permanecieron inactivas.
- **Candidato:** exportación verificada del commit `9c7c918b1b06ed672c2f4cb4556120abdb49b481` en `buildcheck/f3-despliegue-20261117/candidato`. Build Debug de solución con `--warnaserror` y 596/596 pruebas, cero omitidas; TRX `candidato/tests/IntegraRH.Data.Tests/TestResults/f3-despliegue.trx`. Publicaciones completas de Engine/Web generadas con `--no-build --no-restore` desde ese candidato.
- **Respaldo local:** `buildcheck/f3-despliegue-20261117/base-anterior.db`, generado mediante backup SQLite y cotejado con la fuente, más 216 archivos con SHA256 en `archivos-anteriores/`. Incluyen configuración y posibles secretos: preservar sus permisos y no distribuir esta carpeta. El manifiesto `estado.json` conserva hashes y fases; la fase final es COMPLETADO. Todo este material es local e ignorado, no contenido de un clone ni procedimiento portable.
- **Captura autorizada:** al faltar nacionalidades en esta base, se autenticó exclusivamente contra el proveedor configurado y se realizaron nueve GET del maestro ep32, páginas 0–8, tenant 3710. El **lote 785 de la base aislada** terminó COMPLETADO en contexto SIMULACIÓN con **203 identidades**, sin envíos de empleados ni activación de interfaces. Es una captura nueva desde la API: que coincida el número 785 con el ensayo anterior no significa que se hayan importado sus filas o su evidencia. Países conserva la captura local anterior (ep24, lote 781).
- **Migración:** primero aplicada dos veces a una copia de la base con su captura local; luego se ejecutaron el esquema y `F3LegajoMigration.AplicarAsync` sobre el archivo aislado original, sin reemplazarlo por una copia de ensayo. Se comprobaron idempotencia, invariantes de datos ajenos, variables `idPerson`/`idEmployee`, tres rutas y cuatro mappings estrictos. `base-con-captura.db`, `ensayo-migracion.db` y `base-posterior.db` conservan las etapas locales.
- **Despliegue:** 183 artefactos de publicación copiados y cotejados mediante SHA256, incluyendo dependencias, manifiestos y SQLCipher nativo. Se preservaron configuración, claves y archivos locales ajenos a la publicación. El manifiesto estático de Web se ajustó a su propio `wwwroot`; 18 assets se resolvieron mediante el proveedor estático sin iniciar servidor.
- **Integridad:** `integrity_check=ok`; referencias FK preexistentes: 83 antes y 79 después, cero nuevas. No se realizó una reparación general de esa deuda de mappings. Se preservaron agenda, parámetros, cola, datos históricos, familiares y comparaciones.
- **Próximo test previsto al cerrar este despliegue (superado por §3.8.5):** legajo SSFF `10000002`, entonces sin ejecutar ni confirmar como inexistente en Visma. Verificar su `fileNumber` en el tenant correcto y comenzar con un ensayo autorizado en SIMULACIÓN. Para disparar desde la UI habrá que habilitar IF_LEGAJO y revisar antes su programación; una fecha futura no impide que se reprograme después de la corrida. La ejecución REAL queda exclusivamente a cargo del usuario. Un alta puede aportar `idPerson`, pero `idEmployee` exige una consulta posterior; no interpretar familiares omitidos como prueba de fallo del alta.

No hubo push, prueba de navegador ni UAT en esta entrega. El bloqueo inicial del auxiliar por permisos de creación de procesos ocurrió antes de abrir un lote; tras finalizarlo se repitió con el permiso correspondiente, sin duplicar capturas. No usar el auxiliar local ni sus respaldos para repetir la aplicación sin revisar su estado y el entorno.

#### 3.8.5 Adaptación IF16 con snapshot posterior

**Antecedente:** el usuario ejecutó el legajo `10000002` en SIMULACIÓN, lote 786, todavía con
23 pasos. Terminó COMPLETADO con 19 filas de staging y cero errores de validación. El payload
1167 de ep21 quedó SIMULADO, sin envío HTTP outbound. ep16 devolvió 15 empleados, ninguno con
ese `fileNumber`; las consultas SSFF de familiares/domicilio devolvieron cero filas. Los
subrecursos dependientes de IDs no acreditaron el recorrido integral. Esa simulación no
creó un empleado en Visma ni valida la configuración posterior.

**Cambio autorizado y aplicado:** solo configuración de IF16 en
`deploy/engine-alta/integrarh-alta-test.db`, sin modificar código productivo ni desplegar
binarios nuevos. Se conservan las cuatro reconciliaciones, sus comparaciones, constantes de
negocio, equivalencias y políticas F3.

| Elemento | Configuración aplicada |
|---|---|
| Lectura inicial | Paso 1, ep16, conserva snapshot para rec3 y modificación del empleado |
| Lectura posterior | Paso 9, StepID 1570, ep53 «LEGAJO Visma Snapshot Posterior» |
| Dependencia / alcance | `RequiereReconciliacionID=3`, tenant 3710, `ModoIncremental=0`, sin checkpoint |
| Contrato clonado | GET `/api/search-engines/employees`, PAGE_NUMBER desde 0, tamaño 25, 13 field mappings de ep16, mismos headers/params |
| `idPersonInicial` | ep16, campo `idPerson`; usado por mapping 631 de `person.id` en ep39 |
| `idPerson` | ep53, campo `idPerson`; subrecursos posteriores |
| `idEmployee` | ep53, campo `IdEmployee`; familiares posteriores |
| Variables | Tres activas INTEGER, igualdad local `fileNumber` ↔ parámetro `empleado`, sin fallback |
| Orden final | 24 pasos; los anteriores 9–23 se desplazan a 10–24 conservando StepID y demás campos |

La consulta de ep53 continúa siendo el search engine paginado del tenant completo. No se
agregó un filtro HTTP por legajo sin contrato verificado: el resolver selecciona localmente
la coincidencia del lote/interfaz/endpoint/tenant actuales. La lectura ocurre después de las
salidas 7/8, también para un empleado existente C2. El mapping 631 usa
`{{var:idPersonInicial}}` porque se construye antes de la segunda lectura.

**Razón técnica:** `InsertStagingAsync` agrega filas con INSERT. Repetir ep16 en el mismo lote
no reemplazaría su snapshot y podría duplicar coincidencias. `GetVariableSnapshotAsync`
consulta LIMIT 2 sin DISTINCT para detectar ambigüedad, incluso con IDs iguales. ep53 separa
ambos snapshots. El resolver se instancia por invocación: no comparte ausencias entre pasos.

**Respaldo y aplicación:** `tools/IF16PostRead` es un operador local acotado, no un host ni una
migración automática de arranque. Abrió la fuente en ReadOnly para backup SQLite consistente,
ensayó en copia y aplicó mediante transacción inmediata con guardas de actividad/agenda/cola.
Verificó firmas lógicas de todas las tablas no internas antes de cambiar, invariantes de datos
ajenos y concordancia del resultado con el ensayo antes de commit. No se reemplazó la base
original por la copia con datos sintéticos. `Config_Interfaces` y los históricos/cola se
preservaron íntegros; no se operaron hosts ni se hicieron llamadas HTTP.

**Evidencia local:** `buildcheck/if16-postread-20261118-025405824/` contiene `base-anterior.db`,
`ensayo.db` y `resultado.json`, fase APLICADO, hashes del respaldo/operador y firmas lógicas.
El nombre de carpeta usa UTC. El backup puede contener datos/credenciales: conservarlo
protegido y fuera de Git. El ensayo pasó **20 comprobaciones locales**, con repositorio y
resolver reales sobre datos sintéticos solo en copia: alta pendiente, existente, separación
de snapshots, JSON/URL, ID inicial, aislamiento por lote/tenant, duplicados y tipos inválidos.
Idempotencia e invariantes correctas; `integrity_check=ok`, 79 FK inválidas preexistentes antes
y después, cero nuevas. El operador compiló sin advertencias ni errores; no se repitió en
este ajuste la suite de 596 pruebas ni se ejecutó una nueva simulación operativa.

**Estado preservado al aplicar:** IF16 activa, próxima ejecución `2026-11-18 18:39:00` tal
como está almacenada, parámetros/lease/reserva nulos, último lote 786 y sin cola pendiente ni
corridas activas. Las demás interfaces estaban inactivas. Esto es una fotografía de cierre,
no una garantía permanente de agenda: una interfaz activa puede ejecutar por scheduler.

**Lectura final posterior:** IF16 apareció inactiva con próxima ejecución
`2026-11-18 19:39:00` y StepID 1571–1594 (paso 9: 1579). Son cambios posteriores a la
aplicación, no realizados por este operador. `SaveInterfaceStepsAsync` elimina/reinserta los
pasos al guardar, por lo que regenera sus claves; el patrón observado es compatible con ese
guardado, sin atribuir una acción a una persona. Se cotejaron los 24 pasos contra el ensayo,
excluyendo solo StepID: cero diferentes o faltantes. Variables, mapping de identidad y
ep53/field mappings conservan la configuración verificada. La consulta transaccional de
solo lectura `verificacion-final.sql` quedó junto al manifiesto: último lote 786, cero
interfaces activas, corridas/reservas/cola pendientes, integridad OK y 79 FK previas. No se
sobrescribieron estos cambios ni se alteró el manifiesto APLICADO, que conserva su evidencia
original. Esta observación final supera únicamente la fotografía de activación/agenda/StepID
anterior; no invalida el ensayo ni acredita una corrida de los 24 pasos.

**Límites y siguiente validación:** SIMULACIÓN no crea al empleado; el snapshot posterior
puede seguir sin IDs y dejar hijos OMITIDOS. En REAL, la visibilidad tardía de Visma también
puede dejar IDs pendientes: no se agregó espera ni retry por consistencia eventual. No se
crean datos SSFF ausentes ni se validan las constantes de negocio por agregar esta lectura.
La aceptación del alta y de cada subrecurso, y C2/idempotencia end-to-end, siguen pendientes.
Los disparos REAL corresponden al usuario. No repetir `--aplicar` con el manifiesto APLICADO
ni reaplicar `F3LegajoMigration` como comprobación: su baseline de dos variables con fallback
ya fue superado. No hubo commit, push ni prueba de navegador en esta adaptación.

### 3.9 Autodetección de campos (FieldMappingAutoConfigurator)

Usado por la CLI `autoconfig`/`fields` (y por el botón "Detectar campos" de la UI):
llama al endpoint real (resolviendo plantillas con `TemplateResolver`), muestrea
**multi-registro** (`FlattenMany`: explora N filas para ver campos que aparecen solo en
algunas), y propone/genera `Config_FieldMappings` con nombres legibles. `--force` regenera
borrando el mapeo existente; sin `--force` completa sin pisar lo editado.

### 3.10 Descubrimiento incremental (checkpoint)

Reduce qué se pide al origen en cada corrida: en lugar de traer el universo completo, el
motor genera un `$filter` server-side que pide solo los registros cuyo **campo de avance**
está en o más allá del último watermark observado. Es un mecanismo **genérico y tipado**
(ya no atado a un timestamp), **estructurado** (el motor redacta el filtro; el administrador
no lo escribe a mano) y de **avance por valor observado** (no por reloj).

**Dónde se configura.** En el endpoint inbound (`Config_Endpoints`), junto a `Ruta`, la UI
tiene la sección "Descubrimiento incremental (checkpoint)":

| Columna | Significado |
|---|---|
| `CheckpointHabilitado` | Activa el mecanismo para el endpoint |
| `CheckpointCampo` | Nombre del campo de avance; **debe coincidir con un `NombreCampoDestino` de los mappings activos** del endpoint (de lo contrario no se puede medir el MAX y el checkpoint se ignora con WARN) |
| `CheckpointTipo` | `datetime` \| `number` \| `text` (default `datetime`) |
| `CheckpointOperador` | `ge` (inclusivo, default) \| `gt` |

El watermark se persiste por par `(interfaz, endpoint)` en
`Config_InterfaceCheckpoint.UltimoCheckpoint` como **cadena canónica según el tipo**
(datetime `yyyy-MM-dd HH:mm:ss` UTC; number decimal invariante; text crudo). Ese formato
canónico es lexicográficamente ordenable en el caso datetime y comparable numéricamente en
el caso number, lo que hace correcto el MAX sin importar cómo lo haya emitido el origen.

**Normalización del origen (`CheckpointValue`, en Core).** El campo puede llegar codificado
de formas no comparables ni reutilizables — p. ej. SAP guarda `lastModifiedDateTime` como
sobre OData `/Date(1601968193000+0000)/`. Antes de medir o emitir, cada valor crudo se
**normaliza** a su forma canónica (acepta sobre OData, ISO-8601 y epoch-ms/s) y, al armar el
filtro, el canónico se **formatea** al literal que espera el origen (datetime →
`datetime'yyyy-MM-ddTHH:mm:ss'`, number → raw, text → `'…'` con escape `''`). Sin esto, un
MAX lexicográfico sobre el sobre `/Date(...)/` sería incorrecto.

**Semántica de avance.**
- **Cold-start:** no se agrega filtro de checkpoint; se mantienen los demás filtros, parámetros y límites. No equivale a consultar todos los empleados. Validar el sembrado del alcance elegido antes de habilitarlo.
- Con watermark: se genera `$filter = <Campo> <Operador> <literal>` y se **combina con AND**
  con un `$filter` ya configurado en `Config_EndpointParams`; `UrlBuilder` lo escapa al emitir
  la URL.
- El avance ocurre **solo** en lotes que cierran `COMPLETADO`: nuevo watermark = `MAX` del
  campo-checkpoint **efectivamente observado** en el staging del lote (vía
  `GetMaxCheckpointAsync`, normalizado por tipo), no la hora de la corrida. Si el lote no
  trajo filas parseables, el MAX es null y **no se avanza** (la próxima corrida re-queryea la
  misma ventana). La condición no excluye simulación: un lote SIMULACIÓN COMPLETADO también puede avanzar.

**Requisito del campo.** Debe ser **monótono/ordenable** (una marca de modificación, un
identificador secuencial, una versión) **y estar mapeado**, para poder medir el MAX y emitir
el literal. Un campo no ordenable vaciaría el filtro.

**Diferencia con `ModoIncremental` (§3.5).** Son capas distintas; combinarlas exige validar que no se pierdan snapshots o filas necesarias para consolidar y reconciliar. El checkpoint
es **request-side** — le pide al origen solo un subconjunto por valor del campo; el modo
incremental es **content-side** — hash por registro que marca `NUEVO`/`MODIFICADO`/`sin
cambios` y evita re-insertar lo idéntico. El checkpoint achica lo que se transfiere; el hash
achica lo que se consolida/entrega.

**Límites.** La generación del filtro apunta a sintaxis **OData v2** (`$filter`,
`datetime'…'`). Fuentes con otro lenguaje de filtro quedan fuera del mecanismo estructurado
y se configuran manualmente por `Config_EndpointParams`. No hay checkpoint compuesto
(multi-campo) ni operadores `lt`/`le`.

### 3.11 Mantenimiento y retención de datos

Borrar información histórica tiene **dos vías** que comparten el mismo motor de datos
(`SqliteRepository.PurgarHistoricoAsync`) pero difieren en si compactan o no.

**Qué se elimina (en ambos casos).** Lotes vencidos (`Log_ExecutionBatches.FechaInicio <= corte`)
y sus hijos en cascada, en este orden dentro de una transacción: `Staging_GenericData`,
`Log_ExecutionSteps`, `Log_PaginacionInbound`, `Outbound_PayloadQueue` (**solo** `Estado='ENVIADO'`)
y por último `Log_ExecutionBatches`. El `corte` es `datetime('now','-{dias} days')`.

**Qué NO se toca nunca.** Toda la familia `Config_*` (incluido `Config_InterfaceCheckpoint`, el
watermark), `Staging_RecordState` (estado incremental; `collect` lee staging, no esta tabla) y el outbound **no-`ENVIADO`**
(`PENDIENTE`/`REINTENTO`), aunque sea viejo. Por eso **purgar `Staging_GenericData` no re-dispara
la ingesta**: el checkpoint avanza por *valor observado* y persiste aparte del staging (§3.10).

**Vía manual — `/mantenimiento` (Web).** El operador fija días de retención, ve una **previsualización**
sin efectos (`GetPurgaPreviewAsync`: fecha de corte + conteos por tabla, no modifica nada), confirma y
**purga**. Esta vía corre `VACUUM` tras el commit para recuperar espacio del `.db`. Con
**`dias = 0`** el corte es "ahora" y se purga **TODO el histórico** (barrida total, útil para limpiar
el entorno tras tandas de pruebas); solo los valores negativos se rechazan. Como `VACUUM` reescribe
el archivo completo, se recomienda ejecutarla con el **Engine pausado** para evitar locks.

**Vía automática — `PurgaHistoricaWorker` (Engine).** BackgroundService de **retención por edad**,
**opt-in**: lee `IntegraRH:LotesDiasRetencion` (default **0 = desactivado**). Si está activo, hace una
primera pasada al arrancar y luego cada **6 h** (igual que `SalidaJsonCleanupWorker`). Llama a
`PurgarHistoricoAsync(dias, vacuum: false)`: **solo DELETE, sin VACUUM**, para no bloquear al propio
Engine que escribe. Es tolerante a fallos (un error de BD no lo mata; reintenta en el próximo tick).
No compacta: el espacio se recupera eventualmente con una barrida manual puntual.

| Clave (`IntegraRH:`) | Default | Efecto |
| --- | --- | --- |
| `LotesDiasRetencion` | 0 | Días de retención de lotes históricos para el worker automático. `<= 0` desactiva (opt-in). Solo DELETE, sin VACUUM. |
| `SalidaJsonDiasRetencion` | 30 | (Existente) Días de vida de archivos `integrarh_*.json` en destinos `file://` (§3.8). |

---

## 4. Autenticación

`IAuthProvider` (Core) → implementación por tipo en `Engine/Auth`, elegidos por
`AuthProviderFactory` según `Config_Authentication.TipoAuth`:

| Provider | Tipo | Mecánica | Columnas y parámetros |
|---|---|---|---|
| `BasicAuthProvider` | `BASIC` | Header `Authorization: Basic …` | `Username`, `Password` |
| `ApiKeyAuthProvider` | `API_KEY` | Header configurable | Columna `ApiKey`; params `KeyHeaderName`, `KeyPrefix` |
| `OAuthClientCredProvider` | `OAUTH_CLIENT_CRED` | POST token → cache en `Config_Authentication` hasta expiración | Columnas `AuthURL`, `ClientId`, `ApiSecret` (fallback `Username`/`Password`), `OAuthGrantType`; params `BodyFormat`, `UserFieldName`, `PassFieldName`, `IncludeGrantType` |
| `SamlBearerAuthProvider` | `OAUTH_SAML_BEARER` | Construye y firma assertion SAML 2.0 con certificado X.509 (`System.Security.Cryptography.Xml`) → canjea token | Columnas `AuthURL`, `ClientId`; params `CertificadoPath`, `CertPassphrase`, `AssertionUserId`, `AssertionExpSeconds`, `TokenExpSeconds` |

Puntos de diseño:

- **`SQL_SERVER` no es un provider HTTP**: es el tipo que marca la credencial de conexión
  (Username/Password de `Config_Authentication`) que consume `SqlServerDestination` para armar
  la cadena de conexión del destino outbound. Con `AuthID` nulo usa autenticación integrada de
  Windows. Por eso no aparece en `AuthProviderFactory`.
- **El token se cachea en la base** (`TokenActual` + `FechaExpiracionToken`); `TokenRefreshService` +
  `TokenRefreshWorker` lo renuevan proactivamente antes del vencimiento.
- **Parámetros por tenant**: las filas de `Config_AuthParams` admiten `TenantId`, permitiendo
  credenciales o identificadores de empresa distintos por tenant bajo la misma auth.
- **Cabeceras:** inbound y outbound agregan auth, SubscriptionKey y tenant, y después headers estáticos activos del endpoint. Estos últimos sobrescriben claves coincidentes del diccionario; evitar duplicados, también con distinto uso de mayúsculas.
- AuthID separados para claves API distintas del mismo gateway (una auth = una identidad).
- **Renovación serializada por `AuthID`**: `AuthProviderFactory.GetHeadersAsync` toma un mutex por
  credencial (`AuthLocks`) cuando el token no está vigente, relee la config dentro del lock y
  renueva adentro. Con interfaces en paralelo, dos corridas que compartan `AuthID` hacen **un solo
  login** y no se pisan `TokenActual` (§10.6). `BASIC` y `API_KEY` no escriben nada y van sin lock.

---

## 5. Seguridad implementada (IntegraRH.Data/Security)

Tres capas, todas transparentes para el código de negocio:

### 5.1 Cifrado del archivo (SQLCipher)

- `SqlCipherProvider` inicializa el bundle `e_sqlcipher` a nivel de proceso. `EncryptedDatabaseBootstrapper` resuelve la clave y construye el connection string con `Password=`. Con `CifradoEnReposo=false` se usa la ruta de apertura en texto plano.
- Con `CifradoEnReposo=true`, el bootstrap migra la base plana preparada en el primer arranque **sin key.dat** y comprueba dos gates. Con key existente, rechaza una base plana restaurada. El flag, no `AppMode` ni el nombre del entorno, decide si se ejecuta este control.

### 5.2 Llave por máquina (DPAPI)

- `DpapiPassphraseStore`: `ProtectedData.Protect(..., DataProtectionScope.LocalMachine)` sobre
  una passphrase aleatoria generada en el primer arranque; `key.dat` está en `AppContext.BaseDirectory` de cada proceso, no necesariamente junto a la base. Engine y Web deben resolver la misma clave. LocalMachine depende de la máquina y **no aísla por usuario**: requiere ACL.
- `IPassphraseStore` abstrae el almacén (existe implementación de test que fija la passphrase).
- La restricción `[SupportedOSPlatform("windows")]` se aplica a `Resolve`, `ReadExisting` y `GenerateAndPersist`, que usan DPAPI, no al constructor ni a `KeyFileExists`. `EncryptedDatabaseBootstrapper.Prepare` conserva el rechazo explícito fuera de Windows cuando se usa este almacén. El ajuste de anotaciones elimina CA1416 innecesarias en sus consumidores; no cambia la criptografía ni hace portable el cifrado.

### 5.3 Arranque y provisionamiento

`EncryptedDatabaseBootstrapper` orquesta el orden en cada inicio de Engine o Web:

```
Sin key.dat → exigir base plana con schema → generar clave DPAPI → cifrar (deja .plain.bak)
Con key.dat → desproteger y abrir base cifrada; no recifrar una base plana restaurada
Verificar cipher_version y fallo de lectura sin clave → activar/verificar WAL
Si existe secrets.enc → descifrar con INTEGRARH_SECRETS_PASSPHRASE → inyectar → borrar lógicamente
Ruta secrets: INTEGRARH_SECRETS_FILE o directorio del binario/secrets.enc
```

- Preparar la base de entrega sin credenciales, PII, staging ni cola de demo es una responsabilidad operativa, no una limpieza automática del paquete. `.plain.bak`, logs y exportaciones requieren protección propia. El borrado de secrets no garantiza destrucción física.
- Backup consistente con ambos procesos detenidos/conexiones cerradas o mecanismo validado. `.db` + `key.dat` no ofrecen restauración portable en otro equipo; reprovisionar secrets no recupera una base cuya clave se perdió.
- **El nombre de las columnas es parte del contrato.** La ventana horaria se llama `HoraInicio`
  (y `HoraFinPermitida`) en la base, en el DDL y en las queries. Los DDL de provisionamiento
  arrastraron hasta 2026-10-28 el nombre `HoraInicioPerm<U+200B>itida` con un zero-width space
  incrustado: la base nacía sin `HoraInicio` y el scheduler fallaba en el primer tick con
  `no such column`. `EnsureSchemaAsync` **sanea** ese nombre (`ALTER TABLE … RENAME COLUMN`,
  conservando el dato) en cualquier base que aún lo tenga, y `SchemaCanonicalTests` rechaza
  nombres de tabla/columna no-ASCII en el schema canónico para que no vuelva a colarse.
- Los tests de estas cuatro clases viven en `IntegraRH.Data.Tests`
  (`DatabaseEncryptionMigratorTests`, `EncryptedDatabaseBootstrapperTests`,
  `SecretsInjectorTests`, `SqlCipherGateTests`, con `FixedPassphraseStore`).

---

## 6. Interfaz web (IntegraRH.Web)

### 6.1 Composición

Blazor Server (`AddRazorComponents().AddInteractiveServerComponents()`), bootstrap propio en
`wwwroot/css/app.css` (patrón elástico de layout) y Bootstrap Icons locales. El bootstrap de
datos usa el mismo `AddIntegraRHData`/bootstrapper que Engine: **Web y Engine abren la misma
base cifrada de forma concurrente** (WAL de SQLite; revisar "database is locked" si cambia
el modo de acceso).

### 6.2 Modos de operación

`AppMode` lee `IntegraRH:Modo` (`Desarrollo` si falta). Establecer `Cliente` explícitamente al distribuir; el default permite edición, no es una barrera de seguridad:

| Modo | Páginas de configuración | Staging / contenido de payloads | Edición |
|---|---|---|---|
| `Desarrollo` | visibles (Authentication, Endpoints, Mappings, Transforms, Interfaces) | visibles y exportables | sí |
| `Cliente` | ocultas por completo en nav y rutas | ocultas — ni siquiera se consultan (§6.5) | solo lectura |

El modo controla la UI; la protección en reposo la decide `CifradoEnReposo`, de forma
independiente.

### 6.3 Relación Web ↔ Engine

**No hay API ni RPC entre ambos procesos.** Cuando la UI necesita acciones que requieren
llamar a APIs reales (detectar campos, probar auth), levanta el ejecutable del Engine como
**proceso hijo** (`Process.Start` con `dotnet exec` sobre `IntegraRH.Engine.dll`, ruta por
`IntegraRH:EngineDllPath`), le pasa los argumentos CLI y **parsea su stdout** (los marcadores
del modo `fields --json`). Le inyecta además `IntegraRH__DatabasePath` y
`IntegraRH__CifradoEnReposo` como variables de entorno para que opere sobre la misma base.

### 6.4 Páginas

`/` Dashboard · `/interfaces` + `/interfaces/{id}` (pipeline con edición de pasos: overrides
de body y tenant, `ModoIncremental`, `Filtro` del transform, activación por renglón y botón
**⚡ Ejecutar ahora** con confirmación en dos tiempos) · `/endpoints` · `/authentication` ·
`/mappings` · `/transforms` · `/tenants` · `/monitor` · `/logs` + `/logs/{lote}` (§6.5) ·
`/cola` (traza de entrega vista globalmente, §6.6) ·
`/estadisticas` · `/mantenimiento` (purga con vista previa y confirmación).

Layout: shell de altura fija (`100vh`, sidebar y contenido con scroll independiente) y
utilidades elásticas `.nf-page` / `.nf-fill` / `.nf-grid` para páginas dominadas por una
grilla larga (Logs, detalle de lote). Marca visible "IntegraRH" en logo y títulos; los
nombres técnicos de archivos se conservan donde son exactos (p. ej. mensajes de error que
mencionan `IntegraRH.Engine.dll`).

F3 añade **Variables de contexto** en `/transforms` para la interfaz seleccionada y controles de equivalencia/vacío por mapping. Los guardados son independientes y se relee únicamente el conjunto guardado. El clonado copia variables con nuevos IDs/InterfaceID conservando endpoints y políticas, mantiene el clon inactivo y no informa éxito completo si falla una copia. La baja lógica conserva configuración; la FK de variables elimina sus filas al borrar físicamente la interfaz.

La edición de un destino `file://` o `sqlserver://` en `/endpoints` adapta el formulario:
oculta lo propio de HTTP (método, tipo de body, JSONPath, paginación, headers), muestra badge
distintivo, y en el caso BD expone la grilla de mapeo payload→columna con su marca de clave.

### 6.5 Detalle de lote: vista única de pipeline

`/logs/{lote}` (`LogDetalle.razor`) **no tiene tabs**: muestra una cabecera compacta y una sola
tabla con un renglón por paso, en orden real de ejecución (por `PasoNumero`, §2.3), con el
embudo `Entrada → Salida`, `Descart.`, `Unidades` y duración. Una tira de flujo sobre la tabla
resume el recorrido (`GeoVictoria Punchs ListPending (2) → Transform (2) → Salida (1)`).

Cada renglón expande su propio drill-down (uno a la vez), de modo que ningún dato aparezca
dos veces en la pantalla:

| Renglón | Detalle que muestra | Fuente |
|---|---|---|
| Inbound (uno por endpoint de origen) | páginas con HTTP/contadores/error (transporte) **y** grilla de registros en staging con exportación CSV (datos) | `Log_PaginacionInbound` + `GetStagingDetalleLoteAsync` |
| Transform | payloads JSON producidos, pretty-printed con vista previa truncada y **Descargar .json** | `Outbound_PayloadQueue.PayloadJSON` |
| Salida (dispatch) | entregas por payload: Estado (`ENVIADO`/`REINTENTO`/`ERROR`), intentos, HTTP, respuesta (en `file://`, la ruta escrita), fecha, error | `GetLotePayloadsAsync` |

Los pasos `SYNC_TENANTS` y `AUTH_REFRESH` aparecen como renglones con el mismo tratamiento.

**Puerta de privacidad** (modo `Cliente`, §6.2): las filas de staging y el contenido de los
payloads **nunca se traen a memoria** — `GetLotePayloadsAsync(lote, includePayload: false)`
omite la columna `PayloadJSON` en la consulta y `GetStagingDetalleLoteAsync(limit: 0)` devuelve
solo conteos. Las trazas de entrega siguen visibles; respuestas y errores **pueden contener PII**. Tampoco se garantiza ausencia de PII en logs de consola/archivo, especialmente en simulación.

**Contadores de la cabecera**: reflejan el **lote completo**, no la ingesta. Cuando el lote
tiene renglones de pipeline se derivan de ellos — `Recibidas` (entrada inbound), `En staging`
(salida inbound), `Entregadas` (salida del transform) y `Enviados n/m` (rojo si algún payload
no quedó entregado). El desglose de novedad (`nuevos`/`modificados`/`sin cambios`) vive en el
renglón inbound. Solo para lotes históricos sin rastreo de pipeline la cabecera cae al
fallback con los contadores de ingesta de `Log_ExecutionBatches`, que es lo único que guarda
esa tabla.

### 6.6 `/cola`: la traza de entrega sin ir lote por lote

`/logs/{lote}` responde "¿cómo fue este lote?"; `/cola` (`Cola.razor`) responde "¿qué se perdió?".
Un payload que agota `MaxIntentos` queda en `ERROR` y el dispatcher **deja de reclamarlo para
siempre**: sin esta vista, la única forma de descubrirlo es abrir lotes uno por uno.

- **Consulta**: `GetColaOutboundAsync(estado, endpointID, loteID, limit, includePayload)` sobre
  `Outbound_PayloadQueue` con `LEFT JOIN` a `Config_Interfaces` y `Config_Endpoints`, más recientes
  primero. El `LEFT JOIN` es a propósito: una carta muerta cuyo endpoint fue borrado tiene que
  seguir apareciendo (con etiqueta `(destino N borrado)`), no desaparecer de la pantalla.
- **Conteos**: `GetColaOutboundEstadosAsync` agrupa por `Estado` sobre **toda** la cola y la UI
  genera los chips a partir de esos valores, no del enum `EstadoOutbound` — la cola admite estados
  que el código no escribe (`CANCELADO` se aplica a mano) y perderlos de vista sería ciego justo
  en el caso que hay que auditar.
- **Dashboard**: `GetDashboardCountsAsync` suma `ColaEnError` y `ColaReintento`; `ColaEnError > 0`
  dispara una alerta con enlace a `/cola`.
- **Privacidad**: el JSON viaja solo con `includePayload: true` (la pantalla no lo pide); el contenido
  del payload se sigue viendo en el detalle del lote, sujeto a la puerta de modo `Cliente` (§6.2).
- **Solo lectura**: no hay botón de re-encolar ni de cancelar. Reenviar un payload cuyo `ENVIADO`
  ya surtió efecto en el destino es exactamente el riesgo de doble entrega que esta pantalla busca
  hacer visible, así que esa acción sigue siendo un procedimiento manual sobre la BD.

**Razor y literales vacíos**: `Cola.razor` usa la constante `SinFiltro` en lugar del literal `""` dentro
de atributos y mueve los ternarios de clases a métodos de `@code`. Un literal de cadena vacío dentro
de un atributo entre comillas dobles rompe el parseador y encadena errores CS0841/CS0103 sobre todos
los campos del bloque `@code`, que parecen no tener relación con la causa.

---

## 7. Pruebas y desarrollo local

### 7.1 Suite de pruebas (`tests/IntegraRH.Data.Tests`)

- xUnit 2.9.2 sobre **bases SQLite temporales por fixture** (`TestDbFixture` crea el subset
  de schema que las queries del repositorio necesitan; mantenerlo sincronizado ante columnas
  nuevas, ver §2.4). Usa el bundle SQLCipher con passphrase fija de test
  (`FixedPassphraseStore`).
- El proyecto de pruebas referencia también `IntegraRH.Engine` (para probar destinos y
  workers del motor desde acá); los helpers `internal` del Engine se exponen con
  `InternalsVisibleTo("IntegraRH.Data.Tests")` en vez de hacerse públicos.
- Cobertura principal (inventario orientativo, no cifra de pruebas ejecutadas en esta revisión):
  - **Configuración y tenants**: `RepositoryLookupTests`, `GetTenantsTests`,
    `TenantHealthTests`, `TenantsEnRiesgoTests`, `TenantSweepTests`,
    `EndpointsSyncTenantsTests`.
  - **Scheduler (§10.6)**: reserva de trabajo y lease (`SchedulerClaimTests`) y guardas del
    paralelismo — mutex por destino y por `AuthID` (`GuardasParalelismoTests`).
  - **Outbound**: cola y estados (`OutboundQueueTests`), lectura global de la cola para `/cola`
    — filtros, nombres con `LEFT JOIN`, estados que el código no escribe (`CANCELADO`) y los
    conteos del Dashboard (`ColaOutboundTests`), destino archivo y retención
    (`OutboundFileTests`), destino BD — parsing de URL, anti-inyección de identificadores,
    generación del `MERGE`, conversiones de tipo (`SqlServerDestinationTests`), persistencia
    de mapeos de columna (`EndpointColumnMappingsRepoTests`) y trazas de entrega del lote
    (`LotePayloadsTests`).
  - **Transform**: modo lote vs. entidad, envelope y filtro con su embudo
    (`StagingToJsonModoLoteTests`), gramática del filtro en aislamiento
    (`FiltroCondicionesTests`), validaciones del trigger manual (`InterfaceTriggerFiltroTests`),
    primitiva de reconciliación y sus clases C1–C4 (`ReconciliacionTransformTests`).
  - **Resiliencia y tiempos**: breaker aislado por host (`HostCircuitBreakerRegistryTests`),
    barrido de lotes huérfanos (`LotesHuerfanosTests`) y `Duracion_Ms` no negativa entre relojes
    de SQLite y .NET (`DuracionLogTests`).
  - **Plantillas y aplanado**: collect con filtros y override de body
    (`DynamicCollectTests`), `JsonFieldFlattenerTests`.
  - **Cifrado y provisionamiento**: `SqlCipherGateTests`, `EncryptedDatabaseBootstrapperTests`,
    `DatabaseEncryptionMigratorTests`, `SecretsInjectorTests`.
  - **Schema y mantenimiento**: `SchemaCanonicalTests` (que los schemas canónicos y el
    fixture no deriven, que ningún nombre de tabla o columna lleve caracteres invisibles, y
    que el arranque repare una base provisionada con el nombre histórico
    corrupto — §5.3) y purga histórica con vista previa (`PurgaHistoricaTests`).
- F3 añade `InterfaceVariableTests`, `AusenciasF3Tests` y `F3MigrationTests`: guardado/relectura/clonado, esquema/configuración idempotentes, rollback MANUAL, aislamiento de interfaz/lote/tenant/correlación, fallback confirmado con transporte de prueba, separación de IDs, JSON/URL, bloqueos por entidad y regresiones C1/C3/C2. Los transportes de prueba impiden red real.
- Verificación F3 anterior: build completo, incluida Web, y **594/594** pruebas, cero omitidas; cuatro advertencias entonces pendientes. TRX histórico local: `tests/IntegraRH.Data.Tests/TestResults/f3-final.trx`.
- Cierre de limpieza: candidato exportado del índice a `buildcheck/limpieza-20261117`, cuyo árbol coincide con el de `4d426e8` (`b140aa599a2cc09a4cf6ae2cff6e5420216b5546`). Build Debug de solución y, por separado, de `tools/F3Verification/F3Verification.csproj` con `--warnaserror`: cero advertencias. **596/596** pruebas, cero fallos/omisiones; TRX local: `buildcheck/limpieza-20261117/tests/IntegraRH.Data.Tests/TestResults/limpieza-completa.trx`. Estos artefactos no viajan en un clone.
- Las tres xUnit1031 se corrigieron con `async Task`/`await` en dos pruebas. Se ajustaron las anotaciones DPAPI (§5.2), retirando dos supresiones CA1416 innecesarias en Engine/Web, sin agregar otras. Se añadieron pruebas de construcción sin generar `key.dat` y de reutilización de passphrase DPAPI en Windows. El test de rechazo fuera de Windows retorna temprano en Windows: esta corrida **no demuestra validación runtime en Linux** ni resuelve por sí sola toda deuda histórica de concurrencia.
- `tests/tools/InstanciasLocales.Tests.ps1`: **72 comprobaciones correctas** de identificación, consulta, `-WhatIf`, revalidación y propagación de errores, con dobles y controles estáticos de batches. No inició ni detuvo procesos reales ni abrió bases operativas.
- No se ejecutó navegador, UAT, migración SQL Server ni despliegue. La actualización de estos manuales reutiliza la evidencia del cierre; no constituye otra corrida de la suite.

Comandos para repetir la verificación de código desde la raíz, sin iniciar hosts; avanzar al siguiente solo si el anterior termina correctamente:

```powershell
dotnet build IntegraRH.sln -c Debug --warnaserror
dotnet test tests/IntegraRH.Data.Tests/IntegraRH.Data.Tests.csproj -c Debug --no-build
dotnet build tools/F3Verification/F3Verification.csproj -c Debug --no-dependencies --warnaserror
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/tools/InstanciasLocales.Tests.ps1
```

Compilar F3Verification no ejecuta su captura/migración. Los tests usan datos temporales; no son una prueba operativa de servicios ni de APIs reales.

### 7.2 Comandos habituales (PowerShell; `;` no `&&`)

```powershell
# Build de toda la solución
dotnet build IntegraRH.sln

# Antes de iniciar cada proceso, fijar la misma base absoluta ya preparada y su cifrado.
# Estos comandos arrancan servicios y pueden ejecutar interfaces; requieren autorización.
$env:IntegraRH__DatabasePath = Join-Path (Get-Location) 'deploy\engine-alta\integrarh-alta-test.db'
$env:IntegraRH__CifradoEnReposo = 'false' # solo para esta base de prueba plana
# Engine en desarrollo
$env:DOTNET_ENVIRONMENT="Development"; dotnet run --project src/IntegraRH.Engine

# Web en desarrollo (https 53010 / http 53011)
$env:ASPNETCORE_ENVIRONMENT="Development"; $env:ASPNETCORE_URLS="https://localhost:53010;http://localhost:53011"
dotnet run --project src/IntegraRH.Web --no-launch-profile

# CLI de autodetección
dotnet run --project src/IntegraRH.Engine -- fields 16 --json
dotnet run --project src/IntegraRH.Engine -- autoconfig 18 --force --tenant geovictoria_cl

# Publish self-contained para cliente
dotnet publish src/IntegraRH.Engine -c Release -r win-x64 --self-contained `
    -p:PublishSingleFile=true -o publish\IntegraRH-cliente
```

**Trampa conocida:** los procesos en ejecución pueden trabar DLL de salida. Antes de compilar sobre esas rutas, identificar las instancias y coordinar su cierre. Los comandos `dotnet run` anteriores no necesariamente son reconocidos por el helper de §7.3; no asumir que «sin coincidencias» significa que todo está detenido.

**Entorno habitual de demo:** `subir-aislado.bat` inicia los binarios ya publicados de `deploy/engine-alta` y `deploy/web-alta`, con base `deploy/engine-alta/integrarh-alta-test.db`, cifrado deshabilitado y Web en `https://localhost:53020` / `http://localhost:53021`. No compila ni publica y no implica simulación; puede consultar/enviar a APIs reales. Los comandos CLI anteriores tienen efectos reales; no son verificaciones documentales de solo lectura.

### 7.3 Herramientas de entorno

- `sqlite3.exe` en la raíz (inspección manual; no abre bases cifradas — es prueba, no bug).
- `sandbox/mock-server.mjs` — API REST falsa para pruebas end-to-end locales, con su base
  `integrarh-sandbox.db` y scripts `*.mjs` de preparación/verificación.
- `sandbox/demo-geovictoria-json.sql` — semilla histórica que borra y reinserta pasos, mappings y parámetros de la demo GeoVictoria → JSON. No es una migración operativa ni debe ejecutarse para verificar documentación; requiere una base de prueba y revisión de alcance.
- `tools/make-secrets.ps1` — genera `secrets.enc` (requiere PowerShell 7+).
- `database/export_to_sqlite.ps1` y scripts SQL de migración/semilla para armar bases. Su presencia no autoriza aplicarlos a una instalación existente.
- `sandbox/q-mappings-schema.sql` — consulta de estructura versionada; validada solo sobre SQLite `:memory:` con tabla sintética, no sobre datos operativos.
- `database/migrate_validacion_trazabilidad_sqlserver.sql` — migración versionada, cotejada estáticamente con `database/schema_sqlserver.sql`, **sin ejecución contra SQL Server**. No crea un repositorio operativo SQL Server ni sustituye las migraciones SQLite.

**Arranque local versionado (Windows):**

| Herramienta | Base y binarios | Controles y límites |
|---|---|---|
| `subir-aislado.bat` | Base plana `deploy/engine-alta/integrarh-alta-test.db`; DLL absolutas en `deploy/engine-alta` y `deploy/web-alta`; Web 53020/53021 | Exige `dotnet`, ambas DLL y base existentes antes de iniciar. No compila/publica; fija Development y cifrado false |
| `subir-principal.bat` | Base `src/IntegraRH.Engine/integrarh.db`; DLL absolutas en `src/*/bin/Debug/net8.0`; Web 53010/53011 | Exige `dotnet` y base existente; compila solución Debug antes de iniciar. Fija Development; el cifrado depende de configuración y overrides efectivos |

Ambos solicitan el arranque de Engine y Web en consolas separadas; **no certifican salud ni impiden duplicados**. El preflight de presencia no valida integridad de base, publicación completa, dependencias ni disponibilidad de puertos. El scheduler puede ejecutar APIs REAL. Son herramientas de desarrollo/demo, no instaladores ni gestores de servicios de cliente. Compilar código no actualiza `deploy/`; publicar exige un procedimiento independiente y autorizado.

**Consulta y parada local:** `bajar-aislado.bat` y `bajar-principal.bat` delegan en `tools/detener-instancia.ps1` y propagan su código de salida. Ejemplos que **no detienen procesos**:

```powershell
.\bajar-aislado.bat -SoloConsultar
.\bajar-principal.bat -SoloConsultar
.\bajar-aislado.bat -WhatIf
.\bajar-principal.bat -WhatIf
```

- El helper usa `Win32_Process` y reconoce la DLL absoluta como argumento de aplicación de `dotnet.exe`, o el `ExecutablePath` exacto del apphost correspondiente a las rutas de la tabla. No basta que una subruta aparezca en cualquier argumento.
- No reconoce deliberadamente rutas relativas, otras copias/configuraciones/directorios ni administra Windows Services. La ausencia de coincidencias solo significa «sin procesos identificables por estas reglas»; no certifica ausencia de otras instancias.
- Sin `-SoloConsultar`/`-WhatIf`, solicita confirmación mediante `ShouldProcess` (`ConfirmImpact=High`) y ejecuta una **parada forzada**. Puede interrumpir una ejecución: coordinar antes el cierre y la recuperación; no equivale a apagado ordenado ni a backup consistente.
- Tras confirmar revalida identidad, línea de comando y fecha de creación/inicio; espera la salida hasta 15 segundos. Los errores se propagan, no se silencian. `ExecutionPolicy Bypass` en los wrappers afecta solo al proceso PowerShell, no a la política persistente.

### 7.4 Cierre de limpieza y archivos locales

El inventario del 17/11/2026 clasificó **287 archivos originalmente sin versionar**: 186 artefactos quedaron ignorados con patrones específicos; seis fuentes se incorporaron a Git (cuatro batches, consulta de estructura y migración SQL Server); **95 históricos se conservaron locales, visibles y sin versionar**. El helper de parada y sus pruebas son dos archivos nuevos, adicionales a esos 287. No se borraron archivos ni se ignoró `sandbox/` completo.

Los 95 históricos incluyen 31 seeds, 23 consultas, 13 probes Visma, nueve scripts `ws*`, cinco fuentes F25Verification, tres triggers de simulación, tres fuentes de particionado, dos migraciones históricas y seis procedimientos puntuales. No son 95 fallos ni scripts certificados para uso actual: requieren revisión individual antes de reutilizarlos. El inventario detallado local está en `buildcheck/inventario-limpieza-20261117.csv`; no es requisito ni contenido de un clone.

`.gitignore` excluye publicaciones/temporales identificados, `TestResults`, capturas y restos de particionado, sin ocultar genéricamente fuentes SQL/PowerShell/JavaScript/C#. Los archivos sin versionar tampoco viajan por Git aunque no estén ignorados. Word/PDF son derivados locales; ver [README §17](../README.md#17-llevar-el-proyecto-a-otra-computadora).

Commits locales de esta limpieza:

- `fd226a4`: exclusión acotada de artefactos.
- `4a0fa34`: herramientas de instancias locales y pruebas.
- `b9df6ae`: migración de trazabilidad SQL Server.
- `4d426e8`: correcciones de asincronía/plataforma y pruebas DPAPI.

No hubo push, despliegue ni cambios en las bases principal o aislada operativa. La actualización documental posterior no modifica ese alcance.

**Versionado posterior de consultas históricas:** se incorporan 15 fuentes SQL de diagnóstico de `sandbox/`, sin resultados ni datos de la instalación. Se comprobaron contra `database/schema_sqlite.sql` en SQLite `:memory:`, con `PRAGMA query_only=ON` después de crear el esquema vacío. Esto verifica sintaxis y columnas; no acredita datos, significado de IDs ni resultados operativos.

| Consultas incorporadas | Alcance |
|---|---|
| `q-if16-doc.sql`, `q-if16-doc2.sql`, `q-if16-doc3.sql` | Configuración, pasos, reconciliaciones, endpoints y mappings de IF16 |
| `q-ep16-fields.sql`, `q-mappings-id.sql`, `q-rel-fields.sql`, `q-rel-nationalid.sql` | Mappings de endpoints/interfaces de referencia |
| `q-marital-config.sql`, `q-marital-endpoints.sql` | Configuración del estado civil |
| `q-captura-marital.sql`, `q-doc-bloqueo.sql`, `q-gender-staging.sql`, `q-marital-payloads.sql`, `q-state.sql`, `q-verify-ok.sql` | Diagnósticos históricos de staging, lotes o cola |

Son consultas de solo lectura, **no herramientas genéricas ni migraciones**. Los IDs de interfaces/endpoints/lotes están ligados a la demo: revisar antes de usarlas en otra base. Sus salidas pueden contener PII, rutas, constantes o respuestas; mantenerlas locales y protegidas, sin versionarlas. Para una consulta autorizada de una base plana, usar apertura `-readonly`; SQLite estándar no abre una base SQLCipher. No se ejecutaron sobre las bases operativas durante esta incorporación.

De los 95 históricos retenidos al cierre anterior, estas 15 consultas pasan a Git y **80 archivos permanecen locales sin versionar**. Los restantes incluyen consultas con datos personales literales o columnas obsoletas, semillas/migraciones de configuración previa, sondeos con POST/PUT, procedimientos operativos y herramientas ligadas a diffs o bases históricas. Incorporarlos requiere revisión/adaptación específica; no se borran ni se ocultan. Por ejemplo, `q-gender-error.sql` consulta `ParametrosEjecucion` en `Log_ExecutionBatches`, columna ausente del esquema; `q-ep34.sql` y otras consultas conservan nombres antiguos. No se modificaron para aparentar compatibilidad.

---

## 8. Guía de extensión

### 8.1 Agregar un tipo de autenticación

1. Nuevo valor en `TipoAuth` (Core/Enums) con su XML-doc.
2. Implementar `IAuthProvider` en `Engine/Auth` (obtener/renovar token o cabeceras;
   documentar los nombres de `Config_AuthParams` que consume).
3. Registrarse en `AuthProviderFactory` y en el refresco (`TokenRefreshService`) si es
   renovable.
4. UI: opción en `/authentication` y campos según tipo.

Si el tipo no es un mecanismo HTTP sino una credencial que consume otro componente (el caso
de `SQL_SERVER`, que usa `SqlServerDestination`), se omite el paso 2 y 3: se documenta en §4
quién la consume y la factory no la registra.

### 8.2 Agregar un transformador

1. Implementar `ITransformStep` en `Engine/Orchestration` (`HandlerName` único).
2. Registrarlo como singleton de `ITransformStep` en `ServiceCollectionExtensions` del
   Engine (el `Orchestrator` desambigua por `TransformHandler` del paso; hay ejemplos
   comentados que muestran el patrón).
3. Exponer el nombre en la combo `TransformHandler` del editor de pasos.
4. Si el paso consume o produce conteos, reportar el **embudo** en el `StepResult`
   (`RegistrosEntrada` / `RegistrosSalida` / `RegistrosDescartados`) — el Monitor lo muestra
   tal cual; dejarlos en `null` significa "este tipo de paso no lo reporta" y la UI pinta "—".

### 8.3 Agregar un transporte de salida

El patrón de `FileDestination` y `SqlServerDestination`:

1. Clase static en `Engine/Http` con un método de detección puro
   (`EsRutaArchivo` / `EsSqlServer(urlBase)`) sobre el esquema de `URL_Base`, más el método
   de entrega que devuelve un resumen para `RespuestaDestino`.
2. Nueva rama en `OutboundDispatcher.DispatchAsync`, **antes** de iterar la cola: validar la
   configuración del destino (parámetros obligatorios, mapeos, al menos una clave) para que un
   error de setup falle el paso con mensaje claro y no dead-letteree payload por payload.
3. Reutilizar intacta la semántica de cola: `UpdateOutboundEstadoAsync` con
   `ENVIADO`/`REINTENTO`/`ERROR`; **no** crear una segunda cola ni un estado propio.
4. Sanitizar todo identificador que se interpole en SQL (la regla de `collect` aplica igual
   acá); los valores, siempre parametrizados.
5. UI: en `/endpoints`, condicionar el formulario al esquema (ocultar lo de HTTP, mostrar los
   parámetros y mapeos propios) y dar badge distintivo.
6. Pruebas en `IntegraRH.Data.Tests` con referencia al Engine (helper `internal` visible por
   `InternalsVisibleTo`).

### 8.4 Agregar un placeholder de plantilla

Extender `TemplateResolver` (Core del §3.6). Si requiere datos de otros pasos, seguir el
patrón de `collect`: resolver contra el repositorio con el lote actual, validar identificadores de columna
contra `^Value[0-9]{3}$` y parametrizar valores. Definir explícitamente la política ante cero resultados;
no emitir listas vacías que invaliden el request. Véanse las diferencias RAW/OData en §3.6.

### 8.5 Agregar una columna de configuración

Checklist de los 4 puntos (§2.4): ambos schemas SQL, lista de
`MigrarColumnasAuditoriaAsync`, `TestDbFixture`, más modelo (`Config*`), SELECT/INSERT del
repositorio y binding en la página correspondiente. La migración idempotente hace que el
cambio se aplique solo al reiniciar el Engine sobre bases existentes.

### 8.6 Agregar una página

`Components/Pages/X.razor` con `@page`, `PageTitle` con marca "IntegraRH", entrada en el
nav de `MainLayout` (respetando `@if (Mode.EsDesarrollo)` si es de configuración) y, si es
de grilla larga, el patrón `.nf-page/.nf-fill/.nf-grid`.

---

## 9. Deuda conocida y pendientes

**Pendientes vigentes de la demo (12/11/2026):** incorporar y validar `firstName ↔ name` y `lastName ↔ lastName` en la comparación del empleado; auditar payload completo, constantes, nulos, fechas y normalización; validar update de familiares e identidades mutables de hijos; definir descubrimiento automático y correlación para múltiples empleados. Ninguno se implementó por actualizar estos documentos.

La tabla siguiente conserva el historial de deuda y resoluciones de octubre. Sus conteos de pruebas, commits y estados de entorno **no son una verificación nueva**. Las descripciones operativas de §§2–7 prevalecen.

| Ítem | Detalle |
|---|---|
| ~~`README.md` desactualizado~~ **RESUELTO 2026-10-29** | Se retiraron las bitácoras de sesión (§16–23 del README); quedó como introducción técnica (§1–15) con un §16 que apunta a estos documentos como fuente canónica |
| ~~`appsettings.Development.json` del Engine~~ **RESUELTO 2026-10-29** | Se revirtió el `DatabasePath` absoluto al relativo (`integrarh-dev.db`) antes de commitear; quedó solo la config legible del scheduler (`MaxInterfacesEnParalelo`, `LeaseEjecucionSegundos`, `SalidaJsonDiasRetencion`) |
| ~~Árbol de trabajo sin commit~~ **RESUELTO 2026-10-29** | El árbol (~65 archivos desde `e69f705`) se particó en 8 commits temáticos: scheduler §10.6, outbound, transform, auth, web, docs, sandbox y limpieza de README. Solo la punta garantiza build/tests (218/218); los intermedios no son bisectionables porque los archivos "espinilla" mezclan temas |
| Destino SQL Server sin E2E real | `SqlServerDestination` está cubierto por pruebas unitarias (parsing, `MERGE`, conversiones) pero **no** se ejecutó contra una base SQL Server de verdad; falta el ensayo end-to-end con conexión y DDL del cliente |
| Filtro del transform es del lado del motor | `Filtro` descarta después de recibir: no puede recuperar registros que la API de origen ya consumió por su propio checkpoint (GeoVictoria `ListPending`). Aceptable para un consumidor único de la cola; en producción hace falta un filtro server-side del proveedor |
| Lotes históricos en el Monitor | Los registrados antes de la numeración por `OrdenPaso` y de las columnas de embudo se ven con el orden de inserción viejo y "—" en Entrada/Salida/Descart. No se migran: es rastro de una ejecución pasada |
| Filtro por campo no mapeado | `collect` exige que el campo exista en `Config_FieldMappings` activo; no hay acceso directo a `ValueNNN` por diseño (anti-inyección) |
| Comparadores textuales | `>`/`<` sobre staging comparan como texto: correcto para `yyyyMMdd`/`HHmmss`, no para números con distinto ancho de dígito |
| Transformadores de ejemplo | `GeoVictoriaToJsonTransform` / `SFEmployeesSyncTransform` referenciados comentados en DI: decidir si se materializan o se eliminan |
| Paquete con CVE | `System.Security.Cryptography.Xml` 8.0.4 (usado por la firma SAML) reporta advertencias NU1903 de gravedad alta en el build: evaluar actualizar a la versión parcheada más reciente |
| UI en red | La Web no tiene autenticación propia; se asume localhost o red controlada (documentado como fuera de alcance funcional). Es el bloqueante principal para cualquier publicación hosted — ver §10.2 |
| ~~Visibilidad del claim en la UI~~ **RESUELTO 2026-10-29 (§10.6 pieza 4)** | `Interfaces.razor` e `InterfaceDetalle.razor` muestran "En ejecución (instancia, lease hasta hh:mm)" y deshabilitan "⚡ Ejecutar ahora" cuando hay reserva vigente |
| ~~Lote `EN_PROCESO` huérfano tras caída~~ **RESUELTO 2026-10-29 (§10.6 pieza 5)** | `EngineWorker` barre los lotes `EN_PROCESO` sin lease vigente al arrancar y cada ~2 min, y los cierra como `INTERRUMPIDO` (junto con sus steps/páginas abiertos) |
| Variantes de schema conviviendo en `database/` | `schema_sqlite.sql` (el canónico: se publica en la raíz y lo usa el instructivo), `init_sqlite_clean.sql`, y las variantes de SQL Server (`schema_sqlserver.sql`, `schema_sqlserver_IntegraRH.sql`, `schema_missing_tables.sql`, `seed_data.sql`). Desde 2026-10-28 todas usan el mismo nombre de columna para la ventana horaria (`HoraInicio`, ver §5.3), pero **solo el canónico está cubierto por tests**: las variantes de SQL Server no se aplican contra una instancia real y pueden volver a derivar |
| `Migrations/schema_sqlite.sql` derivado | Está más viejo que `database/schema_sqlite.sql` (le falta `Filtro`); hoy el desvío lo tapa la migración idempotente de columnas, pero el archivo de migración sigue siendo fuente de confusión |
| Tests sensibles a carga paralela | `EncryptedDatabaseBootstrapperTests` falla de forma intermitente (2 de 3 corridas de la suite completa sin los tests nuevos, y 1 de 4 con ellos), siempre en tests distintos de esa clase y **pasando cuando corren aislados**. No lo introduce el cambio de scheduler; investigar el cruce entre `SqliteConnection.ClearAllPools()` y la migración plana→cifrada en colecciones paralelas |
| Paralelismo: límites vigentes | SQLite sigue teniendo un escritor. El breaker API ya es por host; los mutex de auth/cola siguen siendo internos al proceso y no resuelven entrega exactamente una vez entre instancias |
| Guion de demostración | La demo GeoVictoria → JSON está funcional y verificada; falta el guion paso a paso (pantallas y qué decir en cada una) y un `sandbox/demo-reset` que deje la interfaz en estado inicial de un solo comando |

---

## 10. Ruta de publicación como SaaS

Análisis estratégico originado en octubre de 2026, **no una capacidad SaaS implementada ni un compromiso de plazos**. El detalle
ejecutivo para la discusión de negocio está en `docs/memo-ruta-saas.md`; esta sección es el
registro técnico.

### 10.1 Qué significa "tenant" hoy

El sistema ya tiene un concepto de tenant, pero **no es una cuenta de cliente**. `Config_Tenants`
cuelga de `AuthID`: un tenant es una unidad de negocio / credencial dentro de una instalación del
cliente cuyos datos se extraen. El relevamiento de octubre registró 18 filas bajo autenticaciones de Visma y GeoVictoria; no es un conteo actualizado. La partición de **propiedad SaaS** no existe. La siguiente tabla conserva el análisis estructural de ese relevamiento; una columna de tenant operativo no demuestra autorización ni aislamiento de cliente:

| Tabla | Columna de tenant | Consecuencia |
|---|---|---|
| `Config_Endpoints`, `Config_InterfaceSteps`, `Staging_GenericData`, `Staging_RecordState`, `Config_Tenants` | Sí | El dato operativo y la config de endpoints saben de qué unidad de negocio hablan |
| `Config_Interfaces` | **No** | Qué se ejecuta no pertenece a nadie |
| `Log_ExecutionBatches`, `Log_ExecutionSteps`, `Log_PaginacionInbound`, `Outbound_PayloadQueue` | **No** | El rastro de ejecución y la cola de entrega no son particionables |
| Usuarios, roles, cuentas | **No existen** | No hay tabla ni modelo de identidad |

El modelo mental del producto es **"una instalación por cliente, con N unidades de negocio
adentro"**. Eso es legítimo y define qué camino de SaaS sale barato.

### 10.2 Bloqueantes verificados en el código

- **La Web no tiene autenticación.** `Program.cs` solo registra `UseHttpsRedirection`,
  `UseStaticFiles` y `UseAntiforgery`: no hay `AddAuthentication` ni `AddAuthorization`, ni
  login, ni reclamación de identidad. El documento funcional ya declara "se asume localhost o
  red controlada". Expuesto tal cual, cualquiera con acceso al puerto ve credenciales
  enmascaradas, configuración y datos personales en staging.
- **Scheduler con claim ya implementado** (§3.3 y §10.6). Dejó de ser el bloqueante serial original; resta evaluar capacidad, aislamiento y coordinación de entregas entre procesos.
- **Acoplamiento de sistema de archivos entre Web y Engine.** `Mappings.razor` ejecuta
  `IntegraRH.Engine.dll` como **proceso hijo** (autodetección de campos), resolviendo la ruta con
  heurísticas que suben desde `bin/…` hasta la raíz. Web y Engine no son desplegables de forma
  independiente.
- **Sin contenedores ni CI/CD**: no hay `Dockerfile`, `docker-compose` ni pipeline de build.
  El flujo de publicación es `dotnet publish` self-contained por máquina.
- **Salidas a disco local**: el transporte `file://` escribe en rutas del servidor
  (`C:\Temp\salidas\json`). En un hosting compartido eso no es entregable al cliente.
- **`AppMode` es global por proceso** (`Desarrollo` / `Cliente`): la puerta de privacidad que no
  carga cuerpos de payload en memoria se aplica por despliegue, no por inquilino.
- **Migraciones de esquema ad-hoc**: `EnsureSchemaAsync` con `ALTER` condicionales y
  `Schema_Version` sin historial versionado ni reversión.

### 10.3 Activos que ya valen para un servicio hosted

- **Mecanismos configurables**: endpoints, pasos, mappings, filtros y parámetros se guardan en base. Incorporar un cliente también requiere aislamiento, identidad, claves, operación y validación de contratos; no se reduce a insertar filas.
- **Cola de salida con semántica de entrega**: FIFO por destino, reintentos con tope,
  dead-letter y circuit breaker por host (§3.8), sin reencolado desde la UI. Es la parte difícil de la
  integración asíncrona y ya está testeada.
- **Trazabilidad por lote / paso / página con embudo** (§6.5), sujeta a retención y al alcance de cada registro; el ledger es de mejor esfuerzo.
- **Cifrado en reposo configurable y DPAPI LocalMachine** (§5). Modo Cliente restringe staging/payloads, pero respuestas y logs pueden contener PII. Requiere ACL y protección de acceso Web.
- **Separación Core / Data / Engine / Web y pruebas automatizadas**: base para evaluar cambios; no permite deducir por sí sola su costo ni cobertura completa.

### 10.4 Ruta A — Celdas: una instancia aislada por cliente

Propuesta: una celda Web + Engine y base por cliente con plano de control. La implementación actual de DPAPI requiere Windows; usar contenedores Linux exige sustituir el almacén de claves y validar despliegue/recuperación. No es un paquete disponible hoy.

- **Ventaja propuesta**: conserva el tenant operativo por instalación. Una base por cliente facilita separación, pero no basta sin procesos, identidad, claves, ACL y destinos de salida aislados. El costo y la aceptación del cliente deben evaluarse.
- **Cambios necesarios**: separar Web y Engine en servicios hermanos (eliminar el proceso hijo y
  exponer la autodetección como job del Engine o como endpoint interno); agregar un transporte de
  salida a object storage (S3/Blob), que encaja en el diseño actual de dispatch por esquema de
  `URL_Base` (§3.8) sin tocar la cola; identidad delante de la Web (proxy de autenticación del
  hosting o `AddAuthentication` con OIDC); distribución de secretos por instancia (hoy
  `make-secrets.ps1` manual).
- **Estimación**: «semanas» fue una apreciación del análisis original, no un plazo validado ni vigente. Requiere diseño y dimensionamiento.

### 10.5 Ruta B — Multi-tenant compartido en una sola base

- **Cambios necesarios**: `tenant_id` en todas las tablas de configuración y bitácora (incluidas
  `Config_Interfaces` y las `Log_*`), tabla de clientes, usuarios y roles, autenticación y
  autorización reales, resolución de inquilino por request **y por job**, migración a PostgreSQL o
  SQL Server (SQLite no admite la concurrencia de escrituras compartida), herramienta de
  migraciones versionadas, concurrencia y cuotas por inquilino, y aislamiento de radio de
  explosión para que un cliente con una API lenta no congele a los demás.
- **Estimación**: «meses» fue una apreciación histórica, no un compromiso. El cambio afecta propiedad de datos, autorización y operación y requiere una estimación nueva.

### 10.6 Cambio independiente: scheduler con reserva de trabajo

> **Estado: implementado y verificado (2026-10-28; piezas 4 y 5 el 2026-10-29).** El
> comportamiento del Engine es el descrito en §3.3; lo que sigue conserva el razonamiento del plan
> y marca qué se hizo distinto.

Es el único bloqueante que sirve para **ambas** rutas y que además resuelve limitaciones que hoy
ya sufre una instalación on-premise. Se puede hacer sin decidir el modelo de negocio.

**Cinco piezas:**

**Pieza 1 — Claim atómico.** Dos columnas nuevas en `Config_Interfaces`: `EjecutandoPor TEXT NULL`
   (identificador de instancia, formato `máquina:pid`) y `LeaseHasta TEXT NULL` (instante UTC).
   El "leer pendientes y tomar la primera" se reemplazó por un único `UPDATE` que solo toma filas
   con `EjecutandoPor IS NULL` o `LeaseHasta < datetime('now')`, sobre la misma condición de
   pendiente de §3.3. Implementado en `SqliteRepository.ReclamarInterfacePendienteAsync`:

   ```sql
   UPDATE Config_Interfaces
      SET EjecutandoPor = @instancia,
          LeaseHasta    = datetime('now', '+' || @segundos || ' seconds')
    WHERE InterfaceID = (SELECT InterfaceID FROM Config_Interfaces
                          WHERE EsActivo = 1
                            AND (EjecutandoPor IS NULL OR LeaseHasta < datetime('now'))
                            AND (ProximaEjecucion IS NULL OR datetime('now') >= ProximaEjecucion)
                            AND time('now','localtime')
                                BETWEEN COALESCE(HoraInicio,'00:00:00')
                                    AND COALESCE(HoraFinPermitida,'23:59:59')
                          ORDER BY ProximaEjecucion ASC
                          LIMIT 1)
      AND (EjecutandoPor IS NULL OR LeaseHasta < datetime('now'))
   RETURNING InterfaceID;
   ```

   El `AND` externo reimprime la condición porque el subselecto y el `UPDATE` evalúan en instantes
   distintos. SQLite serializa los escritores, así que este `UPDATE` es una reserva válida sin
   locks distribuidos.
   - Se usó `RETURNING` (en lugar de `changes()` + una releída) porque la reserva y la obtención
     del id tienen que ser un solo statement. **Requerimiento verificado**: el runtime empaquetado
     (`SQLitePCLRaw.bundle_e_sqlcipher` 2.1.11) acepta `UPDATE ... RETURNING`; lo confirman los
     tests de `SchedulerClaimTests` y el arranque real del Engine contra la base de desarrollo.
     No hizo falta el fallback de `BEGIN IMMEDIATE` en dos pasos.
   - Para el camino por id explícito se agregó `ReclamarInterfaceAsync(id, instancia, lease)`
     (atómica, devuelve `false` si otro la tiene), usado por `Orchestrator.ExecuteAsync(id)`.

**Pieza 2 — Lease con refresco.** El claim vence solo y se renueva mientras la corrida vive. Sin esto, un
   Engine que muere a mitad deja la interfaz bloqueada para siempre. Implementado como
   `SqliteRepository.RenovarLeaseAsync(id, instancia, lease)` — que solo extiende si el dueño
   sigue siendo el que llama — invocada en loop desde `Orchestrator.RenovarLeaseLoopAsync` con
   `PeriodicTimer` cada `máx(15, lease/3)` segundos.
   - `LeaseEjecucionSegundos` (default 300, piso 60) es configurable; el Engine imprime en el
     arranque el lease y el período de latido en efecto, porque el valor se puede sobrescribir por
     variable de entorno y sin esa línea no es observable.
   - Si un refresco no aplica, la reserva ya no es de esta instancia: se **deja de refrescar** pero
     la corrida en curso continúa y entrega. Abortar a mitad era peor que un lease dudoso.
   - La liberación no es un camino aparte: `ActualizarProximaEjecucionAsync` limpia
     `EjecutandoPor`/`LeaseHasta` en el mismo `UPDATE` que reprograma.

**Pieza 3 — Concurrencia dentro del Engine.** El tick reclama hasta `MaxInterfacesEnParalelo` huecos de un
   `SemaphoreSlim` y los despacha **sin await** (quedan en una lista para poder esperarlos al
   apagar). El claim impide otra reserva mientras permanece vigente; no elimina el posible solapamiento tras perder el lease con una corrida todavía viva.
   - Tope por config, **default 1** en el código: con 1 el comportamiento es exactamente el del
     loop serial de siempre, así que el riesgo de la instalación existente no depende de que el
     paralelismo se estrene el mismo día del despliegue.
   - **No paraleliza dentro de una interfaz**: los pasos siguen en orden `OrdenPaso` (el ciclo
     inbound → transform → outbound se cierra en la misma interfaz por decisión de diseño) y las
     páginas de un inbound restan secuenciales, porque el checkpoint del proveedor
     (GeoVictoria `ListPending`) y el FIFO de la cola no admiten interleaving.
   - **Los singletons de orquestación ya eran aptos**: `Orchestrator`, `PaginationEngine`,
     `OutboundDispatcher` y `StagingToJsonTransform` no tienen campos mutables de instancia
     (solo dependencias inyectadas y helpers `static` puros); el estado de cada corrida vive en
     `IntegrationContext`, que se crea por ejecución. No hizo falta refactor de DI.
   - **Guarda de tokens (resuelta)**: el loop serial protegía por accidente la escritura de
     `Config_Authentication.TokenActual`. La serialización se puso en
     `AuthProviderFactory.GetHeadersAsync` con `AuthLocks` (un `ConcurrentDictionary<int,
     SemaphoreSlim>` por `AuthID`, singleton): solo las auth renovables (`OAUTH_CLIENT_CRED`,
     `OAUTH_SAML_BEARER`) toman el lock, y adentro se relee la credencial (doble chequeo) y se
     renueva. Elegir este punto en lugar de `TokenRefreshService` cubre a los cinco consumidores
     del helper, no solo al worker de refresco.
   - **Guarda de doble entrega outbound (resuelta, era el caso crítico)**: la cola se drena **por
     destino**, no por lote — `GetPendingOutboundAsync` es un `SELECT` sin reserva
     (`WHERE EndpointID_Destino = @EndpointID AND Estado IN ('PENDIENTE','REINTENTO')`).
     `OutboundDispatcher.DispatchAsync` ahora envuelve el drenado en un mutex por
     `EndpointID_Destino` (`_porDestino`, mismo patrón que arriba); el cuerpo original pasó a
     `DrenarAsync`. Se optó por serializar el dispatch y no por reservar filas con un estado
     `'EN_TRI'`, que conserva el estado de la cola intacto.

**Pieza 4 — Separar "disparo manual" de "colgado" (hecho en la UI, 2026-10-29).** Con el claim, el estado
   en vuelo ya es explícito en la base y lo devuelven los repositorios. Las páginas lo pintan:
   `Interfaces.razor` muestra un badge "En ejecución" con el dueño y el vencimiento del lease
   (`title="Reservada por …, lease vence hh:mm"`) y deshabilita el botón "⚡ Ejecutar ahora" cuando
   hay reserva vigente; `InterfaceDetalle.razor` repite el indicador junto al estado. La predicate
   vive en el modelo (`ConfigInterface.EstaEnEjecucion`: dueño no vacío **y** `LeaseHasta` en el
   futuro, comparado contra `DateTime.UtcNow` porque la reserva se guarda en UTC), así que un lease
   **vencido** ya no cuenta como en ejecución y el botón vuelve a habilitarse. En octubre el trigger solo alteraba la agenda; actualmente `TriggerInterfaceAsync` actualiza también `ParametrosEjecucion` y exige interfaz activa (§3.3). Una reserva vigente se respeta independientemente de la agenda.

**Pieza 5 — Barrido de lotes huérfanos (hecho, 2026-10-29).** El lease libera la **interfaz**, pero un
   Engine que muere a mitad deja su **lote** en `EN_PROCESO` para siempre. `EngineWorker` llama a
   `SqliteRepository.BarrerLotesHuerfanosAsync` al arrancar y luego cada ~2 min (4 tics): cierra
   los lotes `EN_PROCESO` cuyo claim no tiene lease vigente, junto con sus steps (`INICIADO`) y
   páginas (`EN_PROCESO`) todavía abiertos, y los marca `INTERRUMPIDO` con la causa en
   `MensajeErrorGeneral`. El predicado por interfaz (`NOT EXISTS` de un lease futuro) hace que el
   barrido respete lotes con reserva vigente. Si una corrida sigue viva después de vencer el lease, puede marcarse interrumpida: no se comprueba la vida real del proceso.
   `INTERRUMPIDO` es un estado nuevo, deliberadamente **no** cuenta como `FALLIDO` en las
   estadísticas (una muerte del Engine no es una falla de la integración); las pantallas de lotes lo
   colorean en gris oscuro y el filtro de `Logs` lo incluye como opción.

**Límites que el cambio no elimina:**

- **Escrituras SQLite**: WAL mantiene **un escritor a la vez**. La espera por bloqueo no evita errores al agotar el timeout; `SQLITE_BUSY` sigue siendo posible. El beneficio del paralelismo depende de que el cuello esté en las APIs y no en la escritura de la base.
- **Evolución posterior del breaker:** `IntegraRH.Api` usa retry y breaker por host (`HostCircuitBreakerRegistry`). `IntegraRH.Auth` tiene política de retry propia. La limitación original del breaker global ya no describe la composición actual.
- **Rate limits del proveedor**: dos interfaces distintas contra la misma API del vendor ahora
  duplican concurrencia real. Antes estaban separadas por el loop.

**Migración (aplicada)**: dos columnas nullable agregadas a `database/schema_sqlite.sql`,
`database/schema_sqlserver.sql` (paridad) y `src/IntegraRH.Data/Migrations/schema_sqlite.sql`, y a
la lista de `MigrarColumnasAuditoriaAsync` que corre desde `EnsureSchemaAsync` (el precedente ya
usado con `BodyTemplate` y `Filtro`, §2.4). En una base existente quedan `NULL` = nada en
ejecución, y las columnas se crean solas en el primer arranque del Engine nuevo — verificado contra
la base de desarrollo, que no las tenía. El fixture de tests (`TestDbFixture`) también las trae.

**Pruebas (18 nuevas para este cambio; 218 en la suite)**:
- `tests/IntegraRH.Data.Tests/SchedulerClaimTests.cs` — reclamos concurrentes disjuntos sobre el
  mismo conjunto pendiente; una interfaz no se solapa consigo misma; lease vencido libera la
  interfaz; el refresco solo lo puede el dueño (y tras un traspaso el dueño viejo deja de
  refrescar); reprogramar limpia el claim; `GetInterfacesPendientesAsync` excluye la reclamada y
  el detalle expone el dueño; la reserva por id no duplica el disparo manual; y no se reclama lo
  futuro, lo inactivo ni lo fuera de ventana horaria.
- `tests/IntegraRH.Data.Tests/GuardasParalelismoTests.cs` — **dos interfaces con el mismo destino
  no duplican entregas** (4 payloads, dos drenados concurrentes → 4 envíos, nunca 2 en vuelo) y
  destinos distintos sí se solapan; **dos corridas con la misma credencial vencida hacen un solo
  login** y quedan con el mismo token; credenciales distintas renuevan en paralelo; token vigente
  no dispara login.
- `tests/IntegraRH.Data.Tests/LotesHuerfanosTests.cs` — el barrido cierra un lote `EN_PROCESO` de
  una interfaz libre junto con su step `INICIADO` y su página `EN_PROCESO`, dejando intactos los
  `EXITO`/`COMPLETADO`; respeta un lote cuya interfaz tiene lease vigente (no lo toca); cierra el
  lote cuyo lease venció; y es idempotente (segunda pasada no re-procesa ni pisa un `COMPLETADO`).
- Verificación en vivo (Engine de desarrollo, base real, `MaxInterfacesEnParalelo = 3`):
  columnas creadas por la migración al arrancar; dos interfaces reclamadas a la vez por el mismo
  proceso (`PERSONAL:pid`) con los dos lotes iniciando en el mismo segundo (una de 89 s ya no
  demora a la otra); latido observado extendiendo el lease (22:00:29 → 22:00:49 con lease 60);
  claim liberado y reprogramado al terminar; y **kill violento a mitad** → la reserva quedó con
  lease vigente, un Engine nuevo la respetó hasta que venció y retomó la interfaz
  (`COMPLETADO`, 1352 registros).
- Verificación en vivo de las piezas 4 y 5 (2026-10-29): sembrando un claim con `LeaseHasta` futuro
  en `Interfaces`/`InterfaceDetalle`, el HTML prerenderizado por el Web muestra el badge "En
  ejecución" con el dueño y deshabilita "⚡ Ejecutar ahora" en esa fila (las filas sin claim siguen
  habilitadas), y con el lease ya vencido el badge desaparece — el caso libre se comporta bien. Para
  el barrido, el lote `EN_PROCESO` real que había dejado el kill de la sesión pasada (lote 600,
  interfaz 6 sin claim) pasó a `INTERRUMPIDO` en el primer arranque del Engine nuevo, con su único
  step `INICIADO` y su única página `EN_PROCESO` cerrados igual y los `EXITO`/`COMPLETADO` intactos;
  el log registró "Barrido de lotes huérfanos: 1 lote(s) EN_PROCESO cerrados como INTERRUMPIDO" y
  no quedó ningún `EN_PROCESO` al terminar.

**Costo**: la reserva por interfaz fue la parte chica; el trabajo fue identificar y cerrar los dos
agujeros que la serialidad del loop tapaba (token por `AuthID` y drenado por destino). Las piezas 4
(UI) y 5 (barrido de lotes colgados) se completaron el 2026-10-29; del cambio de scheduler original
ya no queda nada pendiente.

### 10.7 Decisiones pendientes

- La orientación conceptual es A (celdas); faltan diseño y validación operativa. No supone autorización de implementación ni desplaza la prioridad actual de demo manual por legajo.
- Si la identidad la aporta el hosting (proxy/OIDC por delante) o pasa a ser producto propio.
- Dónde aterrizan las salidas: object storage compartido, o si `file://` sigue siendo un destino
  válido solo para instalaciones locales.
- Cómo validar capacidad y entrega multi-instancia sobre el scheduler ya implementado, sin confundir claim de interfaz con reserva de filas outbound.

---

*Fin del documento. Para el modelo de distribución e instalación en cliente, ver el
"Instructivo de implementación en cliente"; para las capacidades orientadas a negocio, la
"Documentación Funcional".*
