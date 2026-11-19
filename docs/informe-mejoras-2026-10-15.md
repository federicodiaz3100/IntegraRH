# Informe histórico de análisis y oportunidades de mejora — IntegraRH (hoy IntegraRH)

> **Nota de vigencia — 17/11/2026:** se conserva el informe y sus resultados originales. No constituye una nueva revisión de código ni un diagnóstico actualizado de todos los hallazgos. «Hoy», cifras, líneas de código y plazos del cuerpo refieren al 15/10/2026, salvo anotaciones posteriores fechadas.
>
> El estado operativo se describe en [documentación técnica](documentacion-tecnica.md), [documentación funcional](documentacion-funcional.md) y [contexto de la demo](contexto-alta-empleados.md). Marca actual: **Integra·RH — Integration Manager**, producto de BlatoRH; internos IntegraRH conservados.
>
> Evoluciones contrastadas para la adecuación documental: cola PENDIENTE/REINTENTO por destino y pantalla de consulta; unificación/migración de HoraInicio; scheduler con claim/lease, indicador Web y barrido de huérfanos; assets locales; breaker de API por host. F3 añadió variables por interfaz y políticas de ausencias. El cierre posterior de limpieza registró 596 pruebas .NET, 72 comprobaciones de herramientas y compilación sin advertencias; su alcance está en el manual técnico §7. Esto no declara resuelto el resto del backlog ni convierte este informe en una nueva auditoría. Los resultados **67/68 y 70/71** permanecen como evidencia histórica.
>
> Precauciones del código vigente: la Web no tiene autenticación propia; modo Cliente y cifrado son independientes; key.dat se ubica junto a cada binario y usa DPAPI LocalMachine. SIMULACIÓN escribe estado local, incluido hash/checkpoint según configuración; desde F2.5 procesa solo pendientes del lote actual y conserva los ajenos. En REAL, la cola por destino puede incluir otros lotes/interfaces. Logs/respuestas pueden contener PII. Respaldar y migrar exige un procedimiento consistente y recuperable, no solo copiar DB/key.dat. La actualización documental no acredita despliegue, aplicación operativa de F3 ni UAT.

**Fecha:** 15/10/2026
**Alcance:** Solución completa (`IntegraRH.Core`, `IntegraRH.Data`, `IntegraRH.Engine`, `IntegraRH.Web`, `IntegraRH.Data.Tests`, schemas SQL)
**Metodología:** Revisión integral del código fuente (lectura completa de archivos), análisis por dimensión (robustez, seguridad, rendimiento, arquitectura, pruebas) y verificación en primera persona de los hallazgos críticos contra el código real.

**Leyenda de verificación:**
- ✅ — Verificado directamente sobre el código (lectura/hexdump propios).
- 🔎 — Reportado por el análisis, consistente pero no re-verificado línea a línea.

---

## 1. Resumen ejecutivo

El sistema está bien concebido (separación Core/Data/Engine/Web, Dapper sobre SQL dinámico justificado, SQLCipher + DPAPI para el cifrado en reposo, tests con SQLite real sobre archivos temporales). Sin embargo, el análisis identificó **4 problemas críticos ya verificados** que conviene corregir antes de cualquier distribución a cliente, más una cola de mejoras de robustez, rendimiento y calidad priorizada a continuación.

### Top 10 (priorizados por impacto)

| # | Hallazgo | Severidad | Esfuerzo | Verificación |
|---|----------|-----------|----------|--------------|
| 1 | ~~Payloads outbound fallidos quedan en `REINTENTO` para siempre: nunca se reenvían~~ **RESUELTO 15/10/2026 (§10.8)** | Crítica | Bajo | ✅ |
| 2 | La Web no tiene ninguna autenticación/autorización | Crítica | Medio | ✅ |
| 3 | Divergencia de columna `HoraInicio` vs `HoraInicioPermitida` (con U+200B) entre schema canónico y código | Crítica | Bajo | ✅ |
| 4 | Suite de tests roja: el test de purga exige la semántica inversa de `dias=0` | Alta | Muy bajo | ✅ |
| 5 | Secretos visibles/editables en texto plano en la UI (params SAML, headers, clonado) | Crítica | Medio | 🔎 |
| 6 | Fallo de `EnsureSchemaAsync` al arranque = servicio Windows "Running" pero zombie | Alta | Bajo | ✅ |
| 7 | Inyección SQL de segundo orden: `ColumnaStaging` interpuesta sin whitelist | Alta | Bajo | 🔎 |
| 8 | `PRAGMA foreign_keys` solo se activa en `EnsureSchema`: las FK/CASCADE nunca aplican | Alta | Bajo | 🔎 |
| 9 | Shutdown: el `finally` del Orchestrator usa el token cancelado → lotes huérfanos en `EN_PROCESO` | Alta | Bajo | 🔎 |
| 10 | Interfaces fallidas se reintentan infinito, sin backoff ni suspensión | Media | Medio | 🔎 |

---

## 2. Hallazgos críticos (P0 — corregir antes de distribuir)

### 2.1 Los payloads outbound que fallan jamás se reenvían (código muerto) — ✅ **IMPLEMENTADO (ver §10.8)**

