# Memo: ¿puede IntegraRH publicarse como SaaS?

**Para:** discusión interna de producto y arquitectura
**Fecha original:** octubre 2026. **Revisión documental:** 12/11/2026.
**Identidad:** Integra·RH — Integration Manager. Un producto de BlatoRH; internos `IntegraRH` conservados.
**Estado:** para debate — no es un compromiso de plazos
**Registro técnico de respaldo:** [documentación técnica](documentacion-tecnica.md), §10. Esta revisión no ejecutó nuevas pruebas ni modificó despliegues.

---

## 1. La pregunta

¿La forma en que está desarrollado el módulo sirve para publicar el mismo producto como SaaS?

## 2. Respuesta corta

**Como SaaS multi-tenant compartido sobre una sola base: no**, hay trabajo de rediseño de datos y
de identidad por delante.

**Como servicio alojado de instancias aisladas por cliente (celdas): es una ruta viable de diseño, no un SaaS listo.** Conserva el modelo de instalación, pero requiere identidad/autorización, provisión, aislamiento de procesos y archivos, backups recuperables, actualización, observabilidad y operación. No hay una estimación de plazo revalidada.

El proveedor de claves actual usa DPAPI LocalMachine en Windows. Linux/contenedores y recuperación entre máquinas requieren resolver esa dependencia; no basta con empaquetar los binarios.

## 3. El hallazgo que ordena la decisión

El sistema ya usa la palabra "tenant", pero significa otra cosa. Un tenant hoy es **una credencial
/ unidad de negocio del cliente** de la que se extraen datos (está colgado de la configuración de
autenticación), no una cuenta que paga. Falta la partición de *propiedad*:

- La tabla de interfaces (`Config_Interfaces`) **no tiene** columna de tenant: "qué se ejecuta" no
  pertenece a nadie.
- Los tenants operativos presentes en algunas trazas no equivalen a propiedad SaaS. En REAL, la cola se consulta por destino; SIMULACIÓN queda acotada al lote actual. `collect` utiliza el lote actual cuando el motor aporta ese contexto; los consumidores legacy sin lote conservan el último lote con datos por endpoint. Estas restricciones no constituyen aislamiento SaaS.
- **No existen** usuarios, roles ni cuentas. La interfaz web no tiene autenticación alguna; la
  documentación actual ya lo declara como supuesto ("localhost o red controlada").

Consecuencia práctica: publicar la UI tal cual en internet expondría configuración, credenciales
enmascaradas y datos personales a quien llegue al puerto. **Este es el bloqueante duro, y vale para
cualquier modelo de negocio.**

## 4. Los dos caminos

| | **A — Celdas** (una instancia por cliente) | **B — Compartido** (multi-tenant en una base) |
|---|---|---|
| Cambio en el modelo de datos | Puede conservar el plano de datos por instalación; requiere plano de control y provisión | `tenant_id` en config y bitácoras, tabla de clientes, usuarios y roles |
| Base de datos | Una por cliente (SQLite alcanza, con cifrado en reposo) | Migración a PostgreSQL / SQL Server |
| Identidad | Proxy de autenticación del hosting, o auth propia con OIDC | Auth y autorización obligatorias, por request y por job |
| Aislamiento entre clientes | Base, procesos, identidad, claves y salidas separados; un archivo distinto no basta | Lógico — hay que construirlo y probarlo |
| Cuotas y medición por cliente | Por instancia (más simple de facturar: recurso + interfaces) | Rate limits y cuotas dentro del motor |
| Riesgo de "vecino ruidoso" | Bajo (cada cliente tiene su motor) | Alto: hay que aislar concurrencia y tiempos |
| Esfuerzo | Menor cambio del plano de datos; estimación pendiente | Mayor rediseño; estimación pendiente |

## 5. Lo que ya está a favor

Cuatro activos que suelen ser lo caro en un producto de integración y acá ya existen:

1. **Configuración persistida y reutilizable**, con extensiones de código para contratos no cubiertos. Provisionar un cliente exige más que insertar filas.
2. **Cola con reintentos y ERROR terminal**, más breaker de API por host. El mutex por destino es local al proceso; no garantiza exactly-once entre instancias. La UI no reencola ni cancela.
3. **Trazabilidad por lote y paso**, sujeta a retención y a protección de PII en logs y respuestas.
4. **SQLCipher implementado**, condicionado al flag efectivo. El modo Cliente es independiente y no elimina toda PII de memoria/logs ni sustituye autenticación.

