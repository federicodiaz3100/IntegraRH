# Integra·RH — Integration Manager

**Un producto de BlatoRH.**
**Revisión documental:** 17/11/2026. Comprobar el registro local de despliegue para conocer los binarios instalados.

**Stack:** C# / .NET 8 / SQLite / Blazor Server
**Objetivo:** Plataforma de integración de sistemas mediante configuración dinámica de APIs,
orientada a RR.HH., con Engine como Windows Service y Web opcional.

> Este README conserva ejemplos históricos de configuración, identificados en sus secciones. Para operar, usar la [guía de interfaces](docs/guia-configurar-interfaz.md), el [manual funcional](docs/documentacion-funcional.md) y el [manual técnico](docs/documentacion-tecnica.md). **F3 aplicado al entorno aislado el 17/11/2026:** publicación completa del candidato `9c7c918`, esquema/configuración migrados y captura local de 203 nacionalidades (lote 785). El candidato volvió a compilar sin advertencias y pasó **596 pruebas .NET**. Las 72 comprobaciones PowerShell y el build de F3Verification corresponden al cierre de limpieza anterior; las demás cifras conservan su alcance histórico. Web/Engine quedaron detenidos, las 18 interfaces inactivas y no se ejecutaron empleados en REAL ni UAT. Evidencia y respaldos en [manual técnico §3.8.4](docs/documentacion-tecnica.md#384-aplicación-f3-al-entorno-aislado--17112026). Ese estado corresponde al cierre del despliegue. Después, el usuario ejecutó la SIMULACIÓN 786 y se adaptó IF16 a **24 pasos**, con snapshot posterior de Visma en el paso 9; se preservaron su activación y agenda, sin nuevas corridas ni cambios al Engine durante el ajuste. Registro vigente en [§3.8.5](docs/documentacion-tecnica.md#385-adaptación-if16-con-snapshot-posterior). La lectura final posterior encontró IF16 inactiva, con agenda y StepID cambiados fuera del operador; se preservaron y se comprobó la equivalencia de sus 24 pasos con el ensayo, sin nuevas corridas.

---

## Índice

1. [Visión del producto](#1-visión-del-producto)
2. [Decisiones de arquitectura (y por qué)](#2-decisiones-de-arquitectura-y-por-qué)
3. [Estructura de la solución](#3-estructura-de-la-solución)
4. [Modelo de datos](#4-modelo-de-datos)
5. [Capas del framework](#5-capas-del-framework)
6. [Tipos de autenticación soportados](#6-tipos-de-autenticación-soportados)
7. [Tipos de paginación soportados](#7-tipos-de-paginación-soportados)
8. [Flujo de ejecución end-to-end](#8-flujo-de-ejecución-end-to-end)
9. [Cómo agregar una nueva integración](#9-cómo-agregar-una-nueva-integración)
10. [Configuración de GeoVictoria (caso de prueba A)](#10-configuración-de-geovictoria-caso-de-prueba-a)
11. [Configuración de SAP SuccessFactors Sandbox (caso de prueba B)](#11-configuración-de-sap-successfactors-sandbox-caso-de-prueba-b)
12. [Configuración de SAP SuccessFactors Producción](#12-configuración-de-sap-successfactors-producción)
13. [Transform Steps personalizados](#13-transform-steps-personalizados)
14. [Workflow de desarrollo → producción](#14-workflow-de-desarrollo--producción)
15. [Comandos útiles](#15-comandos-útiles)
16. [Documentación canónica](#16-documentación-canónica)
17. [Llevar el proyecto a otra computadora](#17-llevar-el-proyecto-a-otra-computadora)

---

## 1. Visión del producto

IntegraRH integra sistemas de RR.HH. mediante APIs configurables. Los contratos cubiertos por los mecanismos existentes no requieren código específico; otros requieren extensiones.

**Propósito principal:** un Engine y una Web opcional comparten la base SQLite. El motor orquesta:
- Extracción de datos desde APIs externas (inbound)
- Transformación y consolidación de datos
- Envío de datos a sistemas destino (outbound)

**Modelo operativo y distribución:**
- SQLite/Dapper es el repositorio operativo. Los scripts SQL Server son antecedentes/herramientas, no un segundo repositorio ejecutable. SQL Server sí existe como destino outbound.
- Entregar la salida completa de `dotnet publish`, incluidos recursos nativos SQLCipher, configuración y base preparada; Web opcional. No copiar solo el `.exe`.
- SQLCipher depende de `IntegraRH:CifradoEnReposo` (por defecto true); el modo Cliente de Web es independiente. DPAPI LocalMachine protege la clave con las limitaciones de §17.
- Ajustar configuración por los mecanismos previstos; cambios de código requieren recompilar/publicar. El detalle de instalación está en el [instructivo](docs/instructivo-implementacion-cliente.md).

**Cuatro decisiones independientes:** cuándo ejecutar; qué población consultar; qué constituye una novedad; qué acción realizar. `EsClaveNegocio` identifica estado incremental, `EsClaveConsolidacion` agrupa filas, las claves de reconciliación identifican entre sistemas y `Config_ReconciliacionCampos` determina diferencias.

**Demo de referencia (configuración relevada el 12/11/2026):** ejecución manual de IF16 / IF_LEGAJO por legajo y modo real/simulación. El empleado se identifica por `personIdExternal ↔ fileNumber`; en ese relevamiento compara `nationalId ↔ document`. Incorporar nombre/apellido sigue pendiente. La programación no descubre población por sí sola, ni retirar el filtro resuelve las dependencias padre/hijos.

**Arranque habitual local del entorno aislado:** `subir-aislado.bat`, ahora versionado como herramienta de desarrollo/demo, con DLL absolutas ya existentes en `deploy\engine-alta` y `deploy\web-alta`, base `deploy\engine-alta\integrarh-alta-test.db`, Web HTTPS 53020 / HTTP 53021. Comprueba `dotnet`, ambas DLL y base; no compila/publica, no certifica salud ni impide duplicados. Configura Development y cifrado desactivado. «Aislado» se refiere a persistencia local, no a APIs remotas ni a simulación.

**Herramientas de instancias:** `subir-principal.bat` compila Debug y usa la base principal existente; ambos arranques pueden ejecutar el scheduler y APIs REAL. `bajar-aislado.bat -SoloConsultar` y `bajar-principal.bat -SoloConsultar` consultan sin detener; `-WhatIf` anticipa la parada. Sin esas opciones, el helper solicita confirmación para una parada **forzada** que puede interrumpir trabajo. Solo reconoce rutas absolutas previstas de esta copia, no administra Windows Services ni certifica que no existan otras instancias. Detalle en [manual técnico §7](docs/documentacion-tecnica.md#7-pruebas-y-desarrollo-local).

**Precaución:** SIMULACIÓN bloquea entregas, pero consulta APIs y modifica estado local y hash/checkpoint según configuración. Desde F2.5 solo procesa la cola del lote actual. En REAL, el drenaje por endpoint puede incluir pendientes de otros lotes/interfaces. La Web carece de autenticación propia; proteger acceso y logs con infraestructura y ACL.

**Catálogos y F3:** reposición MANUAL idéntica corregida y ocho maestros capturados en copia en una etapa anterior (4.252 filas). F3 incorpora variables por interfaz y políticas de ausencia/equivalencia; la migración IF_LEGAJO ensayada traduce nacionalidad ARG → 1 y bloquea vacío/desconocido. País de nacimiento ARG → 3, vacío → 1 mediante SIN DATOS explícito; desconocido bloquea. Nacionalidades no contiene SIN DATOS. No cambia familiares, documentos, estado civil ni comparaciones; C2 no se convierte en salida por cambiar mappings. **F3 está desplegado y aplicado a la base aislada. El legajo `10000002` tiene la SIMULACIÓN 786 revisada (23 pasos anteriores); la prueba REAL integral sigue pendiente.** La adaptación posterior conserva `idPersonInicial` desde ep16 para modificar al empleado y toma `idPerson`/`idEmployee` de ep53 para sus hijos, sin fallback. Pasó 20 comprobaciones locales en copia, sin HTTP: no acredita UAT ni resuelve datos SSFF ausentes o visibilidad tardía del proveedor. Véanse la [guía de Catálogos](docs/guia-uso-catalogos.md) y [IF_LEGAJO paso a paso](docs/if-legajo-paso-a-paso.md). XML está actualizado a 8.0.5; publicar también sus dependencias y manifiestos.

**Documentos Word:** el Markdown es la fuente versionada. `tools/actualizar-documentos.ps1 -Fuentes docs/guia-uso-catalogos.md -Pandoc <ruta-pandoc>` regenera y verifica texto, tablas y código antes de reemplazar el Word; conserva respaldo y candidato. Si el documento está abierto, cerrarlo y repetir. Los Word/PDF siguen excluidos de Git.

---

## 2. Decisiones de arquitectura (y por qué)

### Por qué C# y no Python
Python fue considerado pero descartado por:
- El flujo OAuth SAML Bearer de SAP SuccessFactors Producción requiere firmar XML
  con certificados X.509. `System.Security.Cryptography.Xml.SignedXml` en .NET lo resuelve
  nativamente. En Python requiere librerías de terceros (python-xmlsec, lxml) con dependencias
  nativas complejas de compilar en Windows.
- `dotnet publish --self-contained` incluye el runtime. Tamaño y archivos dependen de la publicación; SQLCipher requiere recursos nativos. No se garantiza un único archivo ni un tamaño fijo.
- Un solo lenguaje para todo el stack (motor + UI + datos) reduce la complejidad de mantenimiento.

### Por qué SQLite y no SQL Server en el cliente
- El cliente no necesita tener SQL Server instalado.
- SQLite es un archivo .db que va junto al .exe — zero configuración de servidor.
- Los schemas y dialectos SQLite/SQL Server difieren. Dapper ejecuta SQL y mapea resultados; no traduce dialectos.

### Por qué no modificar la base de datos SQL Server existente (API_SOLUTION_INTEGRATOR)
La base `API_SOLUTION_INTEGRATOR` con sus stored procedures (sp_Framework_*, sp_Log_*,
sp_Ingest_GenericEndpoint, etc.) se mantiene intacta como referencia y para el flujo
PowerShell original. IntegraRH es una reimplementación limpia en C# sobre una base nueva
(INTEGRARH_DEV), sin dependencias del proyecto anterior.

### Por qué Blazor Server y no React/Angular para la UI
- Blazor Server permite compartir los mismos modelos C# (IntegraRH.Core) entre el motor
  y la UI, sin necesidad de una API REST intermedia.
- El mismo IRepository que usa el Engine se inyecta directamente en los componentes Blazor.
- Compila dentro de la solución Visual Studio sin herramientas adicionales (Node.js, npm).

### Por qué Worker Service y no una aplicación de consola
- `Microsoft.Extensions.Hosting.WindowsServices` permite registrar el proceso como
  Windows Service con `sc.exe create` sin código adicional.
- ILogger integra automáticamente con Windows Event Log en producción.
- `PeriodicTimer` es la forma idiomática .NET 8 para loops de scheduler (reemplaza Timer).
- El mismo proceso puede correr como consola en desarrollo y como servicio en producción.

### Por qué Dapper y no Entity Framework
- El schema tiene tablas con columnas dinámicas (Staging_GenericData con Value001..Value200)
  y queries construidos dinámicamente (INSERT según FieldMappings). EF no está diseñado
  para esto.
- Dapper permite queries SQL directos con tipado fuerte, manteniendo el control total
  sobre el SQL generado — crítico para la inserción dinámica en staging.

### Por qué no usar xp_cmdshell + PowerShell (approach original)
- `xp_cmdshell` requiere permisos de sysadmin en SQL Server — superficie de seguridad grande.
- No permite SAML Bearer (el PowerShell script tampoco puede firmar XML con cert .p12
  de forma elegante).
- El LoteID en `sp_Ingest_GenericEndpoint` usa timestamp como integer — no es collision-safe
  para ejecuciones paralelas.
- `sp_Ingest_GenericEndpoint` tiene el path OData `$.d.results` hardcodeado para SF,
  no es genérico.

### Por qué Polly para HTTP
- Retry automático con backoff exponencial para errores 5xx y timeouts.
- Circuit breaker de API por host: aísla fallos de proveedores diferentes. La autenticación tiene una política de retry separada.
- Política diferenciada para auth vs. data: la llamada de token no reintenta 401/403
  (sería inútil y podría generar bloqueos de cuenta).

---

## 3. Estructura de la solución

Árbol resumido de referencia; el inventario vigente y los workers/handlers están en el manual técnico. La carpeta raíz puede ubicarse en cualquier ruta.

```
IntegraRH\
│
├── IntegraRH.sln                          Solución Visual Studio 2022
├── README.md                              Este archivo
│
├── database/
│   ├── schema_sqlserver.sql               Schema SQL Server para INTEGRARH_DEV
│   └── schema_sqlite.sql                  Schema SQLite para distribución al cliente
│
└── src/
    ├── IntegraRH.Core/                    Capa de dominio (sin dependencias externas)
    │   ├── IntegraRH.Core.csproj
    │   ├── Enums/
    │   │   ├── TipoAuth.cs                Basic, ApiKey, OAuthClientCredentials, OAuthSamlBearer
    │   │   ├── TipoPaginacion.cs          None, PageNumber, Offset, Cursor
    │   │   ├── TipoPaso.cs                InboundApi, ConsolidateTransform, OutboundApi
    │   │   └── EstadoEjecucion.cs         EstadoBatch, EstadoPaso, EstadoOutbound, EstadoPagina
    │   ├── Models/
    │   │   ├── ConfigAuthentication.cs    Auth config + Params dict + TokenVigente()
    │   │   ├── ConfigEndpoint.cs          Endpoint + Headers + Params + FieldMappings
    │   │   ├── ConfigInterface.cs         Interface + Steps + ListaParaEjecutar()
    │   │   └── ExecutionContext.cs        ExecutionContext, StepResult, IngestResult, HttpResponse
    │   └── Interfaces/
    │       ├── IAuthProvider.cs           GetHeadersAsync(config) → Dict<string,string>
    │       ├── IHttpEngine.cs             SendAsync(url, method, headers, body) → HttpResponse
    │       ├── ITransformStep.cs          HandlerName + ExecuteAsync(ctx, endpointDest)
    │       ├── IExecutionLogger.cs        IniciarLote/Finalizar, IniciarPaso/Finalizar, Pagina, Token
    │       └── IRepository.cs            GetInterface/Endpoint/Auth, InsertStaging, Log CRUD
    │
    ├── IntegraRH.Data/                    Capa de datos (SQLite + Dapper)
    │   ├── IntegraRH.Data.csproj          Microsoft.Data.Sqlite.Core, SQLCipher, Dapper
    │   ├── ServiceCollectionExtensions.cs AddIntegraRHData(connectionString)
    │   ├── Migrations/
    │   │   └── schema_sqlite.sql          Fuente copiada a raíz de publicación
    │   └── Repositories/
    │       ├── SqliteRepository.cs        Implementa IRepository. Métodos públicos extra:
    │       │                              UpdateTokenAsync(), ActualizarProximaEjecucionAsync()
    │       └── ExecutionLogger.cs         Implementa IExecutionLogger. Delega a IRepository.
    │
    ├── IntegraRH.Engine/                  Motor de integración (Windows Service)
    │   ├── IntegraRH.Engine.csproj        Deps: Hosting.WindowsServices, Http.Polly, Polly
    │   ├── Program.cs                     Host builder: DI wiring, Windows Service, appsettings
    │   ├── EngineWorker.cs                BackgroundService: EnsureSchema + PeriodicTimer loop
    │   ├── ServiceCollectionExtensions.cs AddIntegraRHEngine(intervalSeconds)
    │   ├── appsettings.json               DatabasePath, SchedulerIntervalSeconds
    │   ├── appsettings.Development.json   DatabasePath relativo a proyecto, interval 10s
    │   ├── Auth/
    │   │   ├── BasicAuthProvider.cs       Username:Password → Base64 → Authorization header
    │   │   ├── ApiKeyAuthProvider.cs      ApiKey + KeyHeaderName + KeyPrefix → header
    │   │   ├── OAuthClientCredProvider.cs ClientId+Secret → POST → token + cacheo en DB
    │   │   ├── SamlBearerAuthProvider.cs  .p12 → X509 → SAML XML → firma → Base64 → POST → token
    │   │   └── AuthProviderFactory.cs     Resuelve IAuthProvider por TipoAuth
    │   ├── Http/
    │   │   ├── HttpEngine.cs              Implementa IHttpEngine. Usa IHttpClientFactory.
    │   │   ├── UrlBuilder.cs              Construye URL con query params estáticos + paginación
    │   │   └── JsonExtractor.cs           GetValue(path), ExtractDataArray(path), IsLastPage()
    │   └── Orchestration/
    │       ├── Orchestrator.cs            Loop de pasos, gestión de lote, always-reschedule
    │       ├── PaginationEngine.cs        Loop de páginas: HTTP → JSON → staging → log
    │       └── OutboundDispatcher.cs      Lee PayloadQueue → HTTP POST → actualiza estado
    │
    └── IntegraRH.Web/                     UI de configuración (Blazor Server)
        ├── IntegraRH.Web.csproj           Deps: Blazor.Bootstrap 3.3.0
        ├── Program.cs                     Blazor Server + AddIntegraRHData + BlazorBootstrap
        ├── appsettings.json
        ├── appsettings.Development.json
        └── Components/
            ├── App.razor                  HTML shell con assets locales
            ├── Routes.razor               Router con MainLayout como default
            ├── Layout/
            │   └── MainLayout.razor       Sidebar oscuro + área de contenido
            └── Pages/
                ├── Dashboard.razor        Tarjetas resumen + tabla interfaces pendientes
                ├── Interfaces.razor       Lista de interfaces con pasos y estado
                ├── Endpoints.razor        Configuración de endpoints
                ├── Authentication.razor   Configuración de autenticaciones
                ├── Mappings.razor         Mappings y utilidades de descubrimiento
                ├── Monitor.razor          Tabla pendientes + auto-refresh 10s
                └── Logs.razor             Historial y detalle por lote
```

---

## 4. Modelo de datos

### Repositorio operativo: SQLite
La fuente que se publica es `src/IntegraRH.Data/Migrations/schema_sqlite.sql`, copiada como `schema_sqlite.sql` a la raíz de salida. `database/schema_sqlite.sql` es otra copia de desarrollo: mantenerlas alineadas y validar una base nueva antes de entregar.

Los scripts `database/schema_sqlserver*.sql` y la referencia INTEGRARH_DEV pertenecen a herramientas/antecedentes; no demuestran un repositorio SQL Server operativo.

### Tablas y su propósito

```
Config_Authentication       Credenciales por sistema externo (1 fila por sistema)
Config_AuthParams           Parámetros extendidos de auth (clave-valor por AuthID)
                            → CertificadoPath, CertPassphrase, AssertionUserId (SF Prod)
                            → KeyHeaderName, KeyPrefix (API Key)

Config_Endpoints            API endpoints configurables (URL, método, paginación, staging)
Config_EndpointHeaders      Headers HTTP estáticos por endpoint
Config_EndpointParams       Parámetros query/body por endpoint
Config_FieldMappings        JSON path → columna staging (Value001..Value200 o columna dedicada)

Config_Interfaces           Scheduling, claim/lease y ParametrosEjecucion efímeros
Config_InterfaceSteps       Pasos, filtros y ReconciliacionID
Config_TransformMappings    Construcción del payload y clave de consolidación
Config_Reconciliaciones     Identidad entre sistemas, una o varias por interfaz
Config_ReconciliacionCampos Atributos comparados para C2/C3
Config_ReconciliacionAcciones Acciones por clasificación

Staging_GenericData         Tabla staging genérica con 200 columnas Value001..Value200
Outbound_PayloadQueue       Cola de payloads JSON pendientes de envío a APIs destino

Log_ExecutionBatches        Un registro por ejecución de interfaz (lote)
Log_ExecutionSteps          Un registro por paso dentro del lote
Log_PaginacionInbound       Un registro por página en endpoints paginados
Schema_Version              Control de versiones del schema para migraciones
```

### Relaciones clave

```
Config_Authentication (1) ──── (N) Config_AuthParams
Config_Authentication (1) ──── (N) Config_Endpoints (via AuthID)
Config_Endpoints (1) ──── (N) Config_EndpointHeaders  [CASCADE DELETE]
Config_Endpoints (1) ──── (N) Config_EndpointParams
Config_Endpoints (1) ──── (N) Config_FieldMappings
Config_Interfaces (1) ──── (N) Config_InterfaceSteps
Config_InterfaceSteps → EndpointID_Inbound  → Config_Endpoints
Config_InterfaceSteps → EndpointID_Outbound → Config_Endpoints
Log_ExecutionBatches (1) ──── (N) Log_ExecutionSteps
Log_ExecutionBatches (1) ──── (N) Log_PaginacionInbound
Log_ExecutionBatches (1) ──── (N) Outbound_PayloadQueue
```

### Columnas críticas en Config_Endpoints (paginación)

| Columna | Tipo | Propósito | Ejemplo GeoVictoria |
|---|---|---|---|
| SoportaPaginacion | BIT/INTEGER | Flag de habilitación | 1 |
| TipoPaginacion | VARCHAR | PAGE_NUMBER, OFFSET, CURSOR | PAGE_NUMBER |
| JSONPath_PaginaActual | VARCHAR | Dónde está la página actual en el JSON | $.CurrentPage |
| JSONPath_TotalPaginas | VARCHAR | Dónde está el total de páginas | $.TotalOfPages |
| JSONPath_EsUltimaPagina | VARCHAR | Flag booleano de última página | $.IsLastPage |
| JSONPath_NodosDatos | VARCHAR | Dónde está el array de registros | $.Punches |
| NombreParamPagina | VARCHAR | Nombre del param HTTP de página | page |
| NombreParamTamano | VARCHAR | Nombre del param HTTP de tamaño | pageSize |
| TamanoPagina | INT | Registros por página | 100 |
| PaginaInicial | INT | Desde qué número empieza (1 o 0) | 1 |

### Columnas críticas en Config_Authentication (OAuth extendido)

| Columna | Propósito |
|---|---|
| TipoAuth | BASIC / API_KEY / OAUTH_CLIENT_CRED / OAUTH_SAML_BEARER |
| CompanyId | ID de empresa en SF (requerido para SAML Bearer) |
| ClientId | ID de la OAuth App en SF |
| OAuthGrantType | client_credentials / saml2_bearer |
| TokenActual | Token cacheado para reutilizar |
| FechaExpiracionToken | Cuándo vence el token (el motor renueva 5 min antes) |

### Config_AuthParams — convención de nombres

```
Para OAUTH_SAML_BEARER (SAP SuccessFactors Producción):
  CertificadoPath      → C:\Certs\sf_prod.p12
  CertPassphrase       → contraseña del .p12  [EsSensible=1]
  AssertionUserId      → usuario técnico en SF
  AssertionExpSeconds  → validez del assertion (default: 600 = 10 min)
  TokenExpSeconds      → vida útil del token (default: 43200 = 12 hs)
  SignAlgorithm        → SHA256withRSA (informativo, el motor usa RSA del cert)
  TlsVersion           → TLS1.2 (informativo)

Para API_KEY:
  KeyHeaderName        → nombre del header (ej: Authorization, X-Api-Key)
  KeyPrefix            → prefijo antes del valor (ej: "Bearer ", "Token ", "")

Para OAUTH_CLIENT_CRED:
  Scope                → scope OAuth si lo requiere la API
  BodyFormat           → form/json; UserFieldName y PassFieldName personalizan campos
  IncludeGrantType     → incluir grant_type; Audience no se consume en este provider
```

---

## 5. Capas del framework

### IntegraRH.Core (dominio puro)
Sin dependencias externas. Define los contratos que todas las demás capas respetan.
Cambiar la implementación de datos (SQLite → PostgreSQL) o del motor HTTP no requiere
tocar Core.

### IntegraRH.Data (infraestructura de datos)
`SqliteRepository` implementa `IRepository` usando Dapper.
`ExecutionLogger` implementa `IExecutionLogger` delegando a `IRepository`.

El método `InsertStagingAsync` es el más complejo: recibe un JSON array, consulta
`Config_FieldMappings` para saber qué columnas usar, y construye dinámicamente el
INSERT para la tabla staging del endpoint. Esto permite que el schema staging sea
100% configurable sin código.

El arranque verifica schema y aplica migraciones específicas. No es un reparador universal de bases incompletas. Con cifrado, el bootstrap inicial exige una base plana ya preparada con schema antes de generar la clave; consultar el [procedimiento de provisión](database/README-cifrado.md).

### IntegraRH.Engine (motor)

**AuthProviderFactory** resuelve el `IAuthProvider` correcto por `TipoAuth`.
Los providers de OAuth cachean el token en SQLite via `IExecutionLogger.ActualizarTokenAsync()`.
Antes de llamar al endpoint de autenticación, verifican `TokenVigente()` (5 min de margen).

**UrlBuilder** construye la URL final con query params. Para PAGE_NUMBER agrega el número
de página directo. Para OFFSET calcula `(pagina - PaginaInicial) * TamanoPagina`. Para
CURSOR usa el token extraído de la respuesta anterior.

**JsonExtractor** navega JSON paths simples (`$.campo`, `$.nivel1.campo`). Para la metadata
de paginación (TotalOfPages, IsLastPage, cursor) esto es suficiente. Para el array de datos
usa el mismo mecanismo pero retorna el array completo como string JSON para pasar a
`InsertStagingAsync`.

**PaginationEngine** es el loop principal de ingest:
1. Carga config del endpoint y auth
2. Construye headers de auth
3. Loop: construir URL → HTTP request → extraer metadata → extraer array → InsertStaging → log
4. Condición de parada: IsLastPage=true (primaria) o página - PaginaInicial + 1 >= TotalOfPages (failsafe)
   o cursor vacío (para CURSOR) o endpoint sin paginación (una sola iteración)

**Orchestrator** coordina el pipeline completo de una interfaz:
1. Resuelve qué interfaz ejecutar (la indicada o la primera pendiente)
2. Abre el lote en Log_ExecutionBatches
3. Itera los steps en orden: InboundApi → PaginationEngine, ConsolidateTransform → ITransformStep,
   OutboundApi → OutboundDispatcher
4. Intenta cerrar lote y reprogramar en `finally`; una interrupción puede impedir el cierre. El claim/lease y el barrido de huérfanos permiten recuperación, no reanudación desde el paso fallido.

Handlers registrados: **StagingToJson** (consolidación, clave obligatoria, modo por entidad/lote) y **Reconcile** (staging del lote actual, múltiples reconciliaciones, comparación y enrutamiento). C4 solo registra NO-TOCAR; C6 significa derecha sin claves útiles y exige política explícita. C8–C16 del análisis histórico no son ramas implementadas.

El hash incremental compara el origen consigo mismo y actualiza estado antes de la entrega. El checkpoint por interfaz/endpoint avanza al máximo observado al cerrar COMPLETADO, incluso en simulación. `collect` se acota al lote actual cuando el motor aporta ese contexto y no recicla filas anteriores si está vacío. Los consumidores legacy sin lote conservan el último lote con datos por endpoint; `@alta` puede consultar una entrega anterior. No implica aislamiento completo entre tenants.

### IntegraRH.Web (UI)
Comparte el mismo `IRepository` que el motor. Las páginas de configuración leen directamente
de la misma base SQLite y también escriben en ella.

**Estado actual de la UI:** configuración de autenticaciones/endpoints/mappings/interfaces, dashboard, monitor, logs, staging, cola y mantenimiento. La matriz de reconciliación requiere SQL controlado; la cola es de consulta sin reencolado/cancelación.

«Ejecutar ahora» actualiza `Config_Interfaces`: no llama a una API propia del Engine. El modal descubre `{{param:...}}` en rutas y body templates de endpoints/pasos activos, no en todos los campos configurables. Los parámetros se consumen al abrir lote, no se heredan y no forman una cola durable de disparos.

---

## 6. Tipos de autenticación soportados

### BASIC
```
Username:Password → UTF-8 bytes → Base64 → "Basic <b64>"
Header: Authorization: Basic dXNlcjpwYXNz
```
Usado por: SAP SuccessFactors Sandbox

### API_KEY
```
ApiKey + prefijo configurado en Config_AuthParams
Header: <KeyHeaderName>: <KeyPrefix><ApiKey>
Ejemplo: Authorization: Bearer mi_api_key_aqui
```
Usado por: GeoVictoria (confirmar nombre exacto del header con la documentación de GeoVictoria)

### OAUTH_CLIENT_CRED
```
POST AuthURL con:
  grant_type=client_credentials
  client_id=<ClientId>
  client_secret=<ApiSecret>
  scope=<Scope> (opcional, desde Config_AuthParams)
→ Recibe access_token + expires_in
→ Cachea en Config_Authentication.TokenActual
```

### OAUTH_SAML_BEARER (SAP SuccessFactors Producción)
```
1. Cargar certificado X.509 desde .p12 (X509Certificate2)
2. Construir SAML 2.0 Assertion XML:
   - Issuer: ClientId
   - NameID: AssertionUserId
   - Recipient: AuthURL
   - Audience: www.successfactors.com
   - Validez: AssertionExpSeconds (default 600s)
3. Firmar con SignedXml + clave privada RSA del certificado
4. Base64(UTF8(xml firmado))
5. POST AuthURL:
   grant_type=urn:ietf:params:oauth:grant-type:saml2-bearer
   client_id=<ClientId>
   company_id=<CompanyId>
   assertion=<base64>
6. Recibe access_token (válido ~12hs = TokenExpSeconds)
7. Cachea token → reutiliza hasta 5 min antes del vencimiento
```
Implementado en: `src/IntegraRH.Engine/Auth/SamlBearerAuthProvider.cs`

**Para obtener el certificado de SF Producción:**
SF Admin → Manage OAuth2 Client Applications → Application → Download Certificate (.p12)
El .p12 viene con su passphrase del administrador de SF.

---

## 7. Tipos de paginación soportados

### PAGE_NUMBER (GeoVictoria)
```json
Respuesta: { "Punches": [...], "IsLastPage": false, "CurrentPage": 1, "TotalOfPages": 15 }
URL:       GET /api/v1/punches?page=1&pageSize=100
Condición de parada: IsLastPage=true (primaria) o CurrentPage >= TotalOfPages (failsafe)
PaginaInicial: 1
```

### OFFSET (SAP SuccessFactors OData v2)
```json
Respuesta: { "d": { "results": [...], "__count": "1500" } }
URL pág 1: GET /odata/v2/User?$skip=0&$top=100&$format=json
URL pág 2: GET /odata/v2/User?$skip=100&$top=100&$format=json
Condición: cuando la respuesta devuelve menos registros que $top
PaginaInicial: 0
NombreParamPagina: $skip
NombreParamTamano: $top
```

### CURSOR
```json
Respuesta: { "data": [...], "nextCursor": "eyJpZCI6MTAwfQ==" }
URL pág 1: GET /api/items?pageSize=100
URL pág 2: GET /api/items?pageSize=100&cursor=eyJpZCI6MTAwfQ==
Condición: nextCursor es null o vacío
```

---

## 8. Flujo de ejecución end-to-end

> Esquema simplificado del pipeline original. El scheduler actual reserva por claim/lease y ejecuta un pool configurable; también existen SYNC_TENANTS y AUTH_REFRESH. La simulación intercepta la entrega antes de auth/transporte y marca SIMULADO. Detalle vigente en el manual técnico.

```
[Startup del servicio]
  EngineWorker.ExecuteAsync()
    → IRepository.EnsureSchemaAsync()     Crea tablas SQLite si no existen
    → PeriodicTimer cada N segundos
        → Orchestrator.ExecuteAsync(interfaceID: null)

[Por cada tick del timer]
  Orchestrator
    1. GetInterfacesPendientesAsync()     Lee Config_Interfaces donde:
                                          EsActivo=1 AND ProximaEjecucion <= NOW
                                          AND hora actual dentro de ventana horaria
    2. Si no hay pendientes → return (no log, no lote)
    3. IniciarLoteAsync()                 Inserta en Log_ExecutionBatches, retorna LoteID
    4. Por cada step en orden:

       [INBOUND_API]
         PaginationEngine.IngestAsync(endpointID)
           → GetEndpointAsync()           Carga config + headers + params + mappings
           → GetAuthAsync()               Carga credenciales + Config_AuthParams
           → AuthProviderFactory.GetHeadersAsync()
               → Si token vigente: reusar
               → Si no: llamar AuthURL, cachear token
           → Loop de paginación:
               IniciarPaginaAsync()
               UrlBuilder.Build()         URL + query params + parámetro de página
               HttpEngine.SendAsync()     HTTP GET con headers de auth
               JsonExtractor.ExtractDataArray()
               IRepository.InsertStagingAsync()
                 → Lee Config_FieldMappings
                 → Construye INSERT dinámico
                 → Inserta en Staging_GenericData (o tabla dedicada)
               FinalizarPaginaAsync()
               → Siguiente página hasta IsLastPage o TotalOfPages

       [CONSOLIDATE_TRANSFORM]
         Resuelve ITransformStep por HandlerName
         ITransformStep.ExecuteAsync(ctx, endpointIDDestino)
           → Lee Staging_GenericData WHERE LoteID = ctx.LoteID
           → Aplica lógica de negocio
           → Inserta en Outbound_PayloadQueue o tabla destino

       [OUTBOUND_API]
         OutboundDispatcher.DispatchAsync(endpointIDDestino)
           → GetPendingOutboundAsync(endpointIDDestino)
             (cola POR DESTINO: PENDIENTE + REINTENTO de lotes
              anteriores también se reenvían; ERROR = dead-letter)
           → Por cada payload:
               HttpEngine.SendAsync(url, POST, headers, payloadJSON)
               UpdateOutboundEstadoAsync(ENVIADO / ERROR / REINTENTO)
               (ERROR tras 3 intentos fallidos; fallo aislado por
                payload; circuito abierto pospone sin consumir
                intentos)

    5. [finally — siempre, incluso si hubo error]
       FinalizarLoteAsync(COMPLETADO / CON_ERRORES / FALLIDO)
       ActualizarProximaEjecucionAsync()
         → UPDATE Config_Interfaces SET
             UltimaEjecucion = NOW,
             ProximaEjecucion = CalcularProximaEjecucion(unidad, intervalo, UTC)
```

---

## 9. Cómo agregar una nueva integración

> Los ejemplos SQL de §§9–12 son históricos, combinan sintaxis SQL Server con referencias SQLite y contienen placeholders; no son scripts listos para ejecutar ni describen IF16. Usar la [guía vigente](docs/guia-configurar-interfaz.md), validar IDs/contratos y no activar interfaces sin autorización. No cargar secretos en scripts versionados.

### Paso 1: Registrar autenticación

```sql
-- En INTEGRARH_DEV o directamente en integrarh.db
INSERT INTO Config_Authentication (SistemaOrigen, TipoAuth, ...)
VALUES ('MiSistema', 'API_KEY', ...);

DECLARE @AuthID INT = SCOPE_IDENTITY(); -- SQL Server
-- En SQLite: SELECT last_insert_rowid();

-- Parámetros extendidos si aplica
INSERT INTO Config_AuthParams (AuthID, ParamNombre, ParamValor, EsSensible)
VALUES (@AuthID, 'KeyHeaderName', 'X-Api-Key', 0);
```

### Paso 2: Registrar endpoint

```sql
INSERT INTO Config_Endpoints (
    SistemaOrigen, AuthID, NombreEndpoint,
    URL_Base, RutaEndpoint, MetodoHTTP,
    TablaStagingDestino,
    -- Paginación si aplica:
    SoportaPaginacion, TipoPaginacion,
    JSONPath_PaginaActual, JSONPath_TotalPaginas, JSONPath_EsUltimaPagina,
    JSONPath_NodosDatos, NombreParamPagina, NombreParamTamano,
    TamanoPagina, PaginaInicial
)
VALUES (...);
```

### Paso 3: Configurar field mappings

```sql
-- Mapear campos JSON → columnas staging
-- JSON example: { "data": [{ "id": "123", "name": "Juan", "dept": "IT" }] }
INSERT INTO Config_FieldMappings
    (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino)
VALUES
    (@EndpointID, '$.id',   'Value001', 'TEXT', 'id'),
    (@EndpointID, '$.name', 'Value002', 'TEXT', 'name'),
    (@EndpointID, '$.dept', 'Value003', 'TEXT', 'department');
```

### Paso 4: Crear interfaz con scheduling

```sql
INSERT INTO Config_Interfaces
    (NombreInterface, Descripcion, TipoUnidadTiempo, IntervaloTiempo,
     HoraInicio, HoraFinPermitida, EsActivo)
VALUES
    ('MiIntegracion_Diaria', 'Sincroniza datos desde MiSistema',
     'HORAS', 6, '06:00:00', '22:00:00', 1);

DECLARE @InterfaceID INT = SCOPE_IDENTITY();
```

### Paso 5: Agregar pasos al pipeline

```sql
-- Paso 1: Extracción inbound
INSERT INTO Config_InterfaceSteps
    (InterfaceID, OrdenPaso, TipoPaso, EndpointID_Inbound, EsActivo)
VALUES (@InterfaceID, 1, 'INBOUND_API', @EndpointID, 1);

-- Paso 2: Transformación (si tiene lógica custom)
INSERT INTO Config_InterfaceSteps
    (InterfaceID, OrdenPaso, TipoPaso,
     EndpointID_Inbound, EndpointID_Outbound, TransformHandler, EsActivo)
VALUES (@InterfaceID, 2, 'CONSOLIDATE_TRANSFORM',
        @EndpointID_Inbound, @EndpointID_Outbound,
        'MiSistemaTransform', 1);

-- Paso 3: Envío outbound (si aplica)
INSERT INTO Config_InterfaceSteps
    (InterfaceID, OrdenPaso, TipoPaso, EndpointID_Outbound, EsActivo)
VALUES (@InterfaceID, 3, 'OUTBOUND_API', @EndpointID_Destino, 1);
```

### Paso 6: Implementar ITransformStep (si la integración lo requiere)

```csharp
// En IntegraRH.Engine o en un proyecto separado referenciado por Engine
public class MiSistemaTransform : ITransformStep
{
    public string HandlerName => "MiSistemaTransform"; // debe coincidir con Config_InterfaceSteps

    private readonly IRepository _repo;

    public MiSistemaTransform(IRepository repo) { _repo = repo; }

    public async Task<StepResult> ExecuteAsync(
        IntegrationContext ctx, int? endpointIdDestino, CancellationToken ct = default)
    {
        // Leer datos del staging (filtrar por ctx.LoteID)
        // Transformar / enriquecer
        // Insertar en Outbound_PayloadQueue si hay destino outbound
        // Retornar StepResult.Ok(registros) o StepResult.Fail(error)
    }
}
```

### Paso 7: Registrar el transform handler en Program.cs

```csharp
// En src/IntegraRH.Engine/Program.cs, línea comentada:
builder.Services.AddSingleton<ITransformStep, MiSistemaTransform>();
```

---

## 10. Configuración de GeoVictoria (caso de prueba A)

**JSON de respuesta de GeoVictoria (Punches):**
```json
{
    "Punches": [
        {
            "Type": "Ingreso",
            "Date": "20260923065100",
            "Origin": "RCGPRS",
            "GroupDescription": "Externos P.",
            "UploadDate": "20260923095156",
            "ShiftPunchType": "Entrada",
            "UserIdentifier": "20264195706",
            "AssignedInBook": true,
            "BoxSn": "NYU7253901328",
            "IdTask": "",
            "IdProject": "",
            "PunchId": "nE1ZPMKTX_L7PU_ZC918HQ",
            "Checksum": "5J0PGJDQNR--..."
        }
    ],
    "IsLastPage": false,
    "CurrentPage": 1,
    "TotalOfPages": 15
}
```

**Campos mapeados:**

| Value | JSON_Path | Campo |
|---|---|---|
| Value001 | $.Type | Type (Ingreso/Salida) |
| Value002 | $.Date | Date (YYYYMMDDHHmmss) |
| Value003 | $.Origin | Origin |
| Value004 | $.GroupDescription | GroupDescription |
| Value005 | $.UploadDate | UploadDate |
| Value006 | $.ShiftPunchType | ShiftPunchType |
| Value007 | $.UserIdentifier | UserIdentifier (RUT) |
| Value008 | $.AssignedInBook | AssignedInBook |
| Value009 | $.BoxSn | BoxSn |
| Value010 | $.IdTask | IdTask |
| Value011 | $.IdProject | IdProject |
| Value012 | $.PunchId | PunchId |
| Value013 | $.Checksum | Checksum |

**SQL de configuración completa:**
```sql
-- 1. Auth (ajustar TipoAuth y credenciales según documentación de GeoVictoria)
INSERT INTO Config_Authentication
    (SistemaOrigen, TipoAuth, ApiKey, MetodoHTTP, EsActivo)
VALUES ('GeoVictoria', 'API_KEY', 'TU_API_KEY_AQUI', 'GET', 1);

DECLARE @AuthID_GV INT = SCOPE_IDENTITY();

INSERT INTO Config_AuthParams (AuthID, ParamNombre, ParamValor, EsSensible)
VALUES
    (@AuthID_GV, 'KeyHeaderName', 'Authorization', 0),
    (@AuthID_GV, 'KeyPrefix', 'Bearer ', 0);

-- 2. Endpoint
INSERT INTO Config_Endpoints (
    SistemaOrigen, AuthID, NombreEndpoint,
    URL_Base, RutaEndpoint, MetodoHTTP,
    SoportaPaginacion, TipoPaginacion,
    JSONPath_PaginaActual, JSONPath_TotalPaginas, JSONPath_EsUltimaPagina,
    JSONPath_NodosDatos, NombreParamPagina, NombreParamTamano,
    TamanoPagina, PaginaInicial, EsActivo
) VALUES (
    'GeoVictoria', @AuthID_GV, 'Punches',
    'https://api.geovictoria.com', '/api/v1/punches', 'GET',
    1, 'PAGE_NUMBER',
    '$.CurrentPage', '$.TotalOfPages', '$.IsLastPage',
    '$.Punches', 'page', 'pageSize', 100, 1, 1
);

DECLARE @EndpointID_GV INT = SCOPE_IDENTITY();

-- 3. Field Mappings
INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo)
VALUES
    (@EndpointID_GV, '$.Type',             'Value001', 'TEXT', 'Type',             1),
    (@EndpointID_GV, '$.Date',             'Value002', 'TEXT', 'Date',             1),
    (@EndpointID_GV, '$.Origin',           'Value003', 'TEXT', 'Origin',           1),
    (@EndpointID_GV, '$.GroupDescription', 'Value004', 'TEXT', 'GroupDescription', 1),
    (@EndpointID_GV, '$.UploadDate',       'Value005', 'TEXT', 'UploadDate',       1),
    (@EndpointID_GV, '$.ShiftPunchType',   'Value006', 'TEXT', 'ShiftPunchType',   1),
    (@EndpointID_GV, '$.UserIdentifier',   'Value007', 'TEXT', 'UserIdentifier',   1),
    (@EndpointID_GV, '$.AssignedInBook',   'Value008', 'TEXT', 'AssignedInBook',   1),
    (@EndpointID_GV, '$.BoxSn',            'Value009', 'TEXT', 'BoxSn',            1),
    (@EndpointID_GV, '$.IdTask',           'Value010', 'TEXT', 'IdTask',           1),
    (@EndpointID_GV, '$.IdProject',        'Value011', 'TEXT', 'IdProject',        1),
    (@EndpointID_GV, '$.PunchId',          'Value012', 'TEXT', 'PunchId',          1),
    (@EndpointID_GV, '$.Checksum',         'Value013', 'TEXT', 'Checksum',         1);

-- 4. Interfaz con scheduling cada hora
INSERT INTO Config_Interfaces
    (NombreInterface, Descripcion, TipoUnidadTiempo, IntervaloTiempo,
     HoraInicio, HoraFinPermitida, EsActivo)
VALUES
    ('GeoVictoria_Punches', 'Sincronización de marcaciones desde GeoVictoria',
     'HORAS', 1, '06:00:00', '22:00:00', 1);

DECLARE @InterfaceID_GV INT = SCOPE_IDENTITY();

-- 5. Paso inbound
INSERT INTO Config_InterfaceSteps
    (InterfaceID, OrdenPaso, TipoPaso, EndpointID_Inbound, EsActivo)
VALUES (@InterfaceID_GV, 1, 'INBOUND_API', @EndpointID_GV, 1);
```

---

## 11. Configuración de SAP SuccessFactors Sandbox (caso de prueba B)

**Autenticación:** HTTP Basic (Username:Password)  
**API:** OData v2 → paginación OFFSET con `$skip` y `$top`  
**Entidad de ejemplo:** User (empleados)

```sql
-- 1. Auth Basic para Sandbox
INSERT INTO Config_Authentication
    (SistemaOrigen, TipoAuth, Username, Password, EsActivo)
VALUES ('SAP_SF_SBX', 'BASIC', 'usuario@empresa.com', 'password_sandbox', 1);

DECLARE @AuthID_SF INT = SCOPE_IDENTITY();

-- 2. Endpoint User OData
INSERT INTO Config_Endpoints (
    SistemaOrigen, AuthID, NombreEndpoint,
    URL_Base, RutaEndpoint, MetodoHTTP,
    SoportaPaginacion, TipoPaginacion,
    JSONPath_NodosDatos, NombreParamPagina, NombreParamTamano,
    TamanoPagina, PaginaInicial, EsActivo
) VALUES (
    'SAP_SF_SBX', @AuthID_SF, 'User',
    'https://apisalesdemo8.successfactors.com', '/odata/v2/User?$format=json', 'GET',
    1, 'OFFSET',
    '$.d.results', '$skip', '$top', 100, 0, 1
);

DECLARE @EndpointID_SF INT = SCOPE_IDENTITY();

-- 3. Field Mappings (ajustar según los campos que devuelve la entidad User)
-- Primero hacer un GET manual para ver la estructura del JSON
-- Ejemplo típico de campos User en SF:
INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsActivo)
VALUES
    (@EndpointID_SF, '$.userId',          'Value001', 'TEXT', 'userId',         1),
    (@EndpointID_SF, '$.firstName',       'Value002', 'TEXT', 'firstName',      1),
    (@EndpointID_SF, '$.lastName',        'Value003', 'TEXT', 'lastName',       1),
    (@EndpointID_SF, '$.email',           'Value004', 'TEXT', 'email',          1),
    (@EndpointID_SF, '$.department',      'Value005', 'TEXT', 'department',     1),
    (@EndpointID_SF, '$.jobTitle',        'Value006', 'TEXT', 'jobTitle',       1),
    (@EndpointID_SF, '$.location',        'Value007', 'TEXT', 'location',       1),
    (@EndpointID_SF, '$.hireDate',        'Value008', 'TEXT', 'hireDate',       1),
    (@EndpointID_SF, '$.status',          'Value009', 'TEXT', 'status',         1),
    (@EndpointID_SF, '$.managerId',       'Value010', 'TEXT', 'managerId',      1);

-- 4. Interfaz
INSERT INTO Config_Interfaces
    (NombreInterface, Descripcion, TipoUnidadTiempo, IntervaloTiempo, EsActivo)
VALUES ('SF_User_Sync', 'Sincronización de empleados desde SF Sandbox', 'HORAS', 4, 1);

DECLARE @InterfaceID_SF INT = SCOPE_IDENTITY();

INSERT INTO Config_InterfaceSteps (InterfaceID, OrdenPaso, TipoPaso, EndpointID_Inbound, EsActivo)
VALUES (@InterfaceID_SF, 1, 'INBOUND_API', @EndpointID_SF, 1);
```

**NOTA sobre OData SF y el $skip:**  
La condición de parada para OFFSET en PaginationEngine es cuando la respuesta devuelve
menos registros que `$top`. SF también puede devolver `$.d.__count` con el total — si se
configura `JSONPath_TotalRegistros = '$.d.__count'` el motor lo usa para calcular el progreso.

---

## 12. Configuración de SAP SuccessFactors Producción

**Diferencias respecto a Sandbox:**
- TipoAuth: `OAUTH_SAML_BEARER` (en lugar de BASIC)
- Requiere certificado X.509 (.p12) emitido desde SF Admin
- CompanyId y ClientId son obligatorios
- URL base diferente (api4.successfactors.com en lugar de apisalesdemo8)

```sql
-- 1. Auth SAML Bearer para Producción
INSERT INTO Config_Authentication (
    SistemaOrigen, TipoAuth, AuthURL, MetodoHTTP,
    CompanyId, ClientId, OAuthGrantType, EsActivo
) VALUES (
    'SAP_SF_PROD',
    'OAUTH_SAML_BEARER',
    'https://api4.successfactors.com/oauth/token',
    'POST',
    'TU_COMPANY_ID',     -- obtenido desde SF Admin
    'TU_CLIENT_ID',      -- de la OAuth 2.0 Client Application en SF
    'saml2_bearer',
    1
);

DECLARE @AuthID_SF_PROD INT = SCOPE_IDENTITY();

-- 2. Parámetros del certificado
INSERT INTO Config_AuthParams (AuthID, ParamNombre, ParamValor, EsSensible)
VALUES
    (@AuthID_SF_PROD, 'CertificadoPath',     'C:\Certs\sf_prod.p12', 0),
    (@AuthID_SF_PROD, 'CertPassphrase',      'TU_PASSPHRASE',         1),
    (@AuthID_SF_PROD, 'AssertionUserId',     'usuario_tecnico_sf',    0),
    (@AuthID_SF_PROD, 'AssertionExpSeconds', '600',                   0),
    (@AuthID_SF_PROD, 'TokenExpSeconds',     '43200',                 0);

-- 3. Endpoint (igual que Sandbox pero con URL de producción y AuthID diferente)
INSERT INTO Config_Endpoints (
    SistemaOrigen, AuthID, NombreEndpoint,
    URL_Base, RutaEndpoint, MetodoHTTP,
    SoportaPaginacion, TipoPaginacion,
    JSONPath_NodosDatos, NombreParamPagina, NombreParamTamano,
    TamanoPagina, PaginaInicial, EsActivo
) VALUES (
    'SAP_SF_PROD', @AuthID_SF_PROD, 'User',
    'https://api4.successfactors.com', '/odata/v2/User?$format=json', 'GET',
    1, 'OFFSET', '$.d.results', '$skip', '$top', 200, 0, 1
);
```

**Cómo obtener el certificado en SF Admin:**
1. Ir a: Admin Center → Manage OAuth2 Client Applications
2. Crear o seleccionar la OAuth App
3. Generar X.509 Certificate → descargar .p12
4. El administrador de SF proporciona la passphrase del .p12
5. Copiar el .p12 al servidor donde corre IntegraRH.Engine
6. Actualizar `CertificadoPath` en Config_AuthParams

---

## 13. Transform Steps personalizados

Los handlers StagingToJson y Reconcile ya resuelven casos configurables. Los ejemplos siguientes son plantillas incompletas para extensiones, no código listo para compilar.

Un `ITransformStep` es una clase C# que implementa la lógica de negocio entre
el staging inbound y el payload outbound.

**Contrato:**
```csharp
public interface ITransformStep
{
    string HandlerName { get; }  // Nombre para referenciar en Config_InterfaceSteps
    Task<StepResult> ExecuteAsync(
        IntegrationContext ctx,
        int? endpointIdDestino,
        CancellationToken ct = default);
}
```

**Template base para un transform step:**
```csharp
public class NombreTransform : ITransformStep
{
    public string HandlerName => "NombreTransform";

    private readonly IRepository _repo;

    public NombreTransform(IRepository repo) { _repo = repo; }

    public async Task<StepResult> ExecuteAsync(
        IntegrationContext ctx, int? endpointIdDestino, CancellationToken ct = default)
    {
        try
        {
            // 1. Leer datos del staging para este lote
            // Usar Dapper directamente via SqliteRepository si IRepository
            // no tiene el método específico que necesitás

            // Ejemplo: leer Staging_GenericData filtrado por LoteID
            // var rows = await conn.QueryAsync("SELECT Value001, Value002 FROM
            //     Staging_GenericData WHERE LoteID = @loteID", new { loteID = ctx.LoteID });

            // 2. Aplicar lógica de transformación
            // - Mapeo de campos
            // - Lookup en tablas locales
            // - Validaciones de negocio
            // - Enriquecimiento de datos

            // 3. Si hay destino outbound, construir payload JSON e insertar en cola
            if (endpointIdDestino.HasValue)
            {
                var payload = /* construir JSON destino */;
                await _repo.EnqueueOutboundAsync(
                    ctx.LoteID, ctx.InterfaceID, endpointIdDestino.Value, payload, ct);
            }

            return StepResult.Ok(registros: 0);
        }
        catch (Exception ex)
        {
            return StepResult.Fail(ex.Message);
        }
    }
}
```

**Registrar en Program.cs:**
```csharp
builder.Services.AddSingleton<ITransformStep, NombreTransform>();
```

---

## 14. Workflow de desarrollo → producción

### En el entorno de desarrollo

1. Preparar SQLite de prueba con schema/configuración validados y sin activación accidental.
2. Configurar autenticación, endpoints, pasos, mappings y reconciliaciones.
3. Ensayar solo en un entorno autorizado; arrancar el Engine habilita el scheduler y puede consultar/enviar a APIs reales.
4. Verificar staging, logs, cola y valores posteriores del destino; HTTP 200 no prueba equivalencia funcional.

### Exportar configuración al .db del cliente

`database/export_to_sqlite.ps1` existe como herramienta de exportación desde SQL Server; revisar su alcance y esquema antes de usarlo. No es un paso obligatorio del desarrollo actual.

La entrega debe partir de una base nueva sin PII, staging, logs ni cola de demo. SQLite estándar sirve para preparar una base plana, no para abrir una SQLCipher sin proveedor/clave. Seguir el [instructivo de instalación](docs/instructivo-implementacion-cliente.md).

### Compilar el ejecutable

```powershell
# Compilar Engine como ejecutable autónomo para Windows x64
dotnet publish src/IntegraRH.Engine/IntegraRH.Engine.csproj `
    -c Release `
    -r win-x64 `
    --self-contained `
    -p:PublishSingleFile=true `
    -o publish/IntegraRH-v1.0

# Conservar TODA la salida de publicación, incluidos nativos SQLCipher.
# Preparar base y provisión según el instructivo; no iniciar envíos por este ejemplo.
```

### Instalar en el servidor del cliente

```powershell
# Copiar archivos al servidor
# C:\IntegraRH\
#   IntegraRH.Engine.exe
#   integrarh.db
#   appsettings.json
#   schema_sqlite.sql y recursos nativos de la publicación

# Instalar como Windows Service
sc.exe create "IntegraRH Engine" `
    binPath= "C:\IntegraRH\IntegraRH.Engine.exe" `
    start= auto `
    DisplayName= "IntegraRH Integration Engine"

# Iniciar el servicio
sc.exe start "IntegraRH Engine"

# Verificar estado
sc.exe query "IntegraRH Engine"

# Ver logs en Windows Event Viewer:
# Windows Logs → Application → Source: IntegraRH
```

### Actualizar configuración en el cliente (sin recompilar)

Usar la administración disponible o un procedimiento de migración controlado compatible con SQLCipher. Respaldar de forma consistente y validar activación/pendientes. Reemplazar la base o reiniciar no debe formar parte automática de cualquier ajuste.

---

## 15. Comandos útiles

Son referencias para ejecución autorizada, no acciones realizadas por esta revisión. Para la demo existente usar `subir-aislado.bat`; no reconstruir, reiniciar ni reemplazar su base para comprobar documentos.

```powershell
# Compilar toda la solución
dotnet build IntegraRH.sln

# Restaurar paquetes NuGet
dotnet restore IntegraRH.sln

# Correr la suite de pruebas; el resultado debe verificarse en cada ejecución
dotnet test tests/IntegraRH.Data.Tests/IntegraRH.Data.Tests.csproj

# En CADA terminal, antes de arrancar Web o Engine: misma base absoluta preparada.
$env:IntegraRH__DatabasePath = (Join-Path (Get-Location) 'src\IntegraRH.Engine\integrarh.db')
# Fijar también CifradoEnReposo según esa base; no inferirlo de Development.

# Levantar UI de configuración (desarrollo)
dotnet run --project src/IntegraRH.Web/IntegraRH.Web.csproj
# → https://localhost:53010   (HTTP: 53011)

# En otra terminal, con la misma configuración de base/cifrado: motor en consola
$env:DOTNET_ENVIRONMENT = "Development"
dotnet run --project src/IntegraRH.Engine/IntegraRH.Engine.csproj

# Solo para una base NUEVA y plana: inicializar schema SQLite manualmente
# sqlite3.exe YA viene en la raíz del repo (no hace falta instalarlo):
#   https://sqlite.org/download.html solo si tu SO no trae el binario
.\sqlite3.exe src\IntegraRH.Engine\integrarh.db ".read database/schema_sqlite.sql"

# Solo base plana de desarrollo; sqlite3 estándar no abre SQLCipher sin clave/proveedor
.\sqlite3.exe src\IntegraRH.Engine\integrarh.db ".tables"
.\sqlite3.exe src\IntegraRH.Engine\integrarh.db "SELECT * FROM Config_Interfaces;"
.\sqlite3.exe src\IntegraRH.Engine\integrarh.db "SELECT * FROM Log_ExecutionBatches ORDER BY LoteID DESC LIMIT 10;"
```

> **Nota de rutas:** `IntegraRH:DatabasePath` se resuelve **contra el directorio del binario**
> (`AppContext.BaseDirectory`, p. ej. `bin/Debug/net8.0`), **no** contra el working directory.
> Por eso el valor de desarrollo del Web es relativo (`..\..\..\..\IntegraRH.Engine\integrarh.db`).
> Ver §17 para el detalle de portabilidad.


---

## 16. Documentación canónica

Este README es la introducción técnica y conserva ejemplos históricos explícitamente rotulados. **No asumir vigencia de todas las recetas antiguas.** El código/configuración efectivos prevalecen sobre las descripciones; los manuales distinguen capacidad, configuración, pruebas históricas y propuestas.

El registro detallado y **actualizado** de decisiones, mejoras aplicadas y pendientes vive
en `docs/`. Ese es el punto de partida para saber en qué estado está el proyecto:

- **`docs/documentacion-tecnica.md`** — registro técnico canónico: arquitectura, modelo de
  datos, ciclo del scheduler (§10.6), mejoras aplicadas y la lista de pendientes (§9).
  **Fuente de verdad para estado y próximas tareas.**
- **`docs/documentacion-funcional.md`** — descripción funcional orientada al usuario.
- **`docs/memo-ruta-saas.md`** y **`docs/resumen-ejecutivo.md`** — ruta de publicación como
  SaaS y resumen ejecutivo (existe copia `.docx` de cada documento generado con pandoc).
- [Instructivo de implementación](docs/instructivo-implementacion-cliente.md) y [seguridad](docs/seguridad-cifrado.md): instalación, cifrado, respaldo y recuperación.
- [Guía de interfaces](docs/guia-configurar-interfaz.md): configuración, variables/políticas F3 y guion de demo manual.
- [Guía de Catálogos](docs/guia-uso-catalogos.md) e [IF_LEGAJO paso a paso](docs/if-legajo-paso-a-paso.md): traducciones, aplicación F3 al aislado y límites de la prueba funcional.
- [Contexto de empleados](docs/contexto-alta-empleados.md): historia IF8 y estado IF16 en §10.
- [Escenarios RR.HH.](docs/escenarios-integracion-rrhh.md): análisis/propuestas, no catálogo de funciones terminadas.
- [Informe del 15/10](docs/informe-mejoras-2026-10-15.md): evidencia histórica; no resultado de una nueva auditoría.

> Las antiguas secciones de "estado al cierre de sesión" (bitácoras 02/10–08/10, planes ya
> ejecutados como el cifrado en reposo, y listas de próximas tareas) se retiraron de este
> archivo: ese historial se conserva en el control de versiones (git) y el estado vigente
> está en `docs/documentacion-tecnica.md`.

---

## 17. Llevar el proyecto a otra computadora

Esta sección es el procedimiento para **poner el proyecto a correr desde cero en una máquina
nueva** (o después de un formateo). Lo importante: **el código viaja por git, pero los datos,
los secretos y la passphrase de cifrado NO.**

### 17.1 Requisitos previos

- **.NET 8 SDK** (el stack es C#/.NET 8).
- **Git**.
- **Windows**: el cifrado en reposo usa **DPAPI** (`DpapiPassphraseStore`) y el producto se
  publica como Windows Service → el entorno de desarrollo/producción objetivo es Windows.
- `sqlite3.exe` **ya viene versionado en la raíz del repo** (no hace falta instalarlo; úsalo
  como `.\sqlite3.exe`).
- Opcional **PowerShell 7+** para `tools/make-secrets.ps1` (necesita `AesGcm`).

### 17.2 Clonar, restaurar, compilar y probar

```powershell
git clone <repo> IntegraRH
cd IntegraRH
dotnet restore IntegraRH.sln
dotnet build IntegraRH.sln -c Debug --warnaserror
dotnet test tests/IntegraRH.Data.Tests/IntegraRH.Data.Tests.csproj -c Debug --no-build
dotnet build tools/F3Verification/F3Verification.csproj -c Debug --no-dependencies --warnaserror
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/tools/InstanciasLocales.Tests.ps1
```

Ejecutar secuencialmente y detenerse si falla un paso. Estos comandos verifican código sin iniciar hosts ni ejecutar la captura/migración F3; las pruebas usan recursos temporales y dobles. El resultado de referencia del cierre fue 596 pruebas .NET y 72 comprobaciones PowerShell, no una garantía sobre otra instalación.

### 17.3 Qué NO trae el clone y qué debe provisionarse

| Qué | Por qué no viaja | Cómo se recrea |
|---|---|---|
| `*.db`, `*.db-shm`, `*.db-wal`, `*.bak` | Datos reales/credenciales locales | Provisión limpia o respaldo consistente con recuperación validada (§17.4) |
| `key.dat` | Passphrase SQLCipher protegida con DPAPI LocalMachine | No portable. Una clave nueva no abre la base anterior (§17.6) |
| `secrets.json` / `secrets.enc` / `secrets.*.json` | Credenciales | Regenerar con `tools/make-secrets.ps1` |
| `*.docx` / `*.pdf` | Derivados de los `.md` | Regenerar Word con respaldo y paridad (§17.7); PDF es otro derivado |
| `bin/`, `obj/`, `publish/`, `buildcheck/`, `deploy/`, `sandbox/webbuildcheck/`, `sandbox/webbuildcheck_ret/`, `tests/**/TestResults/` | Salidas de build/publicación y pruebas ignoradas | Compilar, publicar y provisionar la base por separado; no restaurar datos de demo automáticamente |
| `.vs/`, `*.log`, `/*.txt`, capturas y restos de particionado identificados | Artefactos locales con reglas específicas en `.gitignore` | No son requisitos del producto ni deben recrearse para arrancar |
| Fuentes históricas locales sin versionar | No pertenecen al índice de Git, aunque sigan visibles | Revisar individualmente antes de reutilizar; no copiarlas como migraciones vigentes |

> El **schema** sí viaja: `database/schema_sqlite.sql` y `src/IntegraRH.Data/Migrations/schema_sqlite.sql`. No todos los scripts presentes localmente en `database/` están versionados ni son migraciones aplicables.

La limpieza del 17/11 clasificó 287 archivos originalmente sin versionar: 186 artefactos ignorados, seis fuentes incorporadas y 95 históricos conservados sin versionar. El helper de parada y sus pruebas se crearon aparte. En el versionado posterior se incorporan **15 consultas SQL históricas de solo lectura**, comprobadas sobre esquema vacío en SQLite en memoria; quedan **80 históricos locales sin versionar**. Los IDs de esas consultas corresponden a la demo y sus salidas pueden contener PII: no son migraciones ni deben versionarse sus resultados. No se borraron archivos ni se ocultó `sandbox/` completo. Lista, límites e inventario inicial en [manual técnico §7](docs/documentacion-tecnica.md#7-pruebas-y-desarrollo-local).

Los cuatro batches y `tools/detener-instancia.ps1` **sí viajan por Git**; las bases y publicaciones que requieren, no. No son instaladores del cliente. Un clone obtiene únicamente commits disponibles en su origen; el cierre local no incluyó push ni despliegue.

### 17.4 Provisionar la base de datos

Dos caminos, excluyentes:

**(a) Copiar la base desde la máquina vieja** (conserva datos/credenciales ya configuradas):
```powershell
# Para una base plana: obtener antes un backup consistente con Engine/Web detenidos
# y conexiones cerradas, o mediante un mecanismo SQLite validado.
```
⚠️ Con SQLCipher, `key.dat` está protegido mediante **DPAPI LocalMachine**. Copiar DB + key.dat no basta en otra máquina. Diseñar y ensayar previamente una migración de clave/datos; reinyectar credenciales no recupera la clave SQLCipher. No copiar DB y WAL durante escrituras como una instantánea atómica; preservar sidecars de una interrupción hasta resolver su recuperación.

**(b) Provisionar limpia desde el schema** (máquina nueva sin datos):
```powershell
.\sqlite3.exe src\IntegraRH.Engine\integrarh.db ".read database/schema_sqlite.sql"
# No ejecutar semillas de demo automáticamente: revisar URLs, IDs y activación.
```
Este ejemplo usa la copia de desarrollo. Para distribución, usar el schema publicado desde Migrations y validar el conjunto de tablas/columnas. Las migraciones de arranque son específicas: no garantizan reparar cualquier base parcial. Con cifrado y sin key.dat, el bootstrap exige una base plana válida antes de generar la clave.

### 17.5 Ruta de la base y variables de entorno

- `IntegraRH:DatabasePath` se resuelve **contra `AppContext.BaseDirectory`** (la carpeta `bin/...`),
  **no** contra el directorio desde el que lancés. Revisar appsettings, ambiente y overrides efectivos: dos rutas distintas no comparten base. La demo aislada fija explícitamente la misma ruta absoluta para ambos procesos.
- Para correr **Web y Engine contra la misma base** en desarrollo, fijá el override por variable
  de entorno (doble guion bajo = jerarquía de config de .NET):
```powershell
$env:DOTNET_ENVIRONMENT     = "Development"                 # Engine
$env:IntegraRH__DatabasePath = (Join-Path (Get-Location) 'src\IntegraRH.Engine\integrarh.db')
```

### 17.6 Secretos y cifrado en reposo (el punto crítico al cambiar de máquina)

- Para entrega al cliente verificar cifrado efectivo true, incluidos overrides. El nombre del ambiente y el modo Cliente no lo garantizan.
- `key.dat` se guarda en `AppContext.BaseDirectory` de cada proceso y usa **DPAPI LocalMachine**, no aislamiento por usuario. Web y Engine en carpetas distintas necesitan la misma clave protegida para una base compartida. Primer bootstrap secuencial; ACL en base, claves y logs.
- `tools/make-secrets.ps1` genera `secrets.enc` (IRSEC1/AES-256-GCM). Su passphrase viaja por otro canal. La inyección elimina lógicamente el archivo; no garantiza destrucción física ni limpieza de todas las cadenas de memoria.
- `.plain.bak` corresponde a la base previa a la inyección y puede contener datos/secretos preexistentes. Custodiar y retirar conforme al procedimiento del cliente.
- **Restauración:** resguardar base consistente y clave, probar recuperación en la misma instalación. Para otra máquina se necesita un procedimiento de migración validado. Perder la clave no se resuelve con nuevos secrets: una reprovisión crea otra base, no recupera los datos anteriores.
- Referencia: [seguridad y cifrado](docs/seguridad-cifrado.md).

### 17.7 Regenerar los documentos `.docx`

Los `.docx`/`.pdf` están excluidos de Git; el Markdown es la fuente versionada. Después de editar un `.md` en `docs/`, regenerar inmediatamente su Word con Pandoc 3.x mediante el helper existente:

```powershell
.\tools\actualizar-documentos.ps1 -Fuentes docs/documentacion-tecnica.md -Pandoc pandoc
```

Si Pandoc no está en PATH, indicar su ruta absoluta en `-Pandoc`. Si Windows PowerShell bloquea la ejecución del script, puede ejecutarse el archivo en un proceso temporal, sin cambiar la política persistente:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/actualizar-documentos.ps1 -Fuentes docs/documentacion-tecnica.md -Pandoc pandoc
```

El script genera un candidato, verifica texto/tablas/código, respalda el Word anterior y comprueba el destino después de sustituirlo. Si Word está abierto y bloquea el archivo, conserva la revisión validada y falla explícitamente: cerrar el documento y repetir, sin dar por actualizado el destino.

Para comprobar todos los pares versionados sin regenerarlos:

```powershell
$fuentes = @(git ls-files -- 'docs/*.md')
if ($LASTEXITCODE -ne 0 -or $fuentes.Count -eq 0) { throw 'No se pudieron obtener las fuentes.' }
.\tools\actualizar-documentos.ps1 -Fuentes $fuentes -Pandoc pandoc -SoloVerificar
```

Si la política impide la invocación directa de la verificación conjunta, usar el mismo proceso temporal:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -Command '& .\tools\actualizar-documentos.ps1 -Fuentes @(git ls-files -- docs/*.md) -Pandoc pandoc -SoloVerificar'
```

En un clone nuevo, omitir `-SoloVerificar` para generarlos por primera vez. La paridad estructural no sustituye una revisión visual de paginación en Word; este helper no genera PDF.

### 17.8 Checklist rápido de migración

1. Instalar .NET 8 SDK + Git en la máquina nueva.
2. `git clone` → `dotnet restore` → `dotnet build` → `dotnet test` (verde).
3. Provisión limpia validada sin semillas automáticas, o backup consistente y recuperable.
4. Si está cifrada, validar recuperación de la clave; DPAPI LocalMachine no es portable por simple copia. Secrets no reemplaza esa clave.
5. Fijar ambiente, cifrado y ruta absoluta compartida; comprobar mismos datos/clave para Web y Engine antes del arranque.
6. `dotnet run` del Web (→ https://localhost:53010) y del Engine.
7. Verificar consolas y procesos de la instalación. Los lanzados por `dotnet` no se identifican solo con `Get-Process -Name IntegraRH.*`; el helper local reconoce únicamente las rutas absolutas documentadas en el manual técnico.
8. Regenerar `.docx` con `tools/actualizar-documentos.ps1` y verificar paridad (§17.7).