La consulta que alimenta el dispatcher filtraba `Estado = 'PENDIENTE'` **y** restringía al lote actual:

- [OutboundDispatcher.cs:89](../src/IntegraRH.Engine/Orchestration/OutboundDispatcher.cs): `var nuevoEstado = payload.Intentos >= 3 ? "ERROR" : "REINTENTO";`
- [SqliteRepository.cs:1430](../src/IntegraRH.Data/Repositories/SqliteRepository.cs): `WHERE LoteID = @LoteID AND Estado = 'PENDIENTE'` (código original)

Consecuencia verificada en vivo (§10.3): ante el primer fallo HTTP, el payload pasaba a `REINTENTO` y **ninguna consulta volvía a leerlo**. La rama `Intentos >= 3 → ERROR` era inalcanzable porque `Intentos` siempre llegaba en 0. Los envíos se perdían en silencio.

**Fix implementado (15/10/2026):**
- `GetPendingOutboundAsync(int endpointIDDestino)`: la cola ahora es **por endpoint destino** (no por lote) e incluye `'PENDIENTE'` y `'REINTENTO'` en orden FIFO ([IRepository.cs:152-165](../src/IntegraRH.Core/Interfaces/IRepository.cs), [SqliteRepository.cs:1421-1440](../src/IntegraRH.Data/Repositories/SqliteRepository.cs)).
- [OutboundDispatcher.cs](../src/IntegraRH.Engine/Orchestration/OutboundDispatcher.cs): dead-letter `ERROR` tras 3 intentos fallidos (`intento = payload.Intentos + 1`), aislamiento try/catch **por payload** (un fallo ya no aborta el resto de la cola), `BrokenCircuitException` pospone la cola sin consumir intentos, y `OperationCanceledException` se re-propaga (el shutdown no marca payloads como fallidos).
- Tests nuevos: [OutboundQueueTests.cs](../tests/IntegraRH.Data.Tests/OutboundQueueTests.cs) (cola por destino, exclusión de `ERROR` y de otros destinos, FIFO, incremento de `Intentos`, `FechaEnvio` solo en `ENVIADO`).

**Pendiente a futuro:** ~~exponer la dead-letter (`ERROR`) en la Web~~ — **HECHO (02/11/2026)**: pantalla
[`/cola`](../src/IntegraRH.Web/Components/Pages/Cola.razor) con chips por estado, filtro por destino, alerta
roja de muertos también en el Dashboard, y los métodos `GetColaOutboundAsync` / `GetColaOutboundEstadosAsync`.
Queda pendiente el **reprocesado manual** (re-encolar / cancelar desde la UI): se excluyó a propósito porque
reenviar un payload ya entregado es el riesgo que esta pantalla busca evitar, no una acción inocua.

### 2.2 La Web no tiene ninguna autenticación ni autorización ✅

[Program.cs del Web](../src/IntegraRH.Web/Program.cs) (verificado completo): solo `AddRazorComponents`, `AddIntegraRHData`, `AddBlazorBootstrap`. No hay `AddAuthentication`/`AddAuthorization`, y [Routes.razor](../src/IntegraRH.Web/Components/Routes.razor) no usa `AuthorizeRouteView` 🔎. Cualquiera con acceso de red al puerto puede ver y editar credenciales de APIs (Basic/OAuth/SAML), endpoints, mappings, y ejecutar la purga irreversible.

**Recomendación:** autenticación Windows (natural en un Windows Service on-premise) o Identity con usuario inicial + `AuthorizeRouteView`; si la UI solo se opera en el servidor, restringir Kestrel a `localhost`.

### 2.3 Columna `HoraInicio` vs `HoraInicioPermitida` con carácter invisible U+200B ✅

Verificado con hexdump (bytes `E2 80 8B` = U+200B dentro del identificador) en **tres archivos**:

- [database/schema_sqlite.sql:173](../database/schema_sqlite.sql) — la columna canónica se llama `HoraInicioPerm\u200Bitida` (el ZWSP va entre "Perm" e "itida"; copia idéntica en `src/IntegraRH.Data/Migrations/schema_sqlite.sql:173`).
- [ConfigInterface.cs:17](../src/IntegraRH.Core/Models/ConfigInterface.cs) — la propiedad C# `HoraInicioPerm\u200Bitida` arrastra el mismo ZWSP.
- [SqliteRepository.cs:749](../src/IntegraRH.Data/Repositories/SqliteRepository.cs) — `HoraInicio = i.HoraInicioPerm\u200Bitida...`.

El problema es doble:

1. **Divergencia de nombre:** el repositorio hace `SELECT … HoraInicio, HoraFinPermitida` (SqliteRepository.cs:169, 189, 196) e `INSERT/UPDATE … HoraInicio` (757, 763). La columna `HoraInicio` **no existe** en el schema canónico; funciona en desarrollo porque las bases locales se crearon con `init_sqlite_clean.sql` (línea 115, que sí usa `HoraInicio`). Cualquier base creada desde el schema canónico (el distribuido al cliente) falla con `no such column: HoraInicio` en toda lectura/escritura de `Config_Interfaces`.
2. **Carácter invisible:** el ZWSP es invisible en diffs, reviews y búsquedas; copiar el nombre a una consola SQL no matchea la columna.