La arquitectura separa capas y dispone de pruebas automatizadas. El conteo de 214 pertenece al análisis de octubre; no se ejecutó una nueva suite para este memo.

## 6. Recomendación

**Ruta A (celdas), como orientación conceptual.** El scheduler con reserva ya existe (§7), pero siguen pendientes el plano de control, identidad, operación segura, recuperación y dimensionamiento. La prioridad inmediata acordada es la demo manual SSFF→Visma por legajo, no una migración SaaS.

Es la que aprovecha el modelo mental actual del producto en vez de pelearse con él, y deja abierta
la puerta a la ruta B más adelante: una vez que cada cliente es una celda con su base, migrar a
compartido requerirá revisar datos, autorización y contexto de ejecución del motor.

## 7. Scheduler con reserva de trabajo — **ya ejecutado**

El **scheduler con reserva de trabajo** (`documentacion-tecnica.md` §10.6) estaba descrito en este
memo como lo único ejecutable sin decidir el modelo de negocio. **Se implementó y está verificado**,
en la misma extensión propuesta: el motor ahora reserva la interfaz antes de ejecutarla (un `UPDATE`
atómico que fija dueño y vencimiento, con latido que lo renueva durante la corrida), corre un pool
con tope de interfaces en paralelo y permite avanzar a otras mientras haya huecos disponibles. Con tope 1, las corridas siguen siendo seriales. Las dos protecciones
que la paralelidad exige —renovación de token serializada por credencial y entrega serializada por
destino— están escritas y cubiertas por pruebas.

Configuración nueva: `MaxInterfacesEnParalelo` (tope del pool; `1` reproduce el comportamiento serial
de siempre, que sigue siendo el valor por defecto) y `LeaseEjecucionSegundos` (vigencia de la
reserva, 300 s por defecto). En el arranque el Engine deja impreso el valor en efecto.

El informe original registró **3 días**, 14 pruebas nuevas y ensayos de caída; son evidencia histórica, no una estimación vigente. Actualmente la UI muestra ejecución/claim y el Engine barre lotes huérfanos como INTERRUMPIDO. Recuperar una reserva no implica reanudar desde el paso interrumpido ni garantizar entrega única.

La agenda se recalcula al cierre: HORAS/DIAS suman el intervalo; MINUTOS aplica la grilla calculada sobre el minuto UTC. No describir todas las unidades como «fin + intervalo». Las guardas de token y destino son por proceso y no sustituyen exclusión distribuida.

## 8. Preguntas para la reunión

1. ¿Cuántos clientes se proyectan? Con 5–20, las celdas son claramente el camino; con cientos, la
   discusión cambia.
2. ¿El cliente acepta que su instancia corra en infraestructura nuestra, o pide instalación local?
   (Si pide ambas, las celdas son el único modelo que unifica.)
3. ¿La identidad la pone el hosting / un IdP del cliente, o queremos vender login propio?
4. ¿Qué se factura: interfaces activas, registros movidos, o suscripción por instancia? Esto define
   qué hay que instrumentar.
5. El scheduler con reserva de trabajo ya está ejecutado (§7): ¿el tope de paralelidad se deja en
   `1` en las instalaciones existentes, o se sube a 3 y se observa una semana?

---

*Evidencia verificada en el código de la rama de trabajo: `src/IntegraRH.Web/Program.cs` (ausencia
de autenticación), `src/IntegraRH.Engine/EngineWorker.cs` y `Orchestration/Orchestrator.cs` (pool con
tope, reserva de trabajo atómica y latido de arrendamiento),
`src/IntegraRH.Data/Repositories/SqliteRepository.cs` (consulta de pendientes y
recálculo de `ProximaEjecucion`), `database/schema_sqlite.sql` y esquema de la base de desarrollo
(columnas de tenant por tabla), `src/IntegraRH.Web/Components/Pages/Mappings.razor` (Engine como
proceso hijo). Sin `Dockerfile` ni pipelines de CI en el repositorio.*
