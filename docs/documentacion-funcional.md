# IntegraRH — Documentación Funcional

**Versión del documento:** 1.7 — 17 de noviembre de 2026
**Identidad:** Integra·RH — Integration Manager. Un producto de BlatoRH.
**Alcance:** arquitectura funcional y capacidades contrastadas con el código y la configuración local; no constituye una certificación de todos los contratos externos. Destinada a
responsables de implementación, analistas funcionales y operadores. La documentación técnica
(interna de componentes) se trata en un documento aparte. F3 se aplicó al entorno aislado el 17/11/2026 después del ensayo en copia: publicación completa y esquema/configuración migrados, con hosts detenidos y las 18 interfaces inactivas. Después, el usuario ejecutó `10000002` en SIMULACIÓN (lote 786, 23 pasos). La adaptación posterior dejó IF16 con 24 pasos y lectura explícita de Visma tras las salidas del empleado, sin nuevas corridas ni cambios al Engine. Se preservó IF16 activa con su agenda; la inactividad anterior corresponde al cierre del despliegue. La prueba REAL integral y la aceptación funcional siguen pendientes; ni el despliegue ni el ensayo local acreditan UAT.

---

## Índice

1. [Qué es IntegraRH](#1-qué-es-integrarh)
2. [Características principales](#2-características-principales)
3. [Arquitectura general](#3-arquitectura-general)
4. [Conceptos del modelo de integración](#4-conceptos-del-modelo-de-integración)
5. [Plantillas de solicitud y dependencias entre pasos](#5-plantillas-de-solicitud-y-dependencias-entre-pasos)
6. [Transformación y consolidación](#6-transformación-y-consolidación)
7. [Multitenencia](#7-multitenencia)
8. [Monitoreo y operación](#8-monitoreo-y-operación)
9. [Modos de ejecución y seguridad](#9-modos-de-ejecución-y-seguridad)
10. [Encriptación y protección de datos](#10-encriptación-y-protección-de-datos)
11. [Distribución e implementación en el cliente](#11-distribución-e-implementación-en-el-cliente)
12. [Procesos automáticos de fondo](#12-procesos-automáticos-de-fondo)
13. [Glosario](#13-glosario)

---

## 1. Qué es IntegraRH

IntegraRH es una **plataforma configurable de integración de sistemas de RR. HH. mediante APIs REST**. Un administrador configura, desde una interfaz web, qué APIs
consultar, cómo extraer sus datos, cómo combinarlos y a dónde enviarlos; un motor ejecutivo
orquesta todo el proceso de forma automática y programada.

El caso de uso típico: consolidar información de recursos humanos que vive en dos o más
sistemas (por ejemplo, horarios en GeoVictoria y legajos en Visma/SuccessFactors) y entregarla
a un tercer sistema —o a un archivo JSON, o a una tabla de base de datos— ya combinada, de
manera periódica y confiable.

**Propiedades clave del producto:**

- Se despliega como **Engine y Web opcional**, con SQLite local. El cifrado depende de la configuración efectiva. Los sistemas externos siguen siendo dependencias de la integración.
- Endpoints, mappings y flujos son configurables dentro de los mecanismos soportados; nuevos contratos pueden requerir desarrollo. Parte de la reconciliación se configura mediante SQL controlado.
- Cada ejecución deja una bitácora; su disponibilidad posterior depende de la retención aplicada.
- Gestiona tenants operativos, autenticaciones y salud. Esto no equivale a aislamiento completo entre clientes de un SaaS.
- La marca visible es IntegraRH; solución, namespaces, ejecutables y claves de configuración conservan `IntegraRH`.

---

## 2. Características principales

| Capacidad | Descripción resumida |
|---|---|
| Configuración dinámica | Endpoints, autenticaciones, mapeos, interfaces y transformaciones tienen administración Web en modo Desarrollo; la matriz de reconciliación requiere configuración controlada adicional. |
| 4 tipos de autenticación | Básica (usuario/contraseña), API Key en header, OAuth 2.0 Client Credentials y OAuth SAML Bearer (SuccessFactors), con refresco automático de tokens OAuth. Para el destino de base de datos se usan credenciales de conexión propias. |
| Paginación adaptativa | Soporta paginación por número de página, por desplazamiento (offset) y por cursor; el motor recorre todas las páginas automáticamente. |
| Ingesta genérica con "staging" | Las respuestas JSON compatibles se aplanan a una tabla genérica de hasta 200 columnas, sin necesitar un esquema por integración. |
| Autodetección de campos | El motor puede inspeccionar una muestra real de la API y proponer mapeos; no es descubrimiento automático de empleados nuevos. |
| Modo incremental con claves de negocio | Solo traslada los registros que cambiaron desde la última ejecución, comparando por las claves de negocio que defina el usuario. |
| Encadenamiento entre pasos | Un paso puede pedir datos al paso anterior: listas de identificadores dinámicas con filtros comparadores, fechas relativas y paginación, mediante plantillas. |
| Consolidación con formato de salida | Define el JSON exacto a producir: campos, anidaciones por punto, claves de agrupación y combinaciones 1:N. |
| Filtro de entrega por paso | El paso de transformación puede descartar entidades antes de entregarlas, con condiciones configurables sobre los campos consolidados (sin programar). |
| Unidad de entrega configurable | Entrega un payload por entidad (el caso de una API) o un único payload con todas las entidades del lote (el caso de un archivo por ejecución), opcionalmente con una cabecera de metadatos para conciliación. |
| Salida a API, archivo o base de datos | Los payloads se entregan por HTTP (con reintentos y cola ordenada), como archivos .json en un directorio local, o mediante alta/actualización (UPSERT) sobre tablas de SQL Server. |
| Observabilidad | Dashboard global, salud por tenant, rastro de pipeline por ejecución (qué entró, qué salió y qué se descartó en cada paso), explorador de datos de staging, descarga de los payloads generados y exportación a CSV. |
| Multitenencia con sincronización | Catálogo de tenants con autenticaciones propias; puede sincronizarse automáticamente desde el sistema origen. |
| Seguridad en reposo | SQLCipher con `CifradoEnReposo=true`; modo Web Cliente para restringir edición y exposición. Son configuraciones independientes. |
| Implementación local | Paquete de publicación del Engine y Web opcional, con recursos nativos; provisión inicial en la máquina Windows del cliente. |
| Mantenimiento incorporado | Purga de histórico con vista previa, depuración de archivos de salida por antigüedad y refresco proactivo de tokens. |

---

## 3. Arquitectura general

### 3.1 Componentes

IntegraRH se compone de dos programas que comparten una misma base de datos de configuración
y ejecución (SQLite):

```
IntegraRH Web                         IntegraRH Engine
Administración y monitoreo           Scheduler y ejecución
Configuración y detección            Tokens, cola y retención
             │                               │
             └─────── lectura/escritura ───────┘
                             │
                     SQLite compartida
             Configuración, staging, cola y bitácora
             SQLCipher si CifradoEnReposo=true
```

- **Web**: interfaz de administración y monitoreo. Donde se diseñan las integraciones y se
  consultan los resultados. Las operaciones que requieren llamar a APIs reales (probar
  autenticación, detectar campos) las ejecuta invocado al motor.
- **Engine**: el ejecutor. Revisa las interfaces vencidas con una frecuencia configurable (`SchedulerIntervalSeconds`; 30 segundos por defecto) y las dispara;
  puede correr varias a la vez (el tope se configura, por defecto de a una) y antes de ejecutar
  cada interfaz la **reserva** mediante un claim con vencimiento y renovación. Una reserva vigente evita otra corrida de esa interfaz; si el servicio se corta, puede reclamarse al vencer. Esto no garantiza entrega exactamente una vez ni reanudación desde el paso interrumpido.
  También renueva tokens, gestiona la cola de envío y aplica las retenciones. Está diseñado
  para correr como servicio de Windows.

### 3.2 Modelos de datos que conviven

| Modelo | Contenido | Ciclo de vida |
|---|---|---|
| **Configuración** | Tenants, autenticaciones, endpoints, mapeos de campos, interfaces y sus pasos, definiciones de transformación | Persistente, editado por el administrador |
| **Staging** | Datos extraídos de las APIs, en filas genéricas de hasta 200 columnas, agrupados por lote | Histórico purgable desde Mantenimiento |
| **Colas de trabajo** | Cola de payloads por enviar (orden de llegada, reintentos, estado) y estado de claves de negocio para lo incremental | Se consume durante la ejecución |
| **Bitácora** | Ejecuciones, pasos, páginas HTTP, tokens, eventos de tenant | Histórico purgable desde Mantenimiento |

### 3.3 Flujo general de una integración

```
APIs origen ──(1) extracción por pasos inbound──▶ Staging
Staging ──────(2) transformación/consolidación──▶ Cola de payloads
Cola ─────────(3) entrega outbound──────────────▶ API destino / archivo .json / tabla BD
```

Cada flecha es un tipo de paso de la interfaz; las tres quedan registradas en la bitácora con
su propio resultado, tiempos y errores, y con su **balance de registros**: cuántos entraron,
cuántos salieron y cuántos se descartaron en el paso (sección 8.1).

---

## 4. Conceptos del modelo de integración

### 4.1 Autenticación

Define **cómo se autentica el motor** ante un grupo de endpoints. Tipos soportados:

| Tipo | Uso típico | Datos que pide |
|---|---|---|
| Básica | APIs simples, SuccessFactors sandbox | Usuario y contraseña |
| API Key | Gateways (p. ej. Azure APIM) | Nombre del header, prefijo y valor de `Config_Authentication.ApiKey` |
| OAuth Client Credentials | GeoVictoria, Visma | URL de token, client id, client secret; el token se cachea y renueva automáticamente |
| OAuth SAML Bearer | SuccessFactors producción | Certificado digital y endpoints de aserción; flujo completo sin intervención |
| Credenciales de base de datos | **Destino** de salida SQL Server | Usuario y contraseña de conexión (o autenticación integrada de Windows). No es un mecanismo HTTP: lo consume la entrega outbound, no la extracción |

Cada autenticación puede tener **parámetros adicionales por tenant** (por ejemplo, el
identificador de empresa de cada tenant de Visma). El estado del token (activo, vencido,
cancelado) se observa desde el panel.

### 4.2 Endpoints

Un endpoint es la **definición genérica y reutilizable de una llamada HTTP**: dirección, método,
tipo de cuerpo, plantilla de cuerpo, ruta JSON donde vienen los datos (por ejemplo
`$.Value[*]`), cabeceras fijas o derivadas de la autenticación, y modo de paginación.

El mismo objeto sirve para declarar **destinos de entrega**: una dirección con esquema `file://`
convierte al endpoint en un destino de archivos, y una con esquema `sqlserver://` en un destino
de base de datos (sección 6.3). La pantalla los muestra con un formulario adaptado: oculta los
campos propios de HTTP y expone los del destino (directorio de salida, tabla destino y —en el
caso de base de datos— el mapeo de campos del payload a columnas con su marca de clave).

Cuando el endpoint es de **entrada** (extracción), su formulario ofrece además la sección
**Descubrimiento incremental (checkpoint)** —habilitar, campo (de los mappings), tipo y
operador— para que el motor le pida al origen solo lo nuevo en cada corrida (ver §4.5).

Los endpoints se reutilizan entre interfaces compatibles. Sus rutas y cuerpos también pueden contener parámetros o dependencias; el paso puede reemplazar el cuerpo para especializar el flujo (sección 5.3). La reutilización exige revisar esas dependencias.

### 4.3 Mapeo de campos y staging

Cada endpoint se mapea contra la **tabla de staging genérica** (columnas `Value001…Value200`):
el administrador indica, por campo, la ruta JSON de origen y el destino; o bien usa la
**autodetección**, donde el motor llama a la API, analiza una muestra y propone los mapeos
completos con nombres legibles.

Reglas del mapeo:

- `EsClaveNegocio` identifica el registro para el estado incremental del origen. La agrupación usa `EsClaveConsolidacion` de los mappings de transformación; la identidad entre sistemas y la lista de campos comparados se configuran por separado en la reconciliación (§6.4).
- El mapeo puede limitarse a un subconjunto de campos; los no mapeados no se trasladan.
- Los nombres de campo detectados alimentan automáticamente las listas desplegables de las
  demás pantallas de configuración.

### 4.4 Interfaz: el pipeline configurable

Una **interfaz** es una integración completa: periodicidad, flag de activación y una lista
ordenada de **pasos**. Tipos de paso disponibles:

| Paso | Qué hace |
|---|---|
| Sincronizar tenants | Lee la lista de empresas/tenants del sistema origen y actualiza el catálogo local |
| Renovar tokens | Refresca proactivamente las autenticaciones OAuth próximas a vencer |
| Entrada API | Extrae un endpoint hacia staging; admite overrides de tenant, modo incremental y plantilla de cuerpo |
| Transformar y consolidar | Aplica la definición de transformación, evalúa el **filtro de entrega** del paso si lo tiene, y encola los payloads |
| Salida (entrega) | Entrega los payloads pendientes al endpoint de destino: API, archivo o base de datos |

Regla fundamental: **cada paso inbound extrae un solo endpoint**. Para consolidar dos APIs,
la interfaz lleva dos pasos de entrada (con cualquier número de páginas entre ellas) y luego
un paso de transformación.

Los pasos pueden **activarse/desactivarse** conservando su configuración. Cada corrida recorre los pasos activos por su orden; este debe respetar las dependencias. No hay una reanudación general desde el primer paso modificado.

**Disparo manual:** la Web solicita la ejecución de una interfaz activa y con pasos activos; bloquea el botón si ya está en ejecución. El Engine la recoge mediante el scheduler y respeta la ventana horaria. La solicitud se guarda en la propia interfaz, no en una cola de solicitudes manuales.

Si detecta `{{param:empleado}}` u otros parámetros en rutas o plantillas de cuerpo de pasos activos, la Web solicita sus valores y permite elegir real/simulación. Los parámetros se consumen y limpian al abrir el lote: la próxima ejecución no hereda el legajo. Si no detecta parámetros, no debe suponerse que aparecerá ese modal.

**Modelo de decisión:** programación/manual define **cuándo**; endpoints, parámetros, filtros y dependencias definen **qué población**; identidad y campos comparados definen **qué cambió**; la matriz de acciones define **qué entregar**. Elegir legajo no equivale a elegir alta/modificación. La ejecución automática necesita una selección de población completamente configurada; omitir el legajo no significa consultar todos.

La agenda se recalcula al guardar y al cerrar la corrida: `MINUTOS` se alinea al próximo múltiplo dentro de la hora (10:48, intervalo 10 → 10:50); `HORAS`/`DIAS` suman el intervalo al instante base UTC. Una fecha lejana no crea un modo exclusivamente manual.

### 4.5 Modos de extracción: completo, checkpoint e incremental por contenido

El motor puede reducir trabajo en dos capas diferentes. Su combinación exige evaluar las dependencias y las fotografías completas que necesita la reconciliación:

| Modo | Capa | Comportamiento |
|---|---|---|
| **Completo** (por defecto) | — | Procesa la respuesta de la consulta configurada, con sus filtros y límites de paginación; no implica todos los empleados |
| **Checkpoint** (descubrimiento incremental) | *Request-side* (endpoint) | El motor arma un `$filter=<campo> <operador> <valor>` con el watermark observado en la última corrida **COMPLETADA** y lo añade a la consulta, así el origen devuelve solo lo nuevo. El watermark avanza al **MAX** del campo visto en el lote (no al reloj). En la primera corrida no agrega filtro de checkpoint; mantiene los demás filtros |
| **Incremental por contenido** (`ModoIncremental`) | *Content-side* (paso) | Compara cada registro traído contra el estado guardado por **clave de negocio**; solo marca "nuevo/cambiado" lo que difiere y ese subconjunto avanza a consolidación |

- **Checkpoint**: se configura en el **endpoint de entrada** (sección "Descubrimiento incremental"
  del formulario, §4.2). **Requisito:** el campo elegido debe estar en *Mappings* (de ahí se toma
  su columna de staging) y ser **ordenable/monótono** (p. ej. `lastModifiedDateTime`, un
  identificador secuencial, una versión). Es un filtro de sintaxis **OData v2**; fuentes con otro
  lenguaje de filtro se configuran a mano por parámetros. Mecánica detallada: documentación técnica §3.10.
- **Incremental por contenido:** se habilita por paso; la clave efectiva proviene de `EsClaveNegocio` en los mappings activos del endpoint. Compara el hash de todos los campos mapeados contra el estado por endpoint, tenant y clave. Actualiza ese estado durante la ingesta, **antes de la entrega**; los registros iguales no se insertan en staging.

El hash compara el origen consigo mismo en el tiempo; no sustituye la comparación origen/destino de Reconcile. Aplicarlo a snapshots puede quitar filas necesarias para correlacionar entidades. El checkpoint también puede avanzar en una **simulación** que cierre `COMPLETADO`. Validar sembrado, recuperación y selección de población antes de habilitar estos mecanismos.

> ¿Cómo armo todo esto en la práctica? Ver la **guía paso a paso** para configurar una interfaz
> desde cero: [guia-configurar-interfaz.md](guia-configurar-interfaz.md).

---

## 5. Plantillas de solicitud y dependencias entre pasos

### 5.1 Placeholders disponibles

Las plantillas de URL y de cuerpo admiten variables que el motor resuelve en tiempo de
ejecución:

| Placeholder | Resuelve a |
|---|---|
| `{{startDate}}` / `{{endDate}}` | Fecha de inicio/fin de ventana, formato `yyyyMMdd` |
| `{{startDateTime}}` / `{{endDateTime}}` | Igual, con hora, formato `yyyyMMddHHmmss` (apis que la exigen así) |
| `{{page}}` / `{{pageSize}}` | Página actual y tamaño de página configurados |
| `{{collect:...}}` | Lista de valores extraídos de otro endpoint (sección 5.2) |
| `{{param:empleado}}` | Legajo aportado como parámetro de la corrida; no persiste para la siguiente |

Los errores de configuración, como un campo no mapeado, abortan la solicitud. Ante un origen sin valores, `collect` distingue formato RAW (error), directivas OData sin `@alta` (centinela sin coincidencias) y fallback `@alta` pendiente (puede omitir el paso dependiente en SIMULACIÓN).

### 5.2 Encadenamiento: `{{collect}}` con filtros

Permite que un paso construya su request a partir de los datos que otro endpoint ya ingirió
en staging:

```
{{collect:16:document}}                                        → todos los documents
{{collect:16:fileNumber|jobCategory=Chofer}}                   → solo los choferes
{{collect:16:document|categoria ~= fer; desde >= 20260101}}    → filtros combinados (Y)
```

- `endpointID:campo` — el campo se refiere por su **nombre legible** (el que se vio en la
  autodetección); se resuelve automáticamente a la columna de staging correspondiente.
- Filtros comparadores disponibles:

| Operador | Significado |
|---|---|
| `=` | igual |
| `!=` | distinto (incluye vacíos) |
| `~=` | contiene (búsqueda parcial) |
| `>` `>=` `<` `<=` | comparadores — sobre fechas `yyyyMMdd` funcionan correctamente |
| `in` | pertenece a lista: `campo in A,B,C` |

Varios filtros se combinan con **Y**. Los valores pasan siempre parametrizados (sin riesgo de
inyección); los comodines dentro de un valor `~=` se tratan como texto literal.

Funciona tanto en el cuerpo como en la URL (p. ej. `.../Employees({{collect:16:id}})/Data`),
y se resuelve contra el **lote actual** cuando el motor aporta ese contexto; una ingesta vacía no reutiliza staging anterior. Los consumidores legacy sin lote conservan el último lote con datos por endpoint. La consulta no añade un filtro independiente por tenant; revisar alcance y el fallback `@alta` antes de usarlo como dependencia.

La misma gramática de operadores se reutiliza, con el mismo significado, en el **filtro de
entrega** del paso de transformación (sección 6.2).

### 5.3 Dónde vive cada configuración

Principio funcional: la interfaz ordena los pasos y sus dependencias; las plantillas que las expresan pueden estar en el endpoint o en el override del paso.

- El endpoint guarda URL, método, paginación, ruta de datos, headers y cuerpo predeterminado. Sus placeholders pueden requerir datos de pasos anteriores.
- La interfaz, en su paso de entrada, permite una **plantilla de cuerpo que reemplaza
  totalmente** a la del endpoint cuando se llena. Así, la misma API de empleados puede servir
  a diez integraciones distintas con cuerpos distintos, sin toques cruzados.
- Con cuerpo vacío en el paso, se usa el del endpoint (comportamiento clásico).

---

## 6. Transformación y consolidación

La **definición de transformación** describe el JSON de salida deseado, campo por campo:

| Columna | Función |
|---|---|
| Origen | Endpoint (paso inbound) del que se toma el dato |
| Campo origen | Nombre del campo tal como quedó en staging |
| Destino | Nombre del campo en el JSON final |
| Ruta en destino | Anidación por puntos (`Campos.Hora1`); vacío = raíz |
| Clave consolidación | Si se marca en dos endpoints, sus filas se combinan por igualdad de nombre de campo |
| Es arreglo | Agrupa N filas del mismo origen en un array bajo la clave |

Reglas funcionales:

- **Con clave de consolidación**: los registros de distintos endpoints que comparten el valor
  del campo clave se fusionan en un solo JSON. Un origen 1:N (varias filas por clave, como
  fichadas por hora) se envuelve con "Es arreglo".
- **Sin clave de consolidación configurada:** `StagingToJson` falla. Las filas que no aportan la clave se excluyen del agrupamiento; si ninguna permite agrupar, también falla.
- La combinación entre endpoints se hace **por nombre de campo** (el mismo nombre en dos
  endpoints se entiende la misma entidad); si los orígenes usan nombres distintos, primero se
  unifican con un mapeo "capa" encima del crudo.
- La transformación no llama a ninguna API: trabaja solo con lo ya extraído en staging.

### 6.1 Unidad de entrega y sobre de información

Para el handler **StagingToJson**, la unidad de encolado se define con parámetros del endpoint destino. Estas opciones no se trasladan automáticamente a Reconcile, que encola por entidad y acción:

| Configuración | Resultado | Cuándo conviene |
|---|---|---|
| *(por defecto)* | Un payload por entidad consolidada | Destino API: cada registro es una petición propia |
| `PayloadPorLote` = `true` | **Un solo payload** con el array de todas las entidades de la ejecución | Destino archivo: un archivo por corrida con todas las novedades, en vez de un archivo por registro |
| `EnvelopeInformativo` = `true` (solo con entrega por lote) | El array se envuelve junto con una **cabecera de metadatos**: identificación del lote y de la interfaz, momento de generación y los contadores de la ejecución (recibidos, nuevos, modificados, sin cambios, entidades entregadas, descartadas por filtro) | Cuando el consumidor necesita conciliar el archivo contra lo que muestra el panel de monitoreo sin abrir el contenido |

Los contadores del sobre cuadran con los del rastro de la ejecución (sección 8.1), de modo que
un destinatario puede verificar por sí mismo que recibió todo lo que se envió. Sin el sobre, el
archivo es el array puro: el contrato de salida no cambia para quien no lo necesite.

### 6.2 Filtro de entrega del paso de transformación

Cuando la API de origen no ofrece la forma de traer solo lo que interesa, el paso de
transformación puede descartar entidades **antes** de entregarlas. Se configura con
condiciones sobre los campos ya consolidados:

```
GroupDescription ~= Chofer                     → solo los choferes
PunchTypeId in 1,4                             → solo esos tipos de fichada
OficinaID = 3; ShiftID != 12                   → dos condiciones combinadas (Y)
```

- Operadores disponibles: `=` igual, `!=` distinto, `~=` contiene (sin distinguir mayúsculas),
  `<` `<=` `>` `>=` comparación, e `in` lista de valores. Varias condiciones separadas por `;`
  se cumplen todas.
- Vacío = sin filtro: pasan todas las entidades consolidadas.
- El paso registra **cuántas entidades entraron, cuántas salieron y cuántas se descartaron**,
  y el conteo de descartadas queda también en el sobre de información del archivo.
- Una expresión mal escrita no pasa desapercibida: falla el paso con un mensaje claro y se ve
  en el monitoreo.
- Límite a tener presente: el filtro actúa **después de recibir**. Si la API de origen entrega
  sus datos por lotes consumidos (checkpoint propio), lo ya consumido no se puede recuperar con
  este filtro; sirve para acotar qué se entrega, no para reducir qué se consulta.

### 6.3 Salidas: API destino, archivo o base de datos

Cada payload consolidado entra a una **cola de envío ordenada (FIFO)** y se entrega contra el
paso de salida, con reintentos automáticos y estado visible por payload. Tres destinos
posibles, elegidos por la dirección del endpoint de destino:

- **API HTTP**: la dirección destino define el protocolo. Los errores transitorios reintentan
  según la política; al agotarse los intentos quedan en `ERROR`. El panel de cola es de solo lectura y no permite reencolarlos.
- **Archivo local** (dirección con esquema `file://` seguido de la ruta, por ejemplo
  `file://D:\salidas\json`): escribe un `.json` por payload, con nombre único ordenable por
  fecha y hora. La escritura es **atómica** —el archivo aparece ya completo—, de modo que un
  proceso que lea la carpeta nunca ve un archivo a medias. Si el directorio no existe, se crea.
  Los fallos de disco siguen la misma política de reintentos que un envío de red.
- **Base de datos SQL Server** (dirección con esquema `sqlserver://`): **alta o actualiza**
  (UPSERT) una fila por payload en la tabla destino, identificándola por las columnas marcadas
  como clave. El mapeo campo del JSON → columna de tabla, con su tipo, se configura desde la
  pantalla de endpoints. Antes de intentar entregar se valida la configuración (tabla y al
  menos una clave) y un error de setup se informa como fallo del paso, no como una cola de
  envíos fallidos.

Los archivos generados se **depuran automáticamente** según los días de retención configurados
(por defecto 30; 0 desactiva la depuración). La depuración solo toca los archivos generados por
la plataforma: deja intacto cualquier otro contenido del directorio.

---

### 6.4 Reconciliación: identidad, diferencias y acciones

El handler **Reconcile** consolida candidatos del origen (izquierda), los compara con la fotografía del destino (derecha) en el lote actual y decide la acción por entidad. Una interfaz puede contener varias reconciliaciones, seleccionadas por `ReconciliacionID` del paso.

| Configuración | Responsabilidad |
|---|---|
| `EsClaveConsolidacion` | Agrupar filas del origen |
| `CampoClave_Izquierda` / `CampoClave_Derecha` y normalización | Identificar la misma entidad entre sistemas |
| `Config_ReconciliacionCampos` | Lista explícita de atributos a comparar |
| `Config_ReconciliacionAcciones` | Encolar a un destino, omitir, no tocar o poner en cuarentena |
| `Config_TransformMappings` | Construir el payload, con datos, constantes y transformaciones |

| Código actual | Significado |
|---|---|
| C1 | Clave del origen ausente en una derecha con claves útiles |
| C2 | Coincidencia única sin diferencias; también cuando no hay campos comparados |
| C3 | Coincidencia única con diferencias en campos configurados |
| C4 | Clave derecha no vista en la izquierda: registro informativo **NO-TOCAR**, no baja automática |
| C5 | Clave de correlación vacía después de normalizar |
| C6 | Destino sin claves útiles: requiere acción explícita; sin ella y con candidatos, falla antes de encolar |
| C7 | Múltiples coincidencias derechas para una clave |

C8–C16 pertenecen al catálogo conceptual histórico, no a dieciséis ramas ejecutadas. Las filas sin clave de agrupamiento pueden quedar fuera antes de llegar a C5. C4 depende también del filtro de población; no prueba una baja de negocio. C6 no significa duplicado izquierdo ni prueba ausencia del empleado padre.

La comparación aplica la normalización explícita de cada par de `Config_ReconciliacionCampos` (por ejemplo, `digits`), elimina espacios extremos y compara texto distinguiendo mayúsculas; ausente, null y vacío equivalen a cadena vacía. No hereda las conversiones de los mappings del payload. C3 genera el **payload completo**, no solo las diferencias: deben revisarse constantes y política de nulos antes de ampliar comparaciones.

**Configuración de demo IF16 consultada el 12/11/2026:** empleado correlaciona `personIdExternal` con `fileNumber` (legajo), pero compara únicamente `nationalId` con `document`. Nombre y apellido se extraen y pueden formar parte del payload; **todavía no disparan C3 por sí solos**. Incorporarlos es un pendiente, no un cambio realizado por esta actualización documental. La demo selecciona manualmente un legajo; el descubrimiento automático general sigue pendiente de definición y validación.

### 6.5 Catálogos y equivalencias

Los catálogos persistentes se identifican por endpoint, tenant y clave; distinguen procedencia AUTO/MANUAL y vigencia. Una fila MANUAL retirada se repone al guardarla, aunque no cambie su contenido. La captura AUTO protege los ajustes manuales y solo retira ausentes tras completar el conjunto; se rechazan identidades vacías/duplicadas y paginaciones inconsistentes.

`xlate:dominio:campo` traduce mediante equivalencias vigentes del tenant. LEGACY sin exigencia estricta conserva el valor crudo y advierte si falta equivalencia. F3 añade políticas opt-in por mapping en `/transforms`: **Exigir equivalencia** bloquea códigos informados sin traducción y **Tratamiento de vacío** decide ante ausencia sin equivalencia explícita.

| Política | Comportamiento para vacío |
|---|---|
| LEGACY (default) | Conserva las transformaciones anteriores. |
| OMITIR | Elimina la propiedad del JSON. |
| NULL | Emite null. |
| BLOQUEAR | Excluye la entidad y registra el motivo. |

Primero se busca la equivalencia explícita, incluida la clave vacía. Un código informado desconocido no utiliza esa clave. Ninguna política elude campos obligatorios; cero y false son datos. Reconcile y StagingToJson excluyen solo las entidades inválidas y mantienen las válidas, también en arrays por lote. Las incidencias muestran campo, dominio y motivo, sin payload completo; los guardianes de arreglos se conservan. Los mappings anteriores mantienen `ExigirEquivalencia=false` y LEGACY, sin cambios globales en `map:` ni `xlate:`.

La migración F3 del empleado retira las cuatro constantes de alta/modificación y configura:

- Nacionalidad: `ep47.nationality` → `xlate:nationality:idNationality`; ARG → 1. Vacío o desconocido bloquea, sin Argentina por defecto.
- País de nacimiento: `ep46.countryOfBirth` → `xlate:country:idCountryOfBirth`; ARG → 3 y equivalencia explícita vacío → 1, SIN DATOS verificado. Desconocido bloquea.

Nacionalidad es obligatoria en alta según evidencia local. En modificación, BLOQUEAR es un resguardo ante ausencia de evidencia contractual: no se supone que el proveedor admita null u omisión. No se modifican familiares, documentos, estado civil ni campos comparados; **C2 no genera payload por cambiar un mapping**.

Las interfaces de catálogo a demanda para ocho maestros y su ensayo de 4.252 filas pertenecen al bloque anterior. El ensayo inicial F3 capturó exclusivamente 203 nacionalidades en nueve páginas sobre una copia consistente, con contexto SIMULACIÓN; verificó Argentina = 1 y ausencia de SIN DATOS. La migración fue repetida sin cambios adicionales. Posteriormente se aplicó F3 a la base aislada original con una captura auditada propia desde Visma: lote local 785, 203 nacionalidades y nueve GET, sin importar filas ni procedencia del ensayo y sin envíos de empleados. Las 18 interfaces permanecieron inactivas. Referencia disponible, equivalencia semántica y payload simulado son controles distintos. Véanse el [registro de aplicación al aislado](documentacion-tecnica.md#384-aplicación-f3-al-entorno-aislado--17112026) y la [guía de Catálogos](guia-uso-catalogos.md).

### 6.6 Variables de contexto y separación de IDs

El editor **Variables de contexto** de `/transforms` configura por interfaz nombre único, endpoint/campos activos de snapshot, parámetro de correlación, tipo INTEGER/STRING, activación y fallback HTTP opcional. Solo admite igualdad parametrizada y rutas escalares/de propiedades; no SQL, scripts, colecciones ni referencias entre variables. Se valida al guardar y al ejecutar. Guardar variables no guarda mappings y viceversa; el clonado copia ambos, conserva endpoints y deja la interfaz inactiva. Un fallo de copia no se informa como clonado completo.

`{{var:nombre}}` se utiliza en valores JSON de Reconcile y rutas/body templates inbound. `{{idPerson}}` y `{{idEmployee}}` siguen como alias sujetos a configuración, sin endpoints ocultos. El token JSON completo conserva el tipo; embebido es texto escapado. Los valores de URL se codifican sin permitir cambiar host/esquema.

Solo se utiliza el snapshot del lote e interfaz actuales, filtrado por endpoint, tenant exacto y correlación; tenant vacío no es comodín. Ausencia deja pendiente; ambigüedad o tipo inválido impiden usar el identificador. No se buscan IDs en catálogos ni en otros lotes.

El fallback acepta únicamente éxito HTTP confirmado y persistido en la corrida actual, con tenant acreditado por los headers efectivos. Excluye simulaciones, errores, archivos/BD y payloads heredados. El contexto se pierde al reiniciar: hace falta una nueva consulta, no respuestas históricas sin procedencia.

IF_LEGAJO conserva la lectura inicial de Visma (ep16) para clasificar al empleado y resolver `idPersonInicial` al construir su modificación. Después de las salidas de alta/modificación, el **paso 9** consulta un snapshot separado (ep53): de allí toman **idPerson** e **idEmployee** los subrecursos. Son tres variables sin fallback en esta configuración, con igualdad local `fileNumber` ↔ parámetro `empleado`. La consulta de Visma sigue siendo del tenant completo, paginada; no se agregó un filtro HTTP por legajo. La interfaz tiene **24 pasos**; el orden explícito reemplaza la necesidad de una lógica especial post-alta en el Engine.

Se omite la operación que requiere un ID pendiente, sin revertir el alta; las independientes pueden continuar. Se mantienen las guardas por reconciliación, sin replanificación general por entidad ni espera/reintentos nuevos. En SIMULACIÓN no se crea al empleado, por lo que la lectura posterior puede seguir sin IDs y los hijos quedar OMITIDOS. Tampoco se crean familiares/domicilio ausentes en SSFF. La configuración pasó 20 comprobaciones locales en copia, no una UAT: [detalle técnico](documentacion-tecnica.md#385-adaptación-if16-con-snapshot-posterior) y [recorrido actualizado](if-legajo-paso-a-paso.md).

## 7. Multitenencia

- El **catálogo de tenants** (empresa/tenant) centraliza nombre, dominio, activación y salud.
- Cada tenant puede tener **autenticaciones propias** con parámetros propios (p. ej. el
  identificador de empresa en Visma) y **endpoints propios** (direcciones específicas por
  empresa).
- Un paso **Sincronizar tenants** puede actualizar el catálogo automáticamente desde el
  sistema origen.
- El **dashboard y los filtros** muestran la salud por tenant (con/extracción/en riesgo/sin
  actividad) y permiten operar por tenant desde cualquier pantalla.
- Un paso inbound puede **forzar el tenant** con el que debe ejecutarse, o heredar el de la
  ejecución.

---

El alcance de aislamiento es parcial: la derecha de Reconcile se acota por tenant cuando el paso lo informa; `collect` usa el lote actual cuando se aporta, sin filtro adicional de tenant. En REAL, la cola se drena por endpoint e incluye pendientes de otros lotes/interfaces; SIMULACIÓN solo procesa el lote actual. No compartir destinos entre poblaciones sin evaluar estas condiciones.

## 8. Monitoreo y operación

| Pantalla | Para qué |
|---|---|
| **Dashboard** | Visión global: estado de interfaces, actividad reciente, tenants en riesgo |
| **Interfaz /Detalle** | Configuración del pipeline: orden, activación, overrides de tenant/incremental/cuerpo por paso, filtro de entrega y disparo manual |
| **Endpoints / Autenticaciones / Mapeos / Campos de transformación** | Las cuatro pantallas de configuración (solo en modo Desarrollo), incluyendo la definición de destinos de salida |
| **Monitoreo / Cola** | Ejecuciones y trazas de entrega; `/cola` es de solo lectura, sin reencolado ni cancelación |
| **Bitácora / Detalle** | Historial con filtros; el detalle es el **rastro de la ejecución** paso a paso (sección 8.1) |
| **Estadísticas** | Tendencias de volúmenes y tiempos |
| **Mantenimiento** | Barrido del histórico con **vista previa** de lo que se eliminará y confirmación explícita por ser irreversible; permite purga total (retención `0`) para limpiar el entorno tras pruebas (sección 8.2) |

### 8.1 El rastro de una ejecución

La pantalla de detalle de un lote muestra **una sola vista**, sin solapas: una fila por paso de
la interfaz, en el orden real de ejecución, con el balance de registros de cada uno.

```
GeoVictoria Punchs ListPending (68)  →  Transform (24)  →  Salida_JSON (1 archivo)
```

| Columna del paso | Qué responde |
|---|---|
| Entrada → Salida | cuántos registros procesó el paso y cuántos entregó |
| Descart. | cuántos dejó el paso en el camino (típicamente, el filtro de la transformación) |
| Unidades | páginas traídas, payloads producidos, archivos enviados |
| Duración / Estado | tiempo del paso y su resultado, con el error visible si falló |

Cada renglón **se expande** y muestra el detalle de ese paso, de modo que la información de un
paso no se repite en otra vista:

- **Paso de entrada**: el detalle de cada llamada HTTP realizada (página, respuesta, cuántos
  registros trajo, cuántos eran nuevos/cambiados/sin cambios, errores) y, debajo, las **filas de
  datos** que quedaron en staging para ese endpoint.
- **Paso de transformación**: el o los **payloads generados**, con posibilidad de descargarlos
  como `.json` para inspección o para entregarlos manualmente.
- **Paso de salida**: el **estado de entrega** de cada payload —enviado, en reintento o carta
  muerta—, con los intentos, la respuesta del destino (en archivos, la ruta exacta escrita), la
  fecha y el error si lo hubo.

En la cabecera, los indicadores resumen **el lote completo** (recibidas de origen, en staging,
entregadas por la transformación, enviadas al destino), no solo la ingesta.

**Exportación**: desde el renglón de un paso de entrada, las filas de staging de ese endpoint se
descargan como **CSV**; desde el renglón de transformación, cada payload se descarga como
**JSON**. Ambas acciones están disponibles en modo Desarrollo.

### 8.2 Mantenimiento: barrido de histórico

La pantalla **Mantenimiento** (solo en modo Desarrollo) borra la información de ejecuciones
pasadas para que la base no crezca sin límite. Es **destructiva e irreversible**, por eso exige
dos pasos: **vista previa** y **confirmación**.

- **Vista previa**: se ingresa la retención en días y se obtiene, sin modificar nada, la fecha de
  corte y cuántos lotes y registros de cada tabla (staging, pasos, paginación, salidas enviadas)
  se eliminarían.
- **Purga**: al confirmar, borra los lotes vencidos y sus detalles, y **compacta** la base
  (`VACUUM`) para recuperar espacio. Como compactar reescribe el archivo completo, conviene
  hacerlo con el **motor detenido** o en un horario de baja carga.
- **Purga total (retención `0`)**: borra **todo** el histórico de una sola vez. Es el atajo para
  **limpiar el entorno después de una tanda de pruebas**, dejando intacta la configuración.

Qué **nunca** se elimina: la configuración (interfaces, endpoints, mapeos, autenticaciones), los
**identificadores de avance (checkpoint)** con los que cada interfaz sabe hasta dónde fue, y el
estado de registro de deduplicación. Por eso barrer el staging **no hace que las interfaces
vuelvan a traer** lo ya procesado. Las salidas pendientes o en reintento tampoco se borran; solo
las ya enviadas.

Además del barrido manual, existe una **retención automática opcional** (sección 12) que purga
el histórico por antigüedad en segundo plano; viene **desactivada** y, a diferencia de la manual,
solo elimina sin compactar.

---

## 9. Modos de ejecución y seguridad

### 9.1 Modo Web Desarrollo vs Cliente

| Aspecto | Desarrollo | Cliente |
|---|---|---|
| Configuración | Edición completa | **Solo lectura** (se ocultan las pantallas de edición) |
| Datos del monitoreo | Staging, payloads y descargas CSV/JSON disponibles | Staging y payloads restringidos; las trazas de entrega siguen visibles y pueden incluir PII |
| Base de datos | Depende de `CifradoEnReposo` | Depende del mismo flag, independiente del modo Web; configurar `true` en cliente |
| Clave de cifrado | Con cifrado: `key.dat` protegido con DPAPI LocalMachine | Mismo mecanismo; no se inyecta la clave SQLCipher por variable de entorno |
| Credenciales | Edición en configuración | Los providers usan los valores de la base; la provisión cifrada los inyecta allí. No hay resolución genérica de credenciales API desde variables de entorno |

### 9.2 Protección de datos

- Con `CifradoEnReposo=true`, la base queda cifrada y el bootstrap comprueba proveedor y cifrado efectivo.
- El modo Cliente limita consultas de staging y payloads; **respuestas y errores del destino pueden contener datos personales**. Los logs externos a la base y los archivos exportados requieren protección propia.
- No hay autenticación de usuarios propia en el arranque Web actual. Restringir acceso mediante infraestructura y permisos; el modo Cliente no reemplaza autorización.
- El transporte a archivos no agrega automáticamente cabeceras de autenticación al JSON. El contenido depende de los mappings y constantes: revisar que no incluya secretos ni datos personales innecesarios.

---

### 9.3 Ejecución real y simulación

Es una dimensión independiente del modo Web y del cifrado. `dryRun=true` marca el lote como **SIMULACIÓN**; los lotes sin esa marca se muestran como **REAL**, lo cual no prueba que hayan enviado datos.

La simulación realiza consultas inbound y persiste staging, logs y resultados. Desde F2.5, el dispatcher marca como `SIMULADO` únicamente los pendientes del endpoint **del lote actual**, sin entregar HTTP, archivos ni SQL Server ni consumir cola de otros lotes. En REAL, el drenaje por endpoint sí puede incluir pendientes anteriores; revisar la cola antes de autorizar una entrega.

No es una transacción de solo lectura: puede modificar estado incremental y checkpoint; además, el log de simulación puede contener el JSON completo. Una dependencia de un ID que solo existiría tras un alta real puede dejar pasos `OMITIDO`. Los efectos propios de consultar APIs inbound dependen del proveedor.

F3 distingue esa ausencia esperada en SIMULACIÓN de configuración inválida, ambigüedad o tipo incorrecto. En REAL un ID pendiente deja la corrida con incidencias y motivo visible; no revierte una alta ya confirmada. Los bloqueos de equivalencias se contabilizan también en simulación. Las pruebas técnicas y capturas de maestros no equivalen a UAT ni acreditan aceptación de payloads de empleado no enviados. Las corridas REAL posteriores corresponden al usuario.

## 10. Encriptación y protección de datos

### 10.1 Qué se protege y por qué

En el servidor del cliente, IntegraRH guarda toda su información en un único archivo de base
de datos local. Ese archivo contiene tres tipos de datos sensibles:

- **Credenciales** de acceso a los sistemas externos: contraseñas, API keys, secretos OAuth,
  passphrases de certificados y tokens activos.
- **Datos personales de empleados** extraídos de las APIs origin (nombres, documentos,
  correos, fichadas, datos de haberes) mientras residen en staging.
- **Payloads de salida** con esos mismos datos, en la cola de entrega.

Sin protección, cualquiera que accediera al archivo —o lo copiara— podría leer todo con una
herramienta genérica. Dado que el sistema trata datos personales, el cifrado en reposo es el
**habilitador técnico** necesario para el cumplimiento de las normas de protección de datos
personales; el cumplimiento legal en sí depende del encuadre regulatorio de cada cliente.

### 10.2 Cómo protege el sistema (tres capas)

| Capa | Qué hace | Efecto funcional |
|---|---|---|
| **Cifrado de toda la base** | El archivo completo se cifra con una clave (passphrase) al momento de guardarse | Sin la clave, una herramienta SQLite estándar no puede leer el `.db`; una herramienta compatible con SQLCipher y con acceso a la clave sí podría hacerlo |
| **Clave atada a la máquina** | La clave se genera **en la máquina del cliente, en el primer arranque**, y queda protegida por el propio sistema operativo; nunca se escribe en texto plano en configuración ni en logs | Copiar la base (aun junto con su archivo de clave) a **otra máquina** la vuelve ilegible: la clave solo funciona donde se generó |
| **Provisión segura de credenciales** | La base que el proveedor **entrega** al cliente no contiene credenciales; estas viajan aparte, en un archivo cifrado con su propia contraseña, transmitida por un canal separado | Las credenciales reales nunca circulan dentro del paquete de entrega; se inyectan en la base cifrada durante el primer arranque y el archivo de provisionamiento **se elimina lógicamente** |

Con cifrado habilitado, una base plana preparada y sin `key.dat` se cifra en el primer arranque. Si ya existe `key.dat`, restaurar una base plana produce error. El flag de cifrado —no el nombre del entorno ni el modo Web— determina si se ejecutan estos controles.

### 10.3 Alcance de la protección: qué cubre y qué no

**Cubre:**

- Base robada o copiada a otro equipo → ilegible.
- Inspección directa del archivo en disco → sin la clave, no hay nada legible.
- Credenciales durante el transporte de la entrega → no viajan en la base.
- Datos personales en reposo (staging, colas, bitácora) → cifrados junto con todo el archivo.

**No cubre (modelo de riesgo aceptado y documentado):**

- El acceso local autorizado a los archivos de clave: DPAPI **LocalMachine** no aísla por usuario. Las ACL son necesarias; un administrador del equipo puede acceder a lo que accede el servicio.
- **Datos en uso**: mientras el servicio procesa, los datos existen descifrados en memoria;
  el cifrado protege "en reposo", no "en uso".
- El **canal de transporte** del archivo de provisionamiento: su seguridad es decisión
  operativa del proveedor, no una función del producto.

### 10.4 Consecuencias para la operación

- Obtener un respaldo **consistente** con Engine y Web detenidos y conexiones cerradas, o mediante un procedimiento de backup SQLite validado. No copiar `.db` y WAL durante escrituras como si fuera una instantánea atómica.
- Conservar base cifrada y `key.dat`, con ACL y prueba de restauración. `key.dat` se busca en el directorio del binario de cada proceso: ambos deben usar la misma clave si comparten base.
- Base + `key.dat` no proporcionan recuperación portable a otro equipo con el almacén DPAPI actual. La pérdida de la clave no se resuelve reprovisionando credenciales; una instalación nueva no recupera los datos cifrados anteriores.
- El `.plain.bak` del primer cifrado es una copia **sin cifrar**, anterior a la inyección de ese arranque; puede contener PII o secretos previos. Tratarlo como sensible. El borrado lógico no garantiza destrucción física.

> Fundamento de diseño ampliado: `docs/seguridad-cifrado.md`.

---

## 11. Distribución e implementación en el cliente

### 11.1 Modelo de distribución

IntegraRH puede publicarse como **paquete self-contained** con su runtime. Sigue requiriendo Windows compatible, recursos nativos, permisos, conectividad y acceso a las APIs configuradas:

```
┌──────────────────────────────┐
│  Paquete de instalación      │
│  · IntegraRH.Engine.exe       │  ← conservar todos los recursos de publicación
│  · integrarh.db              │  ← configuración preparada, sin PII de demo
│  · configuración y nativos   │  ← SQLCipher y dependencias del paquete
│  · IntegraRH.Web (opcional)  │  ← panel de administración/monitoreo
└──────────────────────────────┘
```

El Engine se instala como **servicio de Windows** de arranque automático: el servidor se
reinicia, el servicio vuelve solo y retoma la programación de interfaces sin intervención.

### 11.2 Roles: proveedor y cliente

La implementación es un proceso de **dos actores**, y hay decisiones de seguridad que solo
pueden ocurrir en el lado del cliente (la clave de cifrado se genera allí; no puede
entregarse preparada):

**Fase del proveedor (preparación):**

1. Diseñar y probar la integración completa (endpoints, interfaces, mapeos) en su entorno de
   desarrollo — **sin cargar credenciales reales** en la base de entrega.
2. Generar el paquete compilado y la base con la configuración.
3. Preparar aparte el **archivo de provisionamiento** con las credenciales reales, cifrado
   con una contraseña que se transmite por un **canal separado** al del paquete.

**Fase del cliente (instalación, en su servidor):**

1. Copiar el paquete a una carpeta local y ubicar el archivo de provisionamiento en una
   **ubicación temporaria**.
2. **Primer arranque**: el sistema genera su clave atada a la máquina, **cifra la base**,
   inyecta las credenciales y **borra** el archivo de provisionamiento. Desde este momento
   la base queda vinculada a esa clave y a su protección local.
3. Verificaciones de aceptación (sección 11.3).
4. Instalación como servicio de Windows de arranque automático.

### 11.3 Verificaciones de aceptación

Pruebas de aceptación a ejecutar en el entorno autorizado; no constituyen por sí solas una certificación de seguridad:

| Prueba | Resultado esperado |
|---|---|
| Intentar leer la base con una herramienta de base de datos genérica | **Falla**: el archivo es ilegible (cifrado activo) |
| Copiar base + clave a otra máquina e intentar abrirlas | **Falla**: la clave no funciona fuera de la máquina original |
| Ejecutar una interfaz y verla en el panel | Engine y Web operan sobre la misma base; ambos leen y escriben. Validar concurrencia y ausencia de errores durante el ensayo |

### 11.4 Cambios de configuración posteriores

Dos caminos previstos, según el tipo de cambio:

- **Cambios de lógica del motor** (mejoras del producto): se recompila el ejecutable en el
  proveedor y se reemplaza en el cliente. La base y la clave no se tocan.
- **Cambios de configuración** (nuevos endpoints, interfaces, mapeos): se preparan en el
  entorno de desarrollo del proveedor y se entrega un paquete actualizado; las credenciales
  nuevas viajan en un archivo de provisionamiento nuevo. En clientes con la Web instalada y
  en modo Desarrollo, también pueden ajustarse directamente desde el panel.

### 11.5 Documentación operativa relacionada

Este documento describe el **modelo funcional** de la implementación. El procedimiento
paso a paso, con los comandos exactos y la lista de verificación completa, está en:

- `docs/instructivo-implementacion-cliente.md` (o su versión .docx, para entregar al
  instalador)
- `docs/guia-configurar-interfaz.md` (receta paso a paso para configurar una interfaz nueva)
- `docs/seguridad-cifrado.md` (fundamento de diseño del cifrado)

---

## 12. Procesos automáticos de fondo

El motor ejecuta permanentemente varios procesos coordinados:

| Proceso | Frecuencia | Función |
|---|---|---|
| Programador maestro | Configurable; 30 s por defecto | Detecta interfaces vencidas por su periodicidad, las reserva a nombre del motor y dispara sus pipelines (varias en paralelo si el tope configurado lo permite); las activadas corren incluso en modo producción |
| Refresco de tokens | Por defecto cada 5 min; intervalo no positivo desactiva el worker | Renueva las autenticaciones OAuth que entren en la ventana de vencimiento (por defecto 15 minutos antes) |
| Retención de salida | Cada 6 horas | Borra archivos .json más antiguos que la retención configurada, solo en los directorios de salida declarados |
| Retención de histórico en BD | Cada 6 horas (opcional) | Purga los lotes de ejecución y sus datos de staging/bitácora más antiguos que la retención configurada. Desactivada por defecto (retención `0`); solo elimina, no compacta la base. Nunca toca la configuración, los identificadores de avance (checkpoint) ni el estado de registro. La compactación se hace con la barrida manual desde Mantenimiento |
| Ejecución de pipelines | Bajo demanda | Disparo manual sujeto a activación, claim y ventana. La UI bloquea el disparo durante una corrida; no hay una cola durable de múltiples solicitudes manuales |

---

## 13. Glosario

| Término | Definición |
|---|---|
| **Endpoint** | Definición genérica y reutilizable de una llamada HTTP |
| **Interfaz** | Integración completa: periodicidad + pasos ordenados |
| **Paso** | Unidad de ejecución del pipeline (entrada, transformación, salida, sincronización, refresco) |
| **Staging** | Tabla genérica donde caen los datos extraídos, antes de consolidar |
| **Lote** | Una ejecución completa de interfaz, con sus pasos, staging, payloads y bitácora |
| **Clave de negocio incremental** | Campo(s) marcados `EsClaveNegocio` que identifican un registro del origen en el tiempo |
| **Clave de reconciliación** | Identidad entre origen y destino, distinta de los campos comparados |
| **Payload** | Documento JSON consolidado, listo para entregar |
| **Unidad de entrega** | En StagingToJson, define entidad o lote completo mediante parámetros del destino; no se extiende automáticamente a Reconcile |
| **Sobre de información** | Cabecera de metadatos que acompaña al array de entidades entregadas por lote, con los contadores de la ejecución para conciliación |
| **Filtro de entrega** | Condiciones configurables del paso de transformación que descartan entidades antes de enviar |
| **Cola de salida** | Lista FIFO de payloads con estado, reintentos y carta muerta |
| **Carta muerta** | Payload cuyo envío agotó los reintentos; espera decisión del operador |
| **Destino de salida** | Endpoint que declara dónde entregar: una API, un directorio de archivos o una tabla de base de datos |
| **Rastro de ejecución** | Vista del lote que muestra cada paso en orden real de ejecución con su balance de registros (entrada, salida, descartados) y su detalle expandible |
| **Placeholder** | Variable `{{...}}` que el motor resuelve al armar la solicitud |
| **Tenant** | Empresa/cliente dentro de un sistema origen multi-empresa |
| **SQLCipher** | Cifrado transparente de la base SQLite en reposo |
| **Archivo de clave** | Archivo (`key.dat`) que guarda la clave de cifrado protegida por el sistema operativo; solo válido en la máquina donde se generó |
| **Provisionamiento** | Entrega e inyección segura de credenciales en el primer arranque; el archivo viaja cifrado y se elimina lógicamente al consumirse |
| **Bitácora** | Registro histórico de ejecuciones, pasos y páginas HTTP |