**Corrección:** renombrar la columna del schema canónico a `HoraInicioPermitida` limpio (o `HoraInicio`, unificando con el código), migración idempotente (`ALTER TABLE … RENAME COLUMN` usando el nombre exacto actual) para bases existentes, limpiar la propiedad C#, y añadir chequeo de CI que rechace caracteres de formato Unicode (categoría Cf) en `.cs` y `.sql`.

### 2.4 Suite de tests roja: purga con `dias=0` ✅

El test [PurgaHistoricaTests.cs:176-202](../tests/IntegraRH.Data.Tests/PurgaHistoricaTests.cs) (`Guard_DiasInvalidos_NoEjecutaYLanzaEnPreview`) exige que `PurgarHistoricoAsync(0)` **no** ejecute y que `GetPurgaPreviewAsync(0)` lance `ArgumentOutOfRangeException`. Pero el commit `e69d28f` cambió la semántica a "dias=0 = borrar TODO el histórico" y el repositorio actual solo rechaza negativos (SqliteRepository.cs:861-862 y 898-904, verificado). El caso borde exacto de la feature más reciente está asertado al revés: la suite está roja y eso invalida la confianza en el resto de los tests.

**Corrección (5 min):** reescribir el test para `dias=0` (borra todo el histórico, conserva `Staging_RecordState` y outbound `PENDIENTE`) y dejar el guard solo para negativos.

### 2.5 Secretos en texto plano en la UI 🔎

- [Authentication.razor:138-145](../src/IntegraRH.Web/Components/Pages/Authentication.razor): los `AuthParams` — incluida la `CertPassphrase` del certificado SAML — se editan en `<input type="text">` plano.
- [Endpoints.razor:124-125](../src/IntegraRH.Web/Components/Pages/Endpoints.razor): valores de headers HTTP (lugar típico de API keys estáticas) en texto plano.
- Al **clonar** una autenticación se reprecargan las credenciales reales en el formulario (Authentication.razor:216-218).

**Recomendación:** tratar los params sensibles con lista configurable como `type="password"`; al clonar, no precargar secretos (reinyectarlos por el canal IRSEC1); marcar headers que contienen secretos como campo de contraseña.

---

## 3. Robustez del motor (Engine) — confirma y detalle el pendiente conocido

El commit `b7788b1` ya anotaba como pendiente prioritario que el worker no debe morir ante errores transitorios. Verificado [EngineWorker.cs](../src/IntegraRH.Engine/EngineWorker.cs) completo, la situación exacta es:

**Lo que ya está bien** ✅: errores de red/repo del Orchestrator (HttpRequestException, SqliteException, etc.) quedan atrapados en el catch general (líneas 74-78) y el loop continúa. No hay superposición de ejecuciones (loop secuencial; `PeriodicTimer` coalescea).

**Escenarios problemáticos identificados:**

1. **Servicio zombie si falla `EnsureSchemaAsync`** ✅ (líneas 50-53): el catch hace `return` sin relanzar → el host arranca feliz, el servicio Windows figura "Running", pero nunca ejecuta nada ni reintenta. Recomendación: reintentar el bootstrap con backoff dentro del loop, o relanzar la excepción para que `StopHost` + recovery del SCM actúen; añadir `IHealthCheck`.
2. **Muerte silenciosa del scheduler** ✅ (líneas 63, 70-73): un `OperationCanceledException` no vinculado al shutdown cae en el catch y hace `break` **permanente** sin watchdog. Distinguir con `if (stoppingToken.IsCancellationRequested) break;` y en caso contrario loguear y continuar.
3. **`finally` del Orchestrator con el token de shutdown** 🔎 ([Orchestrator.cs:176-180](../src/IntegraRH.Engine/Orchestration/Orchestrator.cs)): `FinalizarLoteAsync` y `ActualizarProximaEjecucionAsync` reciben el `ct` ya cancelado al detener el servicio → lanzan dentro del `finally`, dejando lotes en `EN_PROCESO`. Ejecutar la limpieza con `CancellationToken.None` y proteger cada llamada con su propio try/catch.
4. **`BrokenCircuitException` sin normalizar** 🔎 ([HttpEngine.cs:56-73](../src/IntegraRH.Engine/Http/HttpEngine.cs)): el circuit breaker de Polly la lanza cuando la API destino está caída >5 fallos; no se captura y aborta el despacho completo con error genérico. Mapearla a un resultado `503` con mensaje claro.
5. **Fallo de login OAuth aborta la corrida completa** 🔎 ([PaginationEngine.cs:85-91](../src/IntegraRH.Engine/Orchestration/PaginationEngine.cs)): `GetHeadersAsync` se resuelve antes del loop de páginas, fuera de todo try; un hiccup transitorio del IdP marca FALLIDO sin intentar una sola página. Un 401 a mitad de paginación también corta todo (líneas 182-185). Reintentar headers con la política transitoria y hacer un único refresh-and-retry ante 401.
6. **Reintento infinito sin backoff** 🔎 ([Orchestrator.cs:180](../src/IntegraRH.Engine/Orchestration/Orchestrator.cs) + [SqliteRepository.cs:1849-1855](../src/IntegraRH.Data/Repositories/SqliteRepository.cs)): una interfaz con credenciales vencidas genera lotes FALLIDO indefinidamente (ruido, riesgo de bloqueo de cuentas). Sumar fallos consecutivos y aplicar backoff o estado `SUSPENDIDA` tras N fallos.
7. **SAML**: certificado sin `Dispose` (SamlBearerAuthProvider.cs:77-81), `int.Parse` sin guard (65-66) y XML construido por interpolación sin escapar (96-121) 🔎.
8. **Polly**: 429 ignorando `Retry-After` y `onRetry` con `Console.WriteLine` fuera del pipeline de logging ([ServiceCollectionExtensions.cs:88-100](../src/IntegraRH.Engine/ServiceCollectionExtensions.cs)) 🔎.

