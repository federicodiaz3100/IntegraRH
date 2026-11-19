# IntegraRH — Guía de uso de Catálogos y equivalencias

**Integra·RH — Integration Manager · Un producto de BlatoRH**

**Versión:** 1.3 · **Fecha:** 17/11/2026 · **Alcance:** F3, variables de contexto, políticas de ausencia y equivalencias; conserva la operación F2.5.

**Destinatarios:** operadores de integración, consultores funcionales y responsables de configuración. Las tareas que requieren asistencia técnica están identificadas expresamente.

Esta guía explica cómo consultar los catálogos, mantener traducciones de códigos y comprobar sus resultados. Describe F3, aplicado al entorno aislado el 17/11/2026 después del ensayo local. Se desplegó el candidato `9c7c918` y se migró la base con una captura propia de nacionalidades: lote local 785, 203 identidades, nueve GET, contexto SIMULACIÓN y cero envíos de empleados. Las 18 interfaces quedaron inactivas y Web/Engine detenidos. Después, el usuario ejecutó `10000002` en SIMULACIÓN (lote 786, configuración de 23 pasos); la prueba REAL integral sigue pendiente. Se adaptó IF16 a 24 pasos con snapshot posterior, sin nuevas corridas ni cambios de catálogos/equivalencias durante ese ajuste. Se preservaron su activación y agenda; la inactividad mencionada corresponde al cierre anterior. El despliegue no acredita UAT; respaldos y verificaciones del despliegue en [manual técnico §3.8.4](documentacion-tecnica.md#384-aplicación-f3-al-entorno-aislado--17112026). El lote 784 de IF_LEGAJO es evidencia histórica F2.5 en SIMULACIÓN, no validación F3. Los identificadores de tenant, endpoint y lote citados corresponden al entorno aislado de demostración; no deben copiarse a otra instalación sin verificarlos.

## 1. Para qué sirve este componente

Distintos sistemas pueden representar el mismo concepto con códigos diferentes. Por ejemplo, un estado civil puede llegar desde SuccessFactors como `10819`, mientras el destino utiliza `8`. Copiar el código de origen sin traducirlo puede producir un rechazo o un dato de negocio incorrecto, incluso si la API devuelve HTTP 200.

Catálogos separa dos responsabilidades:

- **Catálogo de referencia:** guarda los códigos y descripciones que existen en un sistema para un tenant. Responde: «¿Qué valores están disponibles en el destino?».
- **Crosswalk o equivalencias:** relaciona cada código de origen con el valor que corresponde enviar al destino. Responde: «¿Cuál de esos valores representa este dato del origen?».

La transformación `xlate:` conecta la equivalencia con el JSON de salida. El recorrido es:

**Dato de origen → equivalencia del tenant → código de destino → payload → SIMULACIÓN o entrega REAL.**

Guardar una fila de catálogo o una equivalencia modifica la configuración/datos locales de IntegraRH. **No crea ni modifica por sí mismo un empleado o un código maestro en el sistema destino.**

### 1.1. Ejemplo breve

Para el tenant `3710`:

| Elemento | Ejemplo |
|---|---|
| Dato recibido | `maritalStatus = 10819` |
| Catálogo de destino | Estado civil: código `8`, descripción `SOLTERO/A` |
| Equivalencia | `10819` → `8` |
| Transformación configurada | `xlate:maritalStatus:idMaritalStatus` |
| Propiedad generada | `"idMaritalStatus": 8` |

La existencia de `8` en el catálogo confirma que el código está disponible. La correspondencia semántica entre `10819` y `8` debe validarse con información de ambos sistemas. La aplicación no deduce esa relación a partir de las descripciones.

### 1.2. Qué no hace

- No descubre automáticamente el significado de un código nuevo del origen.
- No crea todas las equivalencias por el solo hecho de capturar un catálogo.
- No sustituye la configuración de endpoints, field mappings, transform mappings o pasos de interfaz.
- No corrige retroactivamente payloads ya generados ni datos ya enviados.
- No garantiza que el destino aceptará un payload que pasó una simulación.
- No convierte empleados o documentos transaccionales en catálogos: sus snapshots siguen siendo datos por lote.

## 2. Conceptos que conviene distinguir

| Concepto | Significado operativo |
|---|---|
| Tenant destino | Código de la conexión/organización de destino. Ejemplo: `3710`. No es el identificador interno de la fila de Tenants. |
| Endpoint de catálogo | Configuración que identifica un conjunto de referencia, por ejemplo estados civiles o países. |
| Clave de negocio | Identidad de una fila del catálogo. En los catálogos de la demo es el campo `id`. No es la descripción. |
| Dominio de traducción | Agrupación funcional de equivalencias, como `maritalStatus` o `documentType`. |
| Campo lógico | Nombre utilizado dentro del dominio para resolver una traducción, como `idType` o `idCountry`. |
| Código origen | Valor crudo que llega desde el sistema de origen: `10819`, `DNI`, `cuil`, etc. |
| Valor destino | Código traducido. Debe coincidir con la clave de una fila vigente del catálogo elegido. |
| Provenance / Origen | Procedencia de la fila: `AUTO` o `MANUAL`. No indica su vigencia. |
| Vigente | Indica si la fila está activa para su uso. Una fila en baja se conserva para consulta. |
| Payload | JSON preparado para una entrega. Que exista no significa que haya sido enviado. |

**Ámbitos independientes:** el catálogo se identifica por endpoint + tenant + clave; la equivalencia, por tenant + dominio + campo lógico + código origen. Un dominio puede utilizar varios catálogos: `documentType` consulta tipos de documento para `idType` y países para `idCountry`.

El token no contiene el tenant. El motor toma el tenant del paso de transformación; por eso también debe ser coherente con el tenant de los pasos outbound. Seleccionar un tenant en la pantalla no reconfigura esos pasos.

## 3. Acceso y preparación

### 3.1. Entrar a la pantalla

1. Abra la Web del entorno que corresponda y confirme que no está trabajando sobre otra base.
2. En **Modo Desarrollo**, vaya a **Configuración → Catálogos**. La ruta es `/catalogos`.
3. Verifique el encabezado **Catálogos y equivalencias**.
4. Seleccione explícitamente el **Tenant destino**. La página puede elegir inicialmente el primero disponible; no asuma que es el correcto.
5. Elija el **Dominio de traducción** que desea consultar.

En **Modo Cliente**, la opción de configuración no se muestra y el acceso directo redirige al Dashboard. Si necesita operar, solicite al responsable el acceso al entorno/modo adecuado; no cambie la exposición de la aplicación para resolverlo.

### 3.2. Requisitos según la tarea

| Tarea | Requisitos |
|---|---|
| Consultar catálogo o equivalencias | Web disponible y base configurada. No necesita arrancar el Engine para leer datos existentes. |
| Editar equivalencias | Dominio existente, catálogo destino disponible y valor vigente en el tenant seleccionado. |
| Cargar catálogo manual | Endpoint clasificado como catálogo, field mappings activos y al menos un campo clave de negocio. |
| Actualizar desde API | Endpoint con API, autenticación y paginación correctas; interfaz de captura y Engine disponibles. |
| Probar una integración | Engine activo, interfaz activa, parámetros completos y pasos outbound del tenant seleccionado. |

Web y Engine deben utilizar la misma base. Arrancar el Engine habilita el procesamiento de las interfaces activas cuya agenda corresponda; coordine la ventana de prueba. El botón de SIMULACIÓN protege esa solicitud, no las demás corridas programadas.

### 3.3. Las tres pestañas

| Pestaña | Uso |
|---|---|
| **Crosswalk (equivalencias)** | Consultar, crear, modificar, dar de baja y reponer traducciones. |
| **Catálogo de referencia** | Consultar códigos, cargar/editar filas manuales y realizar limpieza explícita. |
| **Probar en SIMULACIÓN** | Solicitar una corrida sin entregas outbound e inspeccionar sus payloads. |

El dominio filtra las equivalencias. **No limita la simulación a un solo campo** ni selecciona automáticamente el endpoint de la pestaña Catálogo de referencia: en esa pestaña se elige el endpoint por separado.

## 4. Recorrido recomendado para el uso cotidiano

1. **Confirmar el tenant.** Toda la operación debe referirse al destino esperado.
2. **Consultar el catálogo.** Identificar el código y la descripción correctos, además de su vigencia.
3. **Consultar el crosswalk.** Comprobar si la relación ya existe; no agregarla nuevamente por rutina.
4. **Cambiar solo lo necesario.** Si todo está correcto, no hace falta guardar: guardar una modificación desde esta pantalla la convierte en MANUAL.
5. **Guardar antes de cambiar de contexto.** Revisar el mensaje de éxito.
6. **Comprobar el uso en Transforms.** La equivalencia no se utiliza si el mapping no contiene el token correspondiente.
7. **Probar con un legajo representativo.** Revisar el lote nuevo, sus pasos y el contenido real del payload.
8. **Registrar evidencia.** Anotar tenant, interfaz, legajo, lote, payload y códigos obtenidos.
9. **Decidir la corrida REAL.** La realiza el operador autorizado desde el circuito habitual, después de revisar la evidencia.

Una modificación puede afectar a varias interfaces que reutilicen el mismo tenant/dominio/campo. Acuerde el cambio con sus responsables y evite editar mientras se ejecutan los flujos consumidores.

## 5. Consultar y mantener equivalencias

### 5.1. Interpretar la cuadrícula

| Columna o control | Qué revisar |
|---|---|
| **Campo lógico** | Debe coincidir con el último segmento del token `xlate:`. |
| **Código origen** | Debe corresponder al valor crudo del origen; no al texto que se quiere enviar. |
| **Valor destino** | Código seleccionado de la referencia, no su descripción. |
| **Catálogo destino** | Endpoint cuya clave de negocio valida el valor de destino. |
| **Provenance** | `AUTO` si proviene de seed/captura/confirmación automática; `MANUAL` si se guardó como ajuste manual. |
| **Vigente** | `Sí` o `Baja`. Las filas dadas de baja siguen visibles, atenuadas. |
| **Auditoría** | Identificador de modificación y fechas de creación/modificación. |
| Iconos de acción | Quitar una fila nueva sin guardar, dar de baja una persistida o reponerla. |

El botón **Guardar (N)** informa cuántas filas están marcadas como modificadas. No existe autoguardado de las celdas de equivalencias.

### 5.2. Crear una equivalencia

1. Seleccione tenant y dominio.
2. Pulse **Agregar equivalencia**.
3. Complete **Campo lógico**, por ejemplo `idMaritalStatus`.
4. Complete **Código origen** con el código cuya semántica ya verificó.
5. Seleccione primero **Catálogo destino**, por ejemplo el endpoint de estados civiles.
6. Elija **Valor destino** entre las claves vigentes ofrecidas.
7. Pulse **Guardar (N)**.
8. Compruebe el mensaje de equivalencias guardadas como MANUAL y la nueva auditoría.
9. Revise el mapping que la utilizará y haga una simulación.

En un catálogo con API se ofrece un selector de códigos. En uno marcado **Sin API**, se habilita texto libre con sugerencias; esto **no elimina la validación**: primero debe existir una fila vigente con ese código en Catálogo de referencia.

Aunque el selector muestra «(ninguno)» y su ayuda menciona una referencia opcional, **el guardado desde esta pantalla exige elegir un catálogo destino**. No interprete el rótulo como autorización para guardar sin referencia.

### 5.3. Modificar una equivalencia existente

1. Localice la fila correcta por tenant, dominio, campo lógico y código origen.
2. Verifique el significado del nuevo destino en el catálogo.
3. Cambie el **Valor destino** y, si corresponde, el **Catálogo destino**.
4. Guarde y confirme que la fila refleja el cambio.
5. Genere una nueva simulación. Un payload de un lote anterior conserva su JSON original.

**Campo lógico** y **Código origen** quedan de solo lectura tras guardar. Para cambiar esa identidad, dé de baja la relación incorrecta y cree la correcta. Si lo que necesita es restaurar una relación ya existente, use su reposición.

La persistencia se realiza por clave: agregar otra fila con exactamente la misma combinación puede actualizar la existente, no crear una versión independiente. Evite duplicados que solo difieran en mayúsculas o espacios, porque la resolución del código origen ignora esas diferencias.

### 5.4. Código origen vacío: qué significa realmente

Una fila con **Código origen vacío** se aplica a un valor nulo, vacío o compuesto solo por espacios. No es un comodín para todos los códigos desconocidos.

Ejemplo del estado civil configurado:

| Código de origen | Valor destino | Aplicación |
|---|---|---|
| `10819` | `8` | Traducción explícita. |
| `10820` | `2` | Traducción explícita. |
| Vacío | `1` | Ausencia de dato, según la regla acordada. |
| `99999`, sin equivalencia | Se conserva `99999` como valor crudo | No utiliza automáticamente la fila vacía. |

No cree un valor por defecto solo para que el lote termine sin errores. Debe representar una decisión funcional aceptada.

### 5.5. Dar de baja y reponer

- **Dar de baja:** pulse el icono cuyo texto de ayuda es «Dar de baja». Se aplica inmediatamente y no borra físicamente la fila.
- **Reponer:** pulse «Reponer». Se aplica inmediatamente, siempre que el código de referencia exista y siga vigente.
- **Quitar una nueva:** la cruz elimina únicamente la fila todavía no guardada del formulario.

Estas acciones no requieren después **Guardar (N)**. Guarde antes cualquier otra edición pendiente, porque la acción vuelve a cargar la cuadrícula.

Al dar de baja una equivalencia, el motor deja de resolverla. El comportamiento posterior depende del mapping: LEGACY sin equivalencia estricta conserva el dato crudo; con **Exigir equivalencia**, un código informado sin traducción bloquea esa entidad. Para un origen vacío se aplica **Tratamiento de vacío**. **La baja no es un interruptor general para detener una integración.**

### 5.6. Precauciones de guardado

- Cambiar tenant o dominio vuelve a cargar los datos y descarta ediciones pendientes. La página no ofrece un diálogo de recuperación.
- Recargar el navegador también descarta cambios no guardados.
- El guardado de varias equivalencias se realiza fila por fila. Si una falla, algunas anteriores pueden haberse guardado. Consulte nuevamente antes de repetir o corregir.
- La auditoría de esta pantalla registra `ui-catalogos`; no identifica por sí sola a la persona operadora. Conserve el responsable y la justificación en el registro de cambios de su organización.

## 6. Consultar y cargar el catálogo de referencia

### 6.1. Consultar códigos

1. Seleccione el tenant.
2. Abra **Catálogo de referencia**.
3. Elija **Endpoint de catálogo**.
4. Localice la clave y examine los campos descriptivos.
5. Confirme **Vigente = Sí** antes de utilizarla en una equivalencia.
6. Revise procedencia y fechas para conocer su contexto.

Las columnas dependen de los field mappings activos. Por ejemplo, estados civiles muestra `id`, `description` y `externalCode`; países dispone de otros campos. La columna **Clave negocio** es la identidad que consume la validación del crosswalk.

Para el catálogo de estados civiles del tenant 3710, la referencia consultada al preparar esta guía contiene:

| Código | Descripción |
|---|---|
| `1` | SIN DATOS |
| `2` | CASADO/A |
| `4` | DIVORCIADO/A |
| `8` | SOLTERO/A |
| `9` | VIUDO/A |
| `10` | SEPARADO/A |
| `12` | CONCUBINATO |

Estos valores son una referencia del entorno de demo, no un catálogo universal de todos los clientes.

### 6.2. Cargar una fila manual

Use esta función si el catálogo no dispone de API o si existe una corrección manual deliberadamente autorizada. No agregue códigos inventados para hacer desaparecer una alerta.

1. Confirme tenant y endpoint.
2. En **Cargar fila manual**, complete los campos mostrados.
3. Complete siempre los campos identificadores que integran la clave de negocio. Para los catálogos de la demo es `id`.
4. Complete también la descripción y los demás datos conocidos; el formulario representa una fila completa, no un parche de una sola columna.
5. Pulse **Guardar fila**.
6. Verifique la fila, su clave, su estado y su badge MANUAL.

Si la clave no existía, se agrega una fila. Si ya existía, el guardado puede reemplazar sus campos y convertirla en MANUAL, incluso si antes era AUTO. Los campos dejados vacíos se envían como valores nulos desde el formulario.

La aplicación exige que haya una definición de clave, pero el operador debe comprobar que sus valores estén completos y sean correctos. No confunda «hay un campo marcado como clave» con «el formulario contiene un identificador válido».

### 6.3. Editar o reponer una fila

1. Pulse **Editar / reponer** sobre la fila.
2. Desplácese al formulario manual: allí se cargan sus valores.
3. Mantenga la clave si quiere actualizar la misma fila.
4. Modifique los campos necesarios y pulse **Guardar fila**.
5. Compruebe en la tabla el resultado, especialmente **Vigente** y **Provenance**.

Cambiar el identificador del formulario no renombra la fila anterior: puede crear otra clave y dejar la original intacta.

Guardar una fila MANUAL retirada **la repone aunque su contenido sea idéntico**. Se conserva su identidad, clave, fecha de creación y referencia al último lote previo; se actualizan vigencia, fecha de modificación y responsable. Se contabiliza como modificación, no como fila nueva. Una MANUAL ya vigente e idéntica sigue siendo «sin cambios» y no altera su auditoría. La reposición no reactiva equivalencias automáticamente y solo afecta al endpoint/tenant seleccionado.

### 6.4. Auditoría del catálogo

- **Primera:** fecha de creación de la fila local.
- **Última:** fecha de última actualización registrada; no prueba por sí sola una lectura reciente desde API.
- **Lote:** referencia a una captura asociada. El catálogo no es una copia independiente por lote.
- **ModificadoPor:** marca de modificación cuando está disponible.

Una nueva fila manual puede no tener lote. Una fila AUTO editada manualmente puede conservar el lote anterior; no interprete ese valor como prueba de que el ajuste manual fue capturado automáticamente.

## 7. Captura automática y convivencia AUTO/MANUAL

### 7.1. Actualizar un catálogo con API

La actualización se ejecuta mediante una interfaz de captura configurada, desde **Interfaces** o por su programación. La pestaña de referencia no tiene un botón de captura directa. **Actualizar resultados** pertenece a la simulación y no consulta la API del catálogo.

Antes de solicitar una captura, el responsable debe verificar:

- Endpoint correcto, activo, con `SinApi = false` y almacenamiento `Staging_Catalogo`.
- Field mappings activos y clave de negocio definida.
- Tenant del paso correcto.
- Respuesta y paginación que representen el conjunto completo de referencia.
- Interfaz de tipo CATALOGO o con capacidad efectiva de solo lectura; revisar también que sus operaciones de entrada sean realmente de consulta.

El tipo CATALOGO refuerza la omisión de pasos outbound. **El almacenamiento lo decide el endpoint**, no el nombre ni el tipo de la interfaz. No basta con llamar a una interfaz «CATALOGO» para cambiar dónde se guardan sus datos.

### 7.2. Qué cambia durante una captura

| Situación | Resultado esperado |
|---|---|
| Código nuevo | Se agrega como AUTO y vigente. |
| Código AUTO cuyo contenido cambió | Se actualiza la misma fila. |
| Código AUTO sin cambios | Se mantiene el contenido y se actualiza la evidencia de captura. |
| Código AUTO ausente de una captura completa | Se da de baja lógica. |
| Código MANUAL coincidente con lo recibido | Conserva su procedencia MANUAL en el catálogo. |
| Código MANUAL diferente de lo recibido | Se conserva el ajuste MANUAL y se registra una advertencia. |

La retirada de ausentes se realiza al completar la captura; no después de una página con error, omitida o tratada como 404. Esto no hace seguro un filtro de negocio incompleto: si la API devuelve correctamente solo un subconjunto, los demás códigos pueden parecer ausentes. **No utilice un filtro incremental/checkpoint o un filtro por código para una captura que después debe retirar ausentes sin revisar su diseño.**

Una actualización fallida puede haber persistido páginas anteriores. Revise el lote completo antes de considerar actualizado el catálogo.

El motor exige un array explícito, mappings activos de clave e identificadores no vacíos y únicos entre todas las páginas. Cuando se configuran metadatos de paginación, valida la página solicitada, totales válidos y estables y la cantidad final de registros. Una página repetida, un total inconsistente o una captura parcial detiene el catálogo sin retirar ausentes. Estas comprobaciones no detectan por sí solas un subconjunto que la API presente como completo.

### 7.3. Confirmación del crosswalk

Catálogo y crosswalk no tienen exactamente la misma regla de procedencia:

- La fila MANUAL del **catálogo** no se convierte automáticamente en AUTO solo porque coincida con la API.
- Una **equivalencia** MANUAL sí puede promoverse a AUTO cuando la captura confirma su referencia mediante una fila AUTO vigente del mismo endpoint/tenant.
- Una propuesta automática de equivalencia que discrepa del valor MANUAL no lo reemplaza: se conserva el manual y se informa el conflicto.
- Las equivalencias cuya referencia no pudo confirmarse se conservan para revisión. No se desactivan automáticamente.

La confirmación comprueba la existencia del código de destino; **no demuestra por sí sola que el significado del código de origen sea el correcto**. Las advertencias de conflicto/referencia se registran en los logs del Engine; la pantalla actual no ofrece una bandeja específica para resolverlas.

Si una referencia desaparece o se retira, el crosswalk vigente puede seguir siendo utilizado al construir JSON. El control referencial se aplica al guardar/reponer y durante la revisión de captura; no es un bloqueo continuo por cada payload. Atienda las alertas antes de ejecutar en REAL.

### 7.4. Ocho maestros preparados para captura a demanda

La migración incremental `database/migrate_maestros_demanda.sql` prepara dos interfaces de tipo CATALOGO, sin reconciliaciones ni pasos outbound. Resuelve los endpoints por claves naturales verificadas; los IDs siguientes solo identifican la demo.

| Interfaz | Maestro | Endpoint | Filas verificadas en copia |
|---|---|---|---|
| Maestros generales (Visma) | Países | 24 | 206 |
| Maestros generales (Visma) | Tipos de domicilio | 27 | 7 |
| Maestros generales (Visma) | Parentescos | 28 | 10 |
| Maestros generales (Visma) | Tipos de documento | 29 | 202 |
| Maestros generales (Visma) | Nacionalidades | 32 | 203 |
| Maestros generales (Visma) | Estados civiles | 51 | 7 |
| Geografía Argentina (Visma) | Provincias/estados | 25 | 24 |
| Geografía Argentina (Visma) | Ciudades | 26 | 3.593 |

La interfaz general reutiliza la antigua «CATALOGO Estados Civiles (Visma)». El paso de consulta de personas SSFF (endpoint 52) queda inactivo: es diagnóstico, no un maestro completo. Se preservan su historial y las sondas preexistentes. Geografía mantiene el conjunto fijo Argentina (`/api/states/3`, `/api/cities/3`); no alternar países en estos endpoints, porque la retirada de ausentes afectaría al conjunto anterior.

Nacionalidades devuelve `$.paginatedList`, con `quantity=203`, `pageSize=25` y `pageNumber=0..8`. La configuración validada es PAGE_NUMBER, `PaginaInicial=0`, parámetros `pageNumber`/`pageSize`, página actual `$.pageNumber` y total `$.quantity`. Una primera página de 25 filas no constituye el catálogo completo.

**Estado de la evidencia:** se capturaron 4.252 filas en una copia de la base aislada mediante 16 GET de entrada, con contexto SIMULACIÓN, sin scheduler ni dispatcher. Se verificaron identidad, completitud, idempotencia de la migración e invariantes de cola/staging transaccional. Esta evidencia no acredita por sí sola que la migración o esas capturas estén aplicadas en otra base; compruebe el registro de despliegue de la instalación.

### 7.5. Operación a demanda

Las dos interfaces se preparan **inactivas**, con intervalo de **525600 minutos** y próxima ejecución **01/01/2099**. No es un modo nuevo de scheduler ni una desactivación permanente de la programación.

1. Con el Engine detenido, comprobar respaldo, tenant, ocho endpoints y ausencia de lotes/leases activos.
2. Revisar que la próxima ejecución siga siendo lejana **antes de habilitar la interfaz y antes de iniciar el Engine**. Revisar también las demás interfaces activas; iniciar el Engine habilita su scheduler general.
3. Autorizar una captura completa de solo lectura, sin filtros por empleado/código ni checkpoint. La autenticación y los GET pueden usar APIs reales aunque el contexto sea SIMULACIÓN.
4. Revisar los pasos y todas las páginas, no solo el estado final. Los conteos de la tabla son evidencia puntual, no cantidades inmutables del proveedor.
5. Después del uso, desactivar de nuevo las interfaces y detener el entorno aislado. El cierre del lote recalcula la próxima ejecución; la fecha inicial no sustituye este control.

No se crearon APIs para estudios o puestos: disponer de sus dominios no significa que exista un endpoint maestro configurado.

## 8. Configurar un catálogo sin API y pasar luego a captura

Esta sección corresponde al responsable de configuración. El operador habitual puede comenzar por la carga manual cuando el endpoint ya está preparado.

### 8.1. Preparación inicial

1. Cree o edite el endpoint en **Endpoints** con sistema, nombre y una ruta identificable.
2. Marque **Sin API (virtual)**.
3. Complete **URL base** con `manual://`. El formulario actual exige una URL no vacía incluso para endpoints virtuales.
4. Solicite la configuración técnica de `TablaStagingDestino = Staging_Catalogo`. El editor actual de Endpoints no expone un selector para ese campo; marcar Sin API no lo cambia automáticamente.
5. En **Mappings**, seleccione el endpoint y agregue sus campos con **Agregar campo**. Defina JSON Path, columna, tipo, nombre lógico y activación.
6. Marque **Clave neg.** en el identificador. Ejemplo sencillo: `$.id` → `Value001` → nombre `id`; `$.description` → `Value002` → nombre `description`.
7. Guarde los mappings y vuelva a cargar Catálogos. El endpoint debe aparecer en el selector con la indicación de que no tiene API.
8. Cargue los códigos manualmente y luego sus equivalencias.

No utilice **Auto-configurar desde API** para un endpoint virtual. No agregue pasos inbound contra él: no tiene una API que consultar. El motor además lo excluye de la ingesta si se lo referencia por error.

### 8.2. Cuando la API esté disponible

1. Respalde la configuración y revise los ajustes MANUAL existentes.
2. Complete URL real, ruta, autenticación, extracción JSON y paginación en el **mismo endpoint**.
3. Confirme que los campos y la clave siguen representando la misma identidad; no cambie el significado de la clave para reutilizar filas ajenas.
4. Mantenga `TablaStagingDestino = Staging_Catalogo` y desmarque **Sin API (virtual)**.
5. Configure la captura completa y su tenant en una interfaz apropiada.
6. Ejecute una captura controlada, revise diferencias y luego pruebe las interfaces consumidoras en SIMULACIÓN.

No es necesario crear otro catálogo ni mover todas las equivalencias a otro endpoint. Sin embargo, completar la API **no libera los overrides MANUAL ya existentes**: coordine su revisión con soporte. No borre todo el catálogo como atajo para convertir procedencias.

## 9. Utilizar las equivalencias en Transforms

### 9.1. Sintaxis del token

```text
xlate:<codigoDominio>:<campoLogico>
```

Ejemplos:

```text
xlate:maritalStatus:idMaritalStatus
xlate:documentType:idType
xlate:documentType:idCountry
```

No se escriben los signos `<` y `>` en un token real. El código de dominio no es su nombre descriptivo: se escribe `maritalStatus`, no «Estado civil».

### 9.2. Revisar un mapping existente

1. Entre a **Transforms** y seleccione la interfaz.
2. Localice el campo de salida y examine su **Ámbito**: reconciliación y endpoint destinatario.
3. Compruebe **Endpoint origen** y **Campo origen**. Por ejemplo, estado civil procede de `maritalStatus`; el tipo de documento, de `cardType`.
4. Verifique que **Valor constante** no esté imponiendo otro dato. Una constante tiene prioridad sobre el campo de origen.
5. En **Transformación**, utilice el token correspondiente. Las sugerencias se derivan de equivalencias vigentes, pero el token también puede escribirse.
6. Conserve las claves, rutas y ámbitos existentes. Guarde solo si hubo una modificación necesaria.
7. Solicite una nueva simulación y examine el JSON.

El ámbito de reconciliación/endpoint se muestra como información, no como un selector editable en esta pantalla. Para crear un mapping nuevo limitado a un destino específico, solicite su configuración técnica; **Agregar campo** no reproduce automáticamente el ámbito de otra fila.

Un mismo campo lógico puede servir a propiedades distintas. Por ejemplo, `xlate:documentType:idType` puede alimentar `idType` en un alta y `idDocumentType` en una modificación. La propiedad y su ruta las define el mapping; el token solo resuelve el valor.

### 9.3. Reglas de resolución

- Solo se usan equivalencias vigentes del tenant del paso.
- El código origen se compara sin distinguir mayúsculas/minúsculas y quitando espacios exteriores.
- Si hay coincidencia y el valor destino es un entero, se genera un número JSON; en caso contrario, texto.
- Un valor traducido como `00123` es interpretable como entero y puede emitirse como `123`: verifique el contrato si necesita ceros iniciales.
- Primero se busca una equivalencia explícita, incluida la clave vacía. Un código informado desconocido nunca utiliza la equivalencia vacía.
- Sin coincidencia, LEGACY y equivalencia no estricta conservan el valor crudo con advertencia. Con equivalencia estricta, un código informado desconocido bloquea la entidad; para vacío se aplica la política siguiente.
- Un campo obligatorio valida presencia, no necesariamente corrección semántica. Ninguna política de vacío permite eludirlo; cero y false no son ausencia.
- Use un solo token soportado en el campo Transformación. No concatene `xlate:` e `int` como si fueran una cadena de operaciones.

### 9.4. Cuándo seguir usando map:

`map:` continúa disponible para vocabularios estables que no requieren catálogo por tenant. No convierta todas las transformaciones por el solo hecho de disponer de Catálogos.

En la configuración de la demo, el mapping 635 de modificación conserva `map:M=1,F=2` para `gender`. No extrapole esa regla automáticamente al endpoint de alta: cada destino puede tener un contrato distinto. Las normalizaciones de fechas, booleanos o números de documento tampoco se reemplazan por crosswalk.

### 9.5. Políticas por mapping en F3

En `/transforms`, seleccione la interfaz y revise **Exigir equivalencia** y **Tratamiento de vacío**. Guarde los mappings y compruebe el mensaje. Los defaults son `false` y `LEGACY`: los mappings anteriores no cambian globalmente.

| Política | Origen vacío sin equivalencia explícita |
|---|---|
| `LEGACY` | Conserva las transformaciones y advertencias anteriores. |
| `OMITIR` | Elimina la propiedad del JSON. |
| `NULL` | Emite la propiedad con valor JSON null. |
| `BLOQUEAR` | Registra la ausencia e impide encolar esa entidad. |

**Exigir equivalencia** requiere un token completo `xlate:dominio:campo`; bloquea códigos informados sin correspondencia vigente en el tenant. La equivalencia vacía explícita tiene prioridad sobre la política. Si un campo es obligatorio, OMITIR/NULL no lo convierten en opcional. Los guardianes de arreglos mantienen su comportamiento.

Reconcile y StagingToJson continúan con las entidades válidas; también excluyen las inválidas de un array por lote. Consulte contadores de bloqueos y el motivo con campo/dominio, no solo el estado del lote. Estas incidencias no vuelcan el payload completo ni afirman que un dato bloqueado se envió crudo.

### 9.6. Variables de contexto por interfaz

En **Variables de contexto** de `/transforms`, configure:

1. Nombre simple y único por interfaz, sin distinguir mayúsculas, como `idPerson`.
2. Endpoint origen de snapshot transaccional y sus campos activos de valor y filtro.
3. Parámetro de correlación, por ejemplo `empleado`: la comparación es igualdad parametrizada.
4. Tipo `INTEGER` o `STRING` y activación.
5. Opcionalmente, endpoint HTTP de fallback, campo de correlación del payload enviado y ruta de respuesta: `$` para escalar o `$.data.id` para propiedades de objeto. No se admiten SQL, scripts, colecciones, comodines ni referencias entre variables.
6. Pulse **Guardar variables**. Este guardado es independiente del de mappings.

Use `{{var:nombre}}` en valores del JSON de Reconcile o en rutas/body templates inbound. Un token JSON completo conserva el tipo; embebido en texto permanece texto. En URL se codifica el valor y no puede cambiar esquema ni host. `{{idPerson}}` y `{{idEmployee}}` son alias compatibles que también requieren configuración; no tienen endpoints ocultos.

La resolución exige mismo lote, interfaz, endpoint, tenant y correlación. Tenant vacío es ámbito sin tenant, no comodín. Cero filas deja el dato pendiente; varias filas o tipo incorrecto impiden usar el ID. No se buscan IDs en catálogos ni en lotes anteriores.

El fallback solo admite éxito HTTP confirmado y persistido de la corrida actual, con tenant acreditado por los headers efectivos enviados. No admite SIMULADO, ERROR, archivo/BD, payload heredado ni respuestas históricas. Un reinicio pierde esa evidencia y exige una nueva consulta. IF_LEGAJO actual no tiene fallback configurado: conserva `idPersonInicial` desde ep16 para modificar al empleado y obtiene `idPerson`/`idEmployee` de ep53, leído explícitamente en el paso 9 tras las salidas 7/8. Son tres variables INTEGER con igualdad local `fileNumber` ↔ parámetro `empleado`. La consulta paginada sigue abarcando el tenant completo; no se añadió un filtro HTTP por legajo. La interfaz ahora tiene 24 pasos, sin cambios al Engine ni a los catálogos: [registro de adaptación](documentacion-tecnica.md#385-adaptación-if16-con-snapshot-posterior).

Un ID pendiente omite la operación dependiente y deja motivo; no revierte un alta confirmada. En REAL cuenta como incidencia y en SIMULACIÓN se distingue la ausencia esperada de la configuración inválida. Las operaciones independientes pueden continuar; se mantienen las guardas actuales por reconciliación, sin reintentos ni replanificación general por entidad.

El clonado copia variables y políticas, conserva endpoints y deja el clon inactivo. Un fallo de copia no se informa como clonado completo. La baja lógica de interfaz conserva configuración; su borrado físico elimina las variables.

## 10. Probar en SIMULACIÓN e interpretar el resultado

### 10.1. Qué protege y qué sí ejecuta

El botón agrega siempre `dryRun = true`. Los payloads del lote se preparan y registran como **SIMULADO**, sin entrega outbound a API, archivo o destino SQL. Los pendientes/reintentos de otros lotes no son despachados por esa simulación.

**SIMULACIÓN no significa «sin red» ni «sin cambios locales».** La interfaz realiza sus consultas de entrada y autenticación necesarias, guarda staging y logs, construye payloads y participa del ciclo de programación. El aislamiento de cero HTTP utilizado en algunos ensayos técnicos sobre copias no describe el comportamiento normal de este botón.

El parámetro dryRun corresponde a la solicitud actual. No convierte permanentemente la interfaz en simulada ni protege futuras corridas programadas. No deje el Engine activo sin considerar la agenda del entorno.

### 10.2. Procedimiento paso a paso

1. Guarde las equivalencias y cualquier fila manual que haya modificado. El control de cambios pendientes de la simulación revisa las equivalencias, no un formulario manual todavía sin guardar.
2. Seleccione el **Tenant destino** correcto.
3. Abra **Probar en SIMULACIÓN**.
4. Seleccione **Interfaz outbound**. La lista contiene interfaces activas; el botón valida después que existan salidas activas y que todas correspondan al tenant seleccionado.
5. Complete los parámetros mostrados. En IF_LEGAJO, complete **empleado** con el legajo representativo.
6. Use letras sin acentos, dígitos, `_`, `.` o `-` en esos parámetros. No utilice espacios ni expresiones de consulta.
7. Pulse una sola vez **Probar en SIMULACIÓN** y lea el mensaje de corrida encolada.
8. Espere a que el Engine la tome. La ventana horaria y una corrida ya activa pueden demorar su inicio.
9. Pulse **Actualizar resultados**. Seleccione el lote nuevo por número y fecha; el visor también puede mostrar simulaciones anteriores.
10. Despliegue cada fila **Payload #… · Endpoint #… · SIMULADO** y revise el JSON.
11. Consulte **Logs** para revisar el estado global, pasos, errores, omisiones y acciones por entidad.

**Actualizar resultados no dispara otra corrida.** No repita Probar en SIMULACIÓN para refrescar la pantalla: los parámetros pendientes no constituyen una cola independiente por cada clic y un nuevo pedido puede reemplazar los de la solicitud aún no tomada.

El selector de resultados filtra simulaciones dentro de los últimos 100 lotes de la interfaz. No es un histórico ilimitado ni un filtro independiente por dominio/tenant. El tenant efectivo de cada lote es el de sus pasos; valide el contexto del lote seleccionado.

### 10.3. Lista de comprobación del payload

- Legajo/entidad correctos y endpoint destinatario esperado.
- Modo del lote SIMULACIÓN.
- Payload en estado SIMULADO y sin respuesta HTTP de entrega.
- Códigos traducidos según el origen y el tenant; no solo una propiedad presente.
- Tipos JSON correctos: por ejemplo, `8` como número, no `"8"`.
- Documento con número, tipo y país coherentes, cuando corresponda.
- Ausencia de errores o bloqueos y revisión de las advertencias.
- Explicación de los pasos omitidos o de un lote sin payloads.

Un lote sin payloads no necesariamente falló: puede no haber diferencias, puede no existir un candidato o puede haber pasos pendientes/omitidos. El mensaje del visor no sustituye la revisión de Logs.

Con la lectura posterior configurada, una SIMULACIÓN de empleado nuevo puede seguir dejando
hijos OMITIDOS: no hay un alta real que produzca sus IDs. En REAL también puede faltar
visibilidad inmediata en Visma; el ajuste no añade espera ni reintentos por consistencia
eventual. La simulación 786 terminó COMPLETADO con payload 1167 de alta SIMULADO, pero no
validó los subrecursos; además, las consultas de familiares/domicilio en SSFF devolvieron
cero filas. La configuración posterior pasó 20 comprobaciones locales en copia, sin HTTP,
no una UAT ni una nueva corrida operativa.

### 10.4. Ejemplo validado: lote 784

El 17/11/2026 se comprobó el siguiente resultado en la base aislada. Es evidencia histórica
F2.5, anterior a la simulación 786 y a la adaptación de 24 pasos; se conserva sin atribuirle
la configuración nueva:

| Evidencia | Resultado |
|---|---|
| Interfaz / tenant | IF_LEGAJO (#16) / `3710` |
| Legajo | `10000002` |
| Lote | `784`, COMPLETADO, SIMULACIÓN |
| Duración | Aproximadamente 13,4 segundos |
| Errores / bloqueos de validación | 0 / 0 |
| Acción preparada | C1: alta porque no existe en el destino |
| Payload | `1166`, endpoint `21`, SIMULADO |
| Estado civil | Origen `10819` → `idMaritalStatus: 8` |
| Documento | Origen `DNI` → `idType: 1`, `idCountry: 3`; número presente |
| Entregas outbound | 0; sin respuesta HTTP de entrega |
| Despachos de otros lotes | 0 |
| Registros de paso | 24 EXITO y 4 OMITIDO |

Fragmento reducido del payload, sin nombres ni números de documento personales:

```json
{
  "fileNumber": "10000002",
  "idMaritalStatus": 8,
  "documents": [
    {
      "idType": 1,
      "idCountry": 3
    }
  ]
}
```

Este fragmento es explicativo, no un body completo para enviar. Los cuatro registros omitidos dependían del identificador de un alta real, inexistente en esa simulación. La omisión era esperada, pero significa que esos tramos no quedaron validados de extremo a extremo.

Los 24 registros de paso no equivalen a 24 empleados actualizados. El resultado de entrega fue **un payload simulado y cero envíos**. Que el lote esté COMPLETADO certifica el cierre del procesamiento local, no la aceptación del alta por Visma.

## 11. Ejemplos de equivalencias ya configuradas

### 11.1. Estado civil

Tenant de referencia: `3710`. Dominio: `maritalStatus`. Catálogo: endpoint `51`.

| Campo lógico | Código origen | Valor destino | Descripción en destino |
|---|---|---|---|
| `idMaritalStatus` | `10819` | `8` | SOLTERO/A |
| `idMaritalStatus` | `10820` | `2` | CASADO/A |
| `idMaritalStatus` | Vacío | `1` | SIN DATOS |

Para comprobarlo, consulte primero el catálogo y después el crosswalk. Si esas filas ya existen y son correctas, no es necesario volver a crearlas ni guardarlas como manuales.

### 11.2. Documento: un origen, dos traducciones

Tenant de referencia: `3710`. Dominio: `documentType`.

| Campo lógico | Código origen | Valor destino | Catálogo destino |
|---|---|---|---|
| `idType` | `DNI` | `1` | Tipos de documento, endpoint `29` |
| `idType` | `cuil` | `10` | Tipos de documento, endpoint `29` |
| `idCountry` | `DNI` | `3` | Países, endpoint `24` |
| `idCountry` | `cuil` | `3` | Países, endpoint `24` |

Ambos campos salen del mismo `cardType`, pero mediante tokens distintos. No utilice como entrada de `xlate:documentType:idCountry` el nombre del país: aquí la clave de origen prevista es el tipo de documento.

El caso DNI quedó comprobado con el lote 784. El caso cuil se verificó además en un replay técnico del legajo `10000003`, comparado con el baseline del lote 782: `idType = 10`, `idCountry = 3`. Son casos de prueba diferentes; no atribuya ambos al lote 784.

## 12. Limpiar un catálogo: operación excepcional

Para refrescar datos desde API normalmente basta con una nueva captura completa. **No es necesario limpiar previamente el catálogo.**

Si existe una necesidad justificada de limpieza:

1. Coordine la suspensión de los consumidores y obtenga un respaldo consistente con el responsable técnico.
2. Confirme tenant y endpoint. Revise qué equivalencias los referencian.
3. En Catálogo de referencia, pulse **Limpiar catálogo**.
4. Revise la confirmación y elija la operación adecuada.
5. Compruebe el resultado y restaure/capture la referencia necesaria antes de volver a operar.

| Opción | Efecto |
|---|---|
| **Cancelar** | No realiza la limpieza. |
| **Baja lógica** | Retira todas las filas vigentes de ese endpoint/tenant, incluidas las MANUAL. Conserva sus datos. |
| **Borrar** | Elimina físicamente todas las filas de ese endpoint/tenant, incluidas las MANUAL. No hay deshacer desde esta pantalla. |

La limpieza no borra en cascada las equivalencias. Puede dejar referencias ausentes y crosswalks todavía vigentes; una simulación podría seguir emitiendo esos valores. No use la limpieza como mecanismo de bloqueo.

Una captura posterior puede reactivar filas AUTO que vuelvan a aparecer. No repone filas MANUAL: se mantienen protegidas frente a la captura. Para estas últimas utilice **Editar / reponer** y guarde la fila, incluso sin cambiar su contenido (sección 6.3).

La purga histórica de lotes no incluye `Staging_Catalogo`. Por eso las referencias sobreviven a la limpieza del staging transaccional y se administran de forma explícita.

## 13. Mensajes frecuentes y cómo actuar

| Mensaje o síntoma | Interpretación y siguiente paso |
|---|---|
| No aparece Catálogos | Comprobar Modo Desarrollo y el entorno. En Modo Cliente no está disponible. |
| No aparece un endpoint | Verificar su clasificación `Staging_Catalogo` con soporte y volver a cargar la página. Sin API por sí solo no lo clasifica. |
| Sin filas capturadas | Revisar tenant y endpoint. Si son correctos, coordinar captura o carga manual válida. |
| No aparece el formulario manual | Revisar field mappings activos y sus nombres de campo. |
| No hay field mappings activos / falta EsClaveNegocio | Configurar los campos y su identidad en Mappings antes de guardar/capturar. |
| Seleccione el catálogo destino | Elegir el endpoint de referencia antes de guardar la equivalencia. |
| Referencia ausente o retirada en este tenant | Consultar la fila del catálogo; no cambiar el tenant para forzar la validación. |
| El valor destino no existe o está retirado | Usar una clave vigente exacta, no una descripción. Revisar también mayúsculas y espacios del valor destino. |
| Sin referencia vigente en el selector | Se está mostrando un valor previo que ya no está disponible en la referencia local. Resolver antes de una entrega. |
| Falta un valor para «empleado» | Completar el legajo. No significa procesar todos los empleados si se deja vacío. |
| Valor inválido de parámetro | Usar el conjunto permitido: letras ASCII, números, `_`, `.` y `-`. |
| Guarde las equivalencias antes de probar | Persistir cambios del crosswalk y comprobar el mensaje de éxito. |
| La interfaz debe tener pasos outbound del tenant seleccionado | Revisar las salidas activas y la coherencia del tenant de transformación; no elegir otro tenant al azar. |
| No se pudo encolar | Confirmar que la interfaz existe y está activa. |
| Corrida encolada, pero no aparece lote nuevo | Revisar Engine, base compartida, ventana horaria y ejecución en curso; refrescar resultados sin volver a disparar. |
| El lote todavía no tiene payloads | Consultar Logs: puede estar en curso, sin diferencias o con omisiones/bloqueos. |
| xlate sin coincidencia / código crudo o entidad bloqueada | Revisar política del mapping, dominio, campo, origen, tenant y vigencia; una fila vacía no cubre códigos desconocidos. |
| Variable pendiente o inválida | Revisar snapshot del lote, correlación y configuración; nunca sustituir idEmployee por el ID de persona del alta. |
| Guardado falló tras editar varias filas | Consultar nuevamente: el guardado no es atómico para toda la cuadrícula. |
| Picker no refleja una captura reciente | Guardar lo pendiente y recargar la página; los valores se mantienen en caché durante la sesión de la pantalla. |
| Reponer una fila manual no cambia su estado | Aplicar la precaución de la sección 6.3 y solicitar asistencia. |

Si necesita soporte, informe tenant, dominio, endpoint, interfaz, lote, campo afectado y mensaje. Adjunte solo fragmentos indispensables y oculte datos personales del payload. No comparta credenciales, tokens o respuestas completas sin necesidad.

## 14. Control de cambios y lista de aceptación

### 14.1. Antes de modificar

- [ ] Entorno, tenant y catálogo confirmados.
- [ ] Código origen y significado contrastados con el sistema fuente.
- [ ] Código destino, descripción y vigencia contrastados con la referencia correcta.
- [ ] Interfaces consumidoras identificadas y ventana acordada.
- [ ] Valores anteriores y respaldo disponibles si el cambio afecta datos existentes.

### 14.2. Después de guardar

- [ ] Guardado confirmado; no quedan cambios pendientes.
- [ ] Referencia válida y procedencia esperada.
- [ ] Token y ámbito de Transforms correctos.
- [ ] Nueva simulación ejecutada con el caso representativo.
- [ ] JSON comprobado: código, tipo y estructura.
- [ ] Errores, advertencias y omisiones revisados, no solo el estado COMPLETADO.
- [ ] Evidencia registrada y decisión de REAL reservada al operador autorizado.

### 14.3. Registro sugerido

| Dato | Completar en cada cambio |
|---|---|
| Fecha y responsable | Fecha/hora y persona que autorizó/realizó el cambio. |
| Contexto | Entorno, tenant, dominio, campo lógico y endpoint. |
| Cambio | Código origen, valor anterior y valor nuevo. |
| Justificación | Evidencia funcional de origen y destino. |
| Validación | Interfaz, legajo, lote de simulación y payload. |
| Resultado | Traducción obtenida, advertencias y limitaciones de cobertura. |
| Decisión | Aprobado para REAL, pendiente o rechazado. |

Corregir una equivalencia afecta a los próximos payloads que se construyan. No sustituya ni reenvíe automáticamente un payload antiguo para «aplicar» el cambio. Genere un nuevo caso controlado y revise el tratamiento de cualquier cola pendiente con el responsable de operación.

## 15. Alcance actual y referencias para soporte

### 15.1. Funciones disponibles y límites

- Consulta y mantenimiento manual por tenant, catálogo y dominio; datos persistentes con vigencia y procedencia.
- Traducción mediante `xlate:` en la construcción de JSON, conservando soporte de `map:`.
- Captura de referencia por endpoint, con actualización por diferencias y protección de ajustes manuales.
- Simulación de la interfaz y visor de payloads recientes.
- No hay importador/exportador CSV o Excel en esta página ni un editor de dominios. Un dominio adicional requiere configuración técnica; que aparezca en el selector no implica que ya tenga equivalencias.
- No hay un botón de «volver a AUTO» para una fila de catálogo ni una bandeja de aprobación de conflictos.
- No todos los elementos de preparación tienen editor Web: clasificación de almacenamiento del endpoint y ámbitos nuevos de transform pueden requerir asistencia.
- La evidencia del lote 784 valida un caso del crosswalk y la simulación, no todos los catálogos, tenants o acciones de mantenimiento.

Los dominios iniciales son `documentType`, `maritalStatus`, `addressType`, `relationshipType`, `educationType`, `positionType` y `country`. En la base operativa aislada, las siete equivalencias previas pertenecen a los dos primeros. La migración F3 crea `nationality` y tres equivalencias adicionales, ensayadas únicamente en copia.

### 15.2. Nacionalidad y país de nacimiento: F3 ensayado

La captura F3 exclusiva de nacionalidades sobre una copia consistente confirmó 203 identidades únicas, nueve páginas 0–8 y **Argentina = 1**, sin entrada SIN DATOS. Países contiene Argentina = 3 y SIN DATOS = 1. No son IDs intercambiables; `country.id=0` en una nacionalidad no acredita una nacionalidad 0.

| Campo destino del empleado | Fuente | Traducción | Ausencia |
|---|---|---|---|
| `idNationality` | `ep47.nationality` (`Value007`) | `xlate:nationality:idNationality`; ARG → 1 | Bloquear entidad; sin default Argentina. |
| `idCountryOfBirth` | `ep46.countryOfBirth` (`Value009`) | `xlate:country:idCountryOfBirth`; ARG → 3 | Equivalencia explícita vacío → 1, SIN DATOS. |

La migración limpia las constantes de los cuatro mappings del empleado (625/626 en alta, 637/694 en modificación), sustituye `int` por `xlate:` y activa equivalencia estricta y BLOQUEAR. Un código informado desconocido bloquea; la excepción país vacío → 1 no es una regla universal de catálogos. No existe equivalencia vacía de nacionalidad.

La nacionalidad es obligatoria en el alta según evidencia local. En modificación, BLOQUEAR es un resguardo explícito porque la aceptación de ausencia no está acreditada; no afirma obligatoriedad contractual ni autoriza enviar null u omitir por conjetura. Relajar esa política requiere evidencia posterior del contrato.

No se modifican familiares, documentos, estado civil ni comparaciones. C2 sigue sin payload; las nuevas traducciones se aplican cuando corresponde construir C1/C3 (y el alta inicial configurada C6).

**Estado de entrega:** código y migración disponibles, ensayo repetido e idempotente sobre `sandbox/f3-20261117-215046312/ensayo.db`, lote local 785 en SIMULACIÓN. Integridad SQLite correcta y cero errores FK nuevos; el reensayo registró 79 errores FK preexistentes. La base fuente `deploy/engine-alta/integrarh-alta-test.db` permanece intacta, sin captura operativa de nacionalidades ni configuración F3 aplicada. No copie filas del ensayo con sus IDs de lote: la aplicación operativa requiere su propia captura auditada y autorización de despliegue. No se ejecutaron interfaces REAL ni se acreditó aceptación de payloads por el proveedor.

### 15.3. Correspondencia técnica

| Elemento funcional | Configuración o persistencia |
|---|---|
| Dominios | `Config_CatalogoDominios` |
| Equivalencias | `Config_CodigoEquivalencias` |
| Referencia persistente | `Staging_Catalogo` |
| Clasificación y condición virtual | `Config_Endpoints.TablaStagingDestino` / `SinApi` |
| Campos e identidad del catálogo | `Config_FieldMappings` / `EsClaveNegocio` |
| Token, ámbito y políticas del JSON | `Config_TransformMappings`, `ExigirEquivalencia`, `TratamientoVacio` |
| Variables de contexto | `Config_InterfaceVariables` |
| Tenant de ejecución | `Config_InterfaceSteps.TenantId` |
| Lote y pasos | `Log_ExecutionBatches` / `Log_ExecutionSteps` |
| Payload y entrega/simulación | `Outbound_PayloadQueue` / `Log_OutboundDespachos` |

Los IDs citados en esta guía son referencias de la demo, no requisitos del motor. Los endpoints 16 y 43 continúan siendo snapshots transaccionales en esa configuración y no deben reclasificarse como catálogo para resolver un problema de traducción.

### 15.4. Fuentes de esta guía

Comportamientos contrastados con `Catalogos.razor`, `Transforms.razor`, `Endpoints.razor`, `Mappings.razor`, `ModoDevGuard.razor`, `SqliteRepository.cs`, `CrosswalkResolver.cs`, `EntidadJsonBuilder.cs`, `PaginationEngine.cs` y `OutboundDispatcher.cs`. Códigos de ejemplo y evidencia del lote 784 contrastados mediante consultas de solo lectura a la base aislada.

Material complementario del repositorio: `docs/guia-configurar-interfaz.md`, `docs/documentacion-funcional.md` y `docs/documentacion-tecnica.md`, con sus versiones Word cuando estén disponibles. Para los detalles específicos de Catálogos y del aislamiento actual de SIMULACIÓN, utilice esta revisión; documentos anteriores pueden describir comportamientos previos.

**Regla de cierre:** una referencia válida, una equivalencia correcta y una simulación revisada son controles distintos. Complete los tres antes de autorizar el envío REAL.
