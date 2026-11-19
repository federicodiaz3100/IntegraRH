# IntegraRH — Resumen de alcance (versión institucional)

**Documento de presentación — revisión 12/11/2026**
**Identidad:** Integra·RH — Integration Manager. Un producto de BlatoRH.
**Alcance:** descripción del proyecto, sus capacidades, sus límites y su estado.
Dirigido a gestión; sin detalle técnico. Versión de tono institucional, apta para
expedientes de propuesta y actas de alcance.

---

## 1. Contexto

Las empresas operan con múltiples sistemas de información —control de horarios, legajos de
empleados, haberes, accesos— que no intercambian datos entre sí. La integración de estos
sistemas se resuelve habitualmente con desarrollo a medida: código específico por cada
interfaz externa, gestión manual de credenciales y tokens, y mantenimiento continuo cuando
los proveedores modifican sus APIs. Este modelo genera integraciones con costo de
mantenimiento recurrente y visibilidad limitada sobre su funcionamiento.

## 2. Descripción de la solución

IntegraRH es una plataforma orientada a integrar sistemas de RR.HH. mediante configuración de APIs, extracción, consolidación, reconciliación y entrega. Las conexiones que encajan en los mecanismos implementados no requieren código específico; otros contratos pueden requerir extensiones. La Web administra y monitorea la configuración, aunque la matriz de reconciliación todavía requiere configuración SQL controlada.

El modelo separa cuatro decisiones: **cuándo ejecutar**, **qué población consultar**, **qué constituye una novedad** y **qué acción realizar**. Programar una interfaz no configura por sí solo el descubrimiento de empleados ni sus dependencias.

La instalación comprende un Engine y una Web opcional que comparten SQLite, sin requerir un servidor de base de datos operativo. Depende de las APIs configuradas. El cifrado en reposo está implementado y debe estar activado en la instalación entregada; los nombres técnicos `IntegraRH` se conservan.

## 3. Alcance funcional

| Capacidad | Descripción |
|---|---|
| Integración por configuración | Permite configurar conexiones compatibles con los mecanismos existentes; contratos no cubiertos pueden requerir desarrollo. |
| Autenticación | Soporta autenticación básica, por clave de API, OAuth 2.0 y OAuth con certificado digital (SAP SuccessFactors). La compatibilidad se valida por contrato y entorno. |
| Extracción | Recorrido automático de APIs paginadas, reintentos ante errores transitorios y registro de cada llamada realizada. |
| Extracción incremental | El hash detecta cambios del origen respecto de ingestas anteriores; el checkpoint acota consultas si se configura. No sustituyen la comparación contra destino y su combinación requiere validar las necesidades de snapshots y dependencias. |
| Dependencias entre sistemas | Una integración puede consultar primero un sistema para determinar qué solicitar al segundo (por ejemplo, obtener la nómina de empleados de un grupo específico en RR.HH. y con esa lista consultar sus fichadas), con filtros configurables. |
| Consolidación | Combina fuentes por claves configuradas. El handler StagingToJson permite entrega por entidad o por lote con cabecera de contadores; esa modalidad no se extiende automáticamente a Reconcile. |
| Reconciliación | Distingue la identidad entre sistemas de los atributos comparados. La configuración decide alta, modificación, omisión o cuarentena. Una modificación genera el payload completo configurado, no solo los campos distintos. |
| Selección de lo entregable | El paso de consolidación puede configurar condiciones sobre los campos del documento para determinar qué entidades se entregan y cuáles no, sin desarrollo de software. |
| Entrega | Por API al sistema destino, como archivos JSON en un directorio local, o mediante alta/actualización (UPSERT) sobre tablas de SQL Server. Con cola y reintentos según estado; los errores terminales requieren intervención. El panel de cola es de consulta, sin reencolado ni cancelación. |
| Multi-empresa | Admite credenciales y tenants operativos. No constituye aislamiento completo entre clientes SaaS: la cola y algunas dependencias tienen alcance compartido. |
| Monitoreo y auditoría | Panel con estado de cada ejecución y rastro detallado de cada una: cada paso en orden de ejecución con los registros que recibió, entregó y descartó, las llamadas realizadas a los sistemas de origen, los documentos generados y el resultado de cada entrega. Incluye explorador de datos extraídos, indicadores por empresa y exportación a CSV. La consulta posterior está sujeta a la retención configurada. |
| Seguridad | Cifrado SQLCipher configurable y clave protegida por DPAPI LocalMachine, con ACL necesarias. El modo Cliente restringe pantallas de datos, pero logs y respuestas pueden contener información personal. La Web no incorpora autenticación propia; su acceso debe protegerse mediante infraestructura. |
| Implementación | Se instala como servicio de Windows en el servidor del cliente. Los cambios de configuración no requieren reinstalar el software. |
| Mantenimiento | Refresco automático de tokens, depuración de archivos de salida por antigüedad y purga del histórico con vista previa. |

## 4. Límites del alcance

Para evitar expectativas incorrectas sobre el producto, se deja constancia de lo que
**no** incluye:

- No es una plataforma SaaS/iPaaS terminada. La instalación es local, pero consulta y envía datos a las APIs externas configuradas.
- No es una herramienta de Business Intelligence ni se presenta como ETL de grandes volúmenes. La capacidad debe dimensionarse con datos y contratos del cliente.
- No realiza cálculos de haberes ni liquidación. Sí aplica reglas configuradas de selección, transformación y reconciliación. Las bajas y reincorporaciones no están implementadas como ramas automáticas adicionales: la ausencia en origen no prueba una baja de negocio.
- La selección de lo entregable opera sobre los datos ya recibidos. Permite decidir qué se
  entrega al destino, pero no reduce lo que los sistemas de origen deben responder cuando el
  propio origen no ofrece un filtro en la consulta.
- No reemplaza a los sistemas integrados ni almacena la fuente de verdad de sus datos.
- No constituye por sí mismo el cumplimiento regulatorio en protección de datos personales.
  La plataforma aporta los habilitadores técnicos (cifrado, trazabilidad, minimización de
  datos); la adecuación legal corresponde al cliente y su asesor.
- No expone interfaces de consulta para terceros. La interfaz web es de administración y
  monitoreo interno.

## 5. Impactos esperados

- Reducir desarrollo repetitivo mediante configuración reutilizable.
- Acotar esfuerzo y plazos según complejidad, calidad de datos y contrato de cada API; no se garantiza una duración estándar.
- Absorber por configuración los cambios que permitan los mecanismos implementados.
- Cada ejecución deja evidencia consultable: qué se solicitó, qué se recibió, qué se entregó,
  en qué cantidad en cada etapa del proceso, cuándo y con qué resultado.
- Proteger la persistencia local con cifrado activado y controles de acceso, sin confundirlo con protección automática de archivos exportados, logs o tránsito hacia proveedores.

## 6. Sistemas de referencia y evidencia

El historial documenta ensayos con los siguientes sistemas. Esta revisión documental no ejecutó nuevas pruebas ni certifica todos sus endpoints o entornos:

- GeoVictoria (control de horarios y accesos): autenticación OAuth, fechas y filtros
  dinámicos.
- Visma (legajos de empleados): APIs multi-empresa con paginación y cabeceras por tenant.
- SAP SuccessFactors (sandbox y producción): incluyendo autenticación con certificado
  digital.
- Endpoints REST concretos, incluidas puertas de enlace tipo Azure API Management; no implica compatibilidad universal.

En el lado de la entrega se encuentran verificados contra ejecuciones reales el envío por
API y la generación de archivos JSON en un directorio local, incluida la modalidad de un
archivo por ejecución con selección de contenido y cabecera de contadores. La entrega a base
de datos SQL Server está implementada y con verificación automática; falta el ensayo contra
una base de datos real de destino.

## 7. Proceso de implementación

```
 1. Relevamiento       →  sistemas a integrar, datos, destino y periodicidad
 2. Configuración      →  el proveedor arma y prueba la integración en su entorno
 3. Entrega e          →  instalación del paquete completo en el servidor del cliente;
    instalación           bootstrap de cifrado y provisión controlada de credenciales
 4. Puesta en marcha   →  verificaciones de aceptación; el servicio queda operativo
 5. Operación          →  monitoreo desde el panel; cambios de configuración sin reinstalar
```

El cliente provee: un servidor Windows en su red, acceso a las APIs de origen y destino,
y las credenciales correspondientes.

## 8. Estado del proyecto

| Aspecto | Estado |
|---|---|
| Núcleo de la plataforma (motor, panel, cifrado) | Completado y en funcionamiento |
| Integraciones de referencia (GeoVictoria, Visma, SuccessFactors) | Configuradas y probadas contra APIs reales |
| Consolidación con formato de salida y entrega a API/archivo | Completada |
| Selección de contenido entregable y archivo único por ejecución | Completada |
| Dependencias dinámicas entre sistemas | Completada |
| Entrega a base de datos SQL Server | Implementada; pendiente de ensayo contra una base de datos real |
| Pruebas automatizadas | Suite existente; los conteos de informes anteriores son evidencia histórica. No ejecutada durante esta revisión |
| Documentación funcional | Emitida (resumen y documento funcional completo) |
| Documentación técnica para desarrolladores | Emitida |
| Demo inmediata | Ejecución manual por legajo, real/simulación, con decisión de alta/modificación/omisión por configuración |
| Comparación del empleado IF16 | Identidad por legajo; comparación actual nationalId ↔ document. Agregar nombre y apellido sigue pendiente |
| Etapas siguientes | Validar la demo; diseñar después el descubrimiento automático de población y las dependencias |

---

La simulación bloquea las entregas, pero consulta APIs y modifica estado local. Desde F2.5 solo marca como simulados los pendientes del lote actual, sin consumir los de otros lotes. No es un ensayo de solo lectura.

*Referencias: [Documentación funcional](documentacion-funcional.md), [Resumen ejecutivo](resumen-ejecutivo.md) y [guion de la demo, §10 de la guía](guia-configurar-interfaz.md).*