---

## 4. Capa de datos (IntegraRH.Data)

### 4.1 Seguridad de SQL

- **Inyección de segundo orden en staging** 🔎 ([SqliteRepository.cs:1282-1290](../src/IntegraRH.Data/Repositories/SqliteRepository.cs)): el INSERT dinámico interpola `m.ColumnaStaging` directamente en el SQL. El valor viene de `Config_FieldMappings` (sin CHECK/UNIQUE en el schema; editable por UI y autoconfig, que solo valida no-vacío). Validar con whitelist `^Value\d{3}$` o contra `pragma_table_info` antes de construir el INSERT. Bono: también evita el `ArgumentException` de `ToDictionary` cuando dos mappings activos repiten columna (1304-1306) — añadir `UNIQUE(EndpointID, ColumnaStaging)` al schema.
- **Purga**: parámetros siempre bindeados por Dapper, nunca interpolados ✅ (verificado en 867-869). Bien.

### 4.2 Integridad y concurrencia

- **FKs no aplicadas** 🔎 (SqliteRepository.cs:50): `PRAGMA foreign_keys` es por-conexión y solo se activa en `EnsureSchema`; todas las cascadas declaradas (`ON DELETE CASCADE`) no aplican en operación normal. Además ese chequeo lee dos result sets y siempre reporta 0 → warning falso en cada arranque. Activar el pragma en un helper central de apertura.
- **Sin busy_timeout/Pooling en el camino sin cifrar** 🔎 (Web/Program.cs:49 y Engine/Program.cs:98 usan `Data Source=...` a secas): Web y Engine compiten por escritura; transacciones largas producen "database is locked". Centralizar el connection string (Pooling, timeout, WAL) para ambos host.
- **Purga concurrente** 🔎 (SqliteRepository.cs:916-939): no excluye lotes `EN_PROCESO`; purgar mientras corre una interfaz borra el lote y el `UpdateBatchLogAsync` posterior actualiza 0 filas en silencio. Añadir `AND Estado <> 'EN_PROCESO'`.

### 4.3 Cifrado en reposo

El diseño general es sólido (SQLCipher full-db, passphrase DPAPI `LocalMachine` en `key.dat`, gates de verificación, secrets IRSEC1 con AES-256-GCM). Riesgos residuales 🔎:

- **`.plain.bak` en texto plano junto a la BD** (DatabaseEncryptionMigrator.cs:126, admitido en README-cifrado.md): deshace a nivel disco todo el cifrado. Borrarlo automáticamente tras pasar los gates, o moverlo con ACL.
- **Swap no atómico** (DatabaseEncryptionMigrator.cs:155-158): `File.Delete` + `File.Move`; un crash entre ambos deja la instalación sin `.db`. Usar `File.Replace(...)`.
- **`key.dat` en el mismo directorio** que la base: un mismo incidente (ransomware/disco) se las lleva juntas. Documentar backup externo obligatorio de `key.dat`.

### 4.4 Schema y migraciones

`Schema_Version` existe pero nadie la lee; `EnsureSchemaAsync` solo verifica 3 tablas (SqliteRepository.cs:58-64) y `MigrarColumnasAuditoriaAsync` parchea columnas ad-hoc 🔎. Una BD con las 3 tablas canónicas pero falto de tablas nuevas pasa el chequeo y explota en runtime. Implementar versionado real: leer `Schema_Version`, ejecutar migraciones embebidas e idempotentes hasta la versión actual, y eliminar `SplitStatements` (código muerto).

### 4.5 Calidad interna

- SELECT de 24 columnas de `Config_Endpoints` duplicado 3 veces y el de `Config_Authentication` 4 veces; toda la lectura usa `dynamic` con casts manuales 🔎 → mapeo tipado Dapper + constantes SQL compartidas.
- N+1: `GetInterfacesPendientesAsync` hace una query de steps por interfaz **en cada tick del scheduler** (200-207); `GetEndpointAsync` hace 4 queries por endpoint (286-326) 🔎 → JOIN agregado + caché de config invalidada al guardar.
- `Log_ExecutionBatches` sin ningún índice: la purga y `GetEstadisticasAsync` escanean todo 🔎.
- `CalcularProximaEjecucion`: la alineación a grilla de minutos solo es correcta con intervalos ≤ 60 (786-792) 🔎.
- DI: dos singletons distintos de `SqliteRepository` (ServiceCollectionExtensions.cs:21-24) y `ExecutionLogger` hace no-ops silenciosos si el repo no es `SqliteRepository` (ExecutionLogger.cs:189-192) 🔎 → un solo singleton con forwarding y subir esas operaciones a `IRepository`.

---

## 5. Web (Blazor Server)

Además de los críticos 2.2 y 2.5:

- **Sin red de seguridad de errores** 🔎: `UseExceptionHandler("/Error")` apunta a una página que no existe; ni `ErrorBoundary`. Toda excepción no capturada destruye el circuito con el mensaje genérico de reconexión. Crear `Error.razor` + `ErrorBoundary` (quick win).
- **Timers con lambda async-void** 🔎 (Monitor.razor:128-134, Dashboard.razor:409-415): una excepción dentro del handler (p. ej. "database is locked") se re-lanza en el thread pool y puede terminar el **proceso**. Envolver en try/catch + guarda de reentrada. (Positivo ✅: ambos timers sí se disponen correctamente vía `IDisposable`.)
- **El "Modo Cliente" no es una barrera** 🔎: el default de `AppMode` es Desarrollo (AppMode.cs:22-26) y la protección es solo un redirect client-side (`ModoDevGuard.razor:9-13`) + ocultar links. El binario distribuido sin la clave de config arranca en modo FULL. Invertir el default y validar el modo server-side en cada operación sensible (p. ej. dentro del handler de purga en Mantenimiento.razor:141).
- **Borrados sin confirmación ni try/catch** 🔎 (Authentication.razor:255-259, Endpoints.razor:231, Interfaces.razor:277): un clic desactiva una integración en producción. ConfirmDialog (la librería ya está referenciada) + catch con mensaje. Nota positiva ✅: Mantenimiento sí hace preview + checkbox.
- **Guardado de interfaz no atómico** 🔎 (Interfaces.razor:269-270): `SaveInterfaceAsync` + `SaveInterfaceStepsAsync` en dos llamadas; si falla la segunda queda estado inconsistente. Exponer un método combinado transaccional en el repo.
- **No está preparada para Windows Service/HTTPS** 🔎: sin `AddWindowsService()`, sin Kestrel/URLs en appsettings; `UseHttpsRedirection` es no-op. Configurar para el deployment.
- **Assets** 🔎: `css/app.css` referenciado pero inexistente (404); Bootstrap desde CDN → UI sin estilos en clientes aislados (típico on-premise). Servir localmente.
- **Ventanas horarias nocturnas nunca matchean** 🔎 (ConfigInterface.cs:54-58 y SqliteRepository.cs:195-197): una ventana 22:00-06:00 jamás se cumple y no hay aviso. Soportar cruce de medianoche + validar en UI.
- **`ListaParaEjecutar()` mezcla UTC con hora local** 🔎 (ConfigInterface.cs:47-50: `DateTime.Now` contra `ProximaEjecucion` en UTC): en UTC-3 una interfaz vencida parece futura. El método además ya no lo usa el Engine (el scheduling real vive en SQL) — eliminarlo o alinearlo, para no dejar una segunda implementación divergente.

---

## 6. Rendimiento

| Tema | Evidencia | Recomendación |
|------|-----------|---------------|
| Memoria en paginación: ~4-5 representaciones simultáneas de la página | PaginationEngine.cs:192, 232-234; SqliteRepository.cs:1261-1262 🔎 | Un solo parseo (stream/`ReadOnlyMemory`), compartir el `JsonDocument` |
| INSERT a staging fila a fila (y SELECT+INSERT/UPDATE por fila en incremental) | SqliteRepository.cs:1301-1360 🔎 | Inserts multi-VALUES (200 filas/statement) dentro de la transacción existente |
| N+1 del scheduler (steps por interfaz, cada tick) | SqliteRepository.cs:200-207, 226-233, 1580-1587 🔎 | JOIN Interfaces LEFT JOIN Steps agrupado en memoria |
| El tick solo ejecuta UNA interfaz vencida | Orchestrator.cs:68-69 🔎 | `GetNextPendingInterfaceAsync` (LIMIT 1 con steps) o while interno |
| Índices faltantes en Log_ExecutionBatches | schema_sqlite.sql:310-330 🔎 | Índice por `FechaInicio` (purga/estadísticas) y `InterfaceID` |
| Cola outbound sin límite en memoria | SqliteRepository.cs:1426-1432 🔎 | Lectura por batches de 100-500 |

Ninguno es urgente con los volúmenes actuales, pero el combinado N+1 + inserts fila a fila será el cuello de botella con lotes grandes.

---

## 7. Pruebas: estado y huecos

**Positivo ✅:** los tests usan SQLite real sobre archivos temporales (alta fidelidad, no mocks); hay cobertura de purga, tenants, secrets, migrador y bootstrapper; el formato IRSEC1 de `make-secrets.ps1` tiene test de compatibilidad explícito.

**Problemas:**

1. **Suite roja hoy** por el test de purga `dias=0` (ver 2.4) ✅.
2. **Sin cobertura del corazón del producto** 🔎: `InsertStagingAsync` (full/incremental, hash, clave de negocio, JSON inválido), `GetStagingLoteAsync`, `ExecutionLogger` completo (lote/paso/página, token, proxima ejecución), CRUD de config (`SaveAuth/Endpoint/Interface/Steps/FieldMappings`), `CalcularProximaEjecucion`, `MigrarColumnasAuditoriaAsync`.
3. **Sin tests de concurrencia** Engine+Web ("database is locked" solo verificado manualmente) ni del runtime cifrado con Pooling.

**Sugerencia de orden:** (a) arreglar test de purga, (b) tests de `InsertStagingAsync` (es la lógica de negocio central), (c) tests de `CalcularProximaEjecucion` y `ExecutionLogger`, (d) test de concurrencia simple (escritor + lector paralelos).

---

## 8. Plan de acción sugerido

### Quick wins (días, bajo riesgo)

1. ~~`GetPendingOutboundAsync`: `Estado IN ('PENDIENTE','REINTENTO')` + incremento de `Intentos` + try/catch por payload (2.1)~~ — **HECHO (15/10/2026, ver §10.8)**.
2. Arreglar el test de purga `dias=0` (2.4).
3. Unificar columna `HoraInicio`/`HoraInicioPermitida` + migración + chequeo CI de caracteres Unicode invisibles (2.3).
4. `CancellationToken.None` en el `finally` del Orchestrator + try/catch por llamada (3.3).
5. `EnsureSchemaAsync`: reintento con backoff o relanzar excepción (3.1).
6. Crear `Error.razor` + `ErrorBoundary` en la Web (5).
7. Whitelist regex para `ColumnaStaging` (4.1).
8. `PRAGMA foreign_keys=ON` centralizado en `CreateConnection` + arreglar el chequeo (4.2).
9. `appsettings.json` del Engine: nivel `Information` en producción (hoy `Debug`) y sanitizar URLs antes de loguearlas 🔎.
10. ConfirmDialog en los tres borrados de configuración (5).

### Corto plazo (1-2 semanas)

11. Autenticación en la Web (Windows Auth) + `AuthorizeRouteView` + Kestrel a localhost (2.2).
12. Secretos enmascarados en UI + clonado sin precargar secretos (2.5).
13. Modo Cliente: default seguro + validación server-side por operación (5).
14. Backoff/suspensión de interfaces fallidas (3.6) + refresh-and-retry ante 401 (3.5).
15. Purga excluyendo `EN_PROCESO` + connection string centralizado con Pooling/timeout (4.2).
16. Borrar `.plain.bak` tras gates + `File.Replace` en el migrador (4.3).
17. `BrokenCircuitException` normalizada en HttpEngine (3.4).
18. Tests: `InsertStagingAsync`, `ExecutionLogger`, `CalcularProximaEjecucion` (7).

### Mediano plazo

19. Versionado real de schema con `Schema_Version` y migraciones embebidas (4.4).
20. Batch inserts a staging + parseo único en paginación + JOINs anti-N+1 + índices Log (6).
21. Mapeo tipado Dapper + constantes SQL compartidas (4.5); fusionar implementaciones duplicadas de scheduling (`ListaParaEjecutar`).
22. Web como Windows Service con HTTPS y assets locales (5).
23. Refactor de auth providers: clase base `TokenCacheAuthProvider`, reutilizar `JsonPathNavigator` 🔎.

---

## 9. Aspectos positivos verificados

Para no perder de vista lo que está bien hecho y no romperlo en refactors:

- Arquitectura por capas limpia: Core sin dependencias externas, contratos claros (`IRepository`, `IAuthProvider`, `IHttpEngine`).
- Cifrado en reposo bien diseñado: SQLCipher full-db + DPAPI + gates de verificación + provisión de secretos IRSEC1.
- Polly correctamente configurado en lo esencial (retry exponencial 5xx/408/429, circuit breaker, política diferenciada auth vs data).
- `JsonDocument` siempre dispuesto; secretos/passphrase nunca se loguean en el Engine; `ProximaEjecucion` consistente en UTC (con la excepción de `ListaParaEjecutar`).
- Tests de alta fidelidad (SQLite real en archivos temporales) donde existen.
- Mantenimiento.razor: patrón correcto de acción destructiva (preview + doble confirmación + doble defensa de días UI/repo).
- Sin sync-over-async en la Web; timers dispuestos; `UseAntiforgery` activo.

---

## 10. Resultados de las pruebas funcionales (15/10/2026)

Se ejecutó una sesión de pruebas en vivo (compilación, suite de tests y prueba end-to-end del Engine contra un sandbox aislado con API mock en `http://127.0.0.1:8931`; artefactos en `sandbox/`).

### 10.1 Compilación y suite de tests

- **Build: OK** (0 errores). Nuevo hallazgo: **`System.Security.Cryptography.Xml` 8.0.4 tiene 4 vulnerabilidades de gravedad alta conocidas** (warnings NU1903; el paquete firma el SAML Bearer). Migrar al paquete/versión parchada.
- **Tests (antes del fix outbound): 67/68 pasan**. El único rojo es el predicho en §2.4 (`Guard_DiasInvalidos_NoEjecutaYLanzaEnPreview`, semántica `dias=0` invertida). No hay otras regresiones ocultas.
- **Tests (tras el fix outbound): 70/71 pasan** — 3 tests nuevos de la cola outbound ([OutboundQueueTests.cs](../tests/IntegraRH.Data.Tests/OutboundQueueTests.cs)) pasan; sigue rojo solo el predicho en §2.4. Nota: se observó una vez el fallo intermitente de `Inyeccion_Secrets_...` cuando la suite corre en paralelo (pasa aislado y en la corrida completa posterior) — flakiness preexistente vinculado a sus operaciones bloqueantes (xUnit1031), añadir al backlog.
- Nuevo hallazgo de configuración: **en desarrollo el Engine usa `integrarh-dev.db` y la Web usa `integrarh.db`** — no comparten base (los cambios por UI no afectan al Engine en dev).

### 10.2 Pipeline INBOUND: funciona ✅

Interfaz mock con paginación PAGE_NUMBER (5 registros / tamaño 2):

- Lote `COMPLETADO`: 5 registros recibidos/insertados, 0 errores.
- `Log_PaginacionInbound`: 3 páginas (2+2+1), `TotalPaginas=3` calculado desde `$.totalRecords`, condición de parada correcta.
- `Staging_GenericData`: 5 filas con los valores exactos de los mappings (`$.id/$.nombre/$.monto` → `Value001..003`).
- El mock recibió exactamente 3 GET con `page=1,2,3&size=2`.
- Reprogramación a +60 min y `UltimaEjecucion` actualizados correctamente.

### 10.3 Hallazgo #1 (outbound `REINTENTO` huérfano): PROBADO EN VIVO ✅

Con un payload `PENDIENTE` y otro `REINTENTO` en la cola del mismo lote:

- El dispatcher registró `[Outbound] 1 payloads pendientes` (de 2) y el mock recibió **un solo POST** (el `PENDIENTE`).
- El `REINTENTO` quedó `REINTENTO` con `HTTP_StatusCode` NULL: nunca se reenviará.
- El lote cerró `COMPLETADO` **sin ningún error**: la pérdida de envíos es totalmente silenciosa.

### 10.4 Resiliencia ante HTTP 500: Polly y circuit breaker funcionan; H5 confirmado ✅

- Reintentos con backoff exponencial verificados en el mock: intentos a `+0s / +2s / +4s / +8s` ✅.
- El circuit breaker abrió tras 5 fallos consecutivos y las peticiones siguientes **nunca tocaron la red** (el lote siguiente no generó llamadas al mock) ✅.
- `BrokenCircuitException` cruda en los logs (`The circuit is now open and is not allowing calls`) → confirma §3.4: HttpEngine debería normalizarla.
- El Engine sobrevivió a todos los fallos; lotes cerrados `CON_ERRORES` de forma consistente ✅. También en vivo: `Console.WriteLine` de Polly saltándose el pipeline de logging (§3.8).

### 10.5 NUEVO BUG confirmado en vivo: intervalo de 60 minutos ejecuta dos veces

Evidencia (lotes 3 y 4 del sandbox): una interfaz `IntervaloTiempo=60` MINUTOS que termina a las 14:59:34 se reprograma a las **15:00:00** (26 segundos después, no +60 min). Causa: en `CalcularProximaEjecucion` ([SqliteRepository.cs:786-792](../src/IntegraRH.Data/Repositories/SqliteRepository.cs)), con intervalo=60 `bloquesPasados = minuto/60 = 0` siempre → la próxima ejecución es el tope de la hora siguiente. Efecto: **interfaces con intervalo 60 min se ejecutan dos veces seguidas** cuando terminan cerca del fin de hora (y en general la "grilla" acorta el intervalo efectivo). El segundo lote falló instantáneo por el circuito abierto de Polly, empeorando el ruido.

**Recomendación:** para MINUTOS con intervalo ≥ 60 (o siempre), usar `baseUtc + intervalo` en lugar de alineación a grilla; o documentar/corregir la semántica de grilla.

### 10.6 Incidente de la sesión y lección operativa

Durante el armado del sandbox, una primera configuración quedó apuntando —sin querer— a la API real de GeoVictoria (el Engine hizo 2 llamadas de consulta con credenciales dummy/vacías; no se envió ni modificó ningún dato). Causas raíz detectables en el propio producto:

1. **`init_sqlite_clean.sql` siembra interfaces ACTIVAS apuntando a URLs reales** (GeoVictoria, SuccessFactors demo) con credenciales placeholder. Cualquier base limpia arranca "lista para disparar" contra sistemas reales.
2. Insertar config con IDs implícitos tras el seed hace que pasos/mappings caigan sobre filas del seed (AUTOINCREMENT no reutiliza IDs) — exactamente el mecanismo que desvió el sandbox.

**Recomendación:** que el seed inserte todo con `EsActivo=0` y URLs dummy (`https://.example.invalid`), y que `EnsureSchema` valide que ningún endpoint activo apunte a dominios no esperados en modo Desarrollo. Además: `init_sqlite_clean.sql` inserta filas huérfanas de FieldMappings/Endpoints bajo `PRAGMA foreign_keys=OFF` — otra razón para activar FKs (§4.2).

### 10.7 Estado del sandbox

Los artefactos quedan en `sandbox/` (`integrarh-sandbox.db`, `setup_mock.sql`, `mock-server.mjs`, `prepare-outbound-fix.mjs`, `verify-outbound-fix.mjs`) para repetir la prueba. Los logs de las corridas del Engine están en `src/IntegraRH.Engine/bin/Debug/net8.0/engine_run*.log`.

### 10.8 Verificación del fix outbound (15/10/2026): APROBADO ✅

Escenario (interfaz 101 con dos pasos `OUTBOUND_API`: destino 102 → mock 200, destino 104 → mock 500; 3 payloads sembrados):

| Payload | Lote | Destino | Estado inicial | Intentos | Resultado tras corrida 1 |
|---|---|---|---|---|---|
| A1 (OutboundID 3) | 900 (viejo) | 102 | `PENDIENTE` | 0 | **`ENVIADO`** HTTP 200, body recibido por el mock |
| A2 (OutboundID 4) | 901 (viejo) | 102 | `REINTENTO` | 1 | **`ENVIADO`** HTTP 200 ← el caso huérfano original, ahora se reenvía |
| B1 (OutboundID 5) | 902 | 104 | `PENDIENTE` | 2 | Fallo HTTP 500 → intento 3/3 → **`ERROR`** (dead-letter) con `DetalleError` registrado |

- El dispatcher registró `[Outbound] 2 payloads en cola para Mock Outbound` (A1 + A2 de **lotes anteriores**: la cola por destino funciona) y `[Outbound] 1 payloads en cola para Mock Outbound FAIL`.
- Lote de la corrida 1: `COMPLETADO`, ambos pasos `OUTBOUND_DISPATCH` en `EXITO`.
- **Corrida 2** (interfaz reprogramada): `[Outbound] 0 payloads en cola` para ambos destinos — los `ENVIADO` y el dead-letter `ERROR` quedan excluidos. El mock **no recibió ningún POST nuevo** (mismos 6 POSTs acumulados de la corrida 1). Lote `COMPLETADO`.

Observaciones residuales (nuevas, para el backlog):

1. **1 intento lógico del dispatcher = 4 requests HTTP físicos**: el retry de Polly (backoff 2/4/8s) se ejecuta *dentro* de cada envío, de modo que un payload con `MaxIntentos=3` puede generar hasta 12 requests HTTP reales contra el destino antes del `ERROR`. Decidir si es la semántica deseada o si el conteo de intentos debe abarcar también los reintentos Polly.
2. **El lote queda `COMPLETADO`/paso `EXITO` aunque haya payloads en dead-letter**: la pérdida silenciosa del §10.3 ya no existe (el payload queda visible en la cola con estado `ERROR`, `HTTP_StatusCode` y `DetalleError`), pero el estado del lote no lo refleja. Sugerencia: cerrar el paso/lote en `CON_ERRORES` (o un estado `COMPLETADO_CON_ERRORES`) si quedó algún payload en `ERROR`.

---

## Anexo A — Hallazgos menores (para el backlog)

- `HttpEngine` no captura `AuthenticationException` (TLS) ni OCE genérica 🔎.
- `{{startDate}}/{{endDate}}` hardcodeados a ayer/hoy con hora local (PaginationEngine.cs:163-165) 🔎.
- `TenantId` reutilizado como "umbral en minutos" del paso AUTH_REFRESH (Orchestrator.cs:317-319) 🔎.
- `OrdenPaso * 10` repetido 4 veces (Orchestrator.cs) 🔎.
- Doc drift: comentario de EngineWorker.cs:14 menciona `vw_InterfacesPendientes` que no existe ✅.
- `EnsureSuccessStatusCode()` en SAML descarta el body de error de SF 🔎.
- `SaveAuthAsync` con COALESCE impide limpiar un campo sensible intencionalmente 🔎.
- `UpsertTenantAsync` COUNT+INSERT no atómico 🔎.
- Borrado físico+reinsert en `SaveEndpointAsync`/`SaveFieldMappingsAsync` inconsistente con soft-delete del resto 🔎.
- `ParseDateTime/ParseTime` con `TryParse` dependiente de cultura; usar invariante exact 🔎.
- `CancellationToken` aceptado pero ignorado por casi todas las llamadas Dapper 🔎.
- `doc.Dispose()` duplicado en `InsertStagingAsync`; preferir `using var` 🔎.
- `GetDashboardCountsAsync`: 5 `ExecuteScalar` que podrían ser una fila 🔎.
- Helpers `BadgeEstado`/`FmtDuracion` duplicados en 4 páginas 🔎.
- Export CSV de `LogDetalle` carga el lote completo con `int.MaxValue` 🔎.
- Dashboard auto-refresh: 7 queries cada 30s por circuito sobre la SQLite compartida 🔎.
- `Mappings.razor` lanza proceso hijo `dotnet … autoconfig` con `WaitForExitAsync` sin timeout 🔎.
- `Interfaces.razor` edita el objeto de la lista in-place; `Cancelar` no restaura 🔎.
- Enums colapsan valores desconocidos a `Basic`/`InboundApi` silenciosamente 🔎.
- `TamanoDbBytes=0` ambiguo entre "desconocido" y "0 bytes" tras fallo de VACUUM 🔎.
