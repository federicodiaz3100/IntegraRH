# IntegraRH — Resumen Ejecutivo

**Documento de presentación — revisión 12/11/2026**
**Integra·RH — Integration Manager. Un producto de BlatoRH.**
**Alcance:** explicar qué es el proyecto, qué resuelve, qué incluye y qué queda fuera de su
alcance. Dirigido a gestión; sin detalle técnico.

---

## 1. El problema que abordamos

Las empresas operan hoy con múltiples sistemas de información —control de horarios, legajos de
empleados, haberes, gateos— que **no conversan entre sí**. Integrarlos requiere, caso a caso,
desarrollo de software a medida: escribir código para cada API, gestionar sus contraseñas y
tokens, manejar errores, volver a desarrollar cuando el proveedor cambia una interfaz, y
soportar todo ello durante años.

El resultado típico: integraciones frágiles, costosas de mantener, invisibles para el negocio
y con datos personales circulando por archivos y scripts sin protección.

## 2. La propuesta

**IntegraRH es una plataforma configurable para integrar sistemas de recursos humanos.** Un especialista define, desde una interfaz web, qué sistemas
consultar, qué datos extraer, cómo combinarlos y dónde entregarlos. Un motor ejecutivo
automatiza la ejecución: llama a las APIs, recorre sus páginas, filtra lo que cambió,
consolida la información y la entrega al destino, de forma programada y monitoreada.

Se instala localmente como motor de ejecución y panel Web opcional, con SQLite y cifrado SQLCipher configurable. Puede ejecutar flujos programados cuando su selección de población y dependencias están definidas; sigue dependiendo de las APIs externas. Nuevos contratos pueden requerir desarrollo además de configuración.

## 3. Alcance funcional — qué incluye la solución

| Pilar | Qué significa en la práctica |
|---|---|
| **Integración por configuración** | Permite reutilizar mecanismos de conexión, mapeo y orquestación. La compatibilidad de cada contrato se releva y valida. |
| **Conectividad amplia** | Autenticación básica, por clave de API, OAuth 2.0 y OAuth con certificado digital (SAP SuccessFactors). Cada API debe evaluarse contra los mecanismos soportados. |
| **Extracción robusta** | Recorrido automático de APIs paginadas, reintentos ante errores transitorios, y trazabilidad de cada llamada HTTP realizada. |
| **Detección incremental** | Claves y hash evitan insertar nuevamente en staging los valores de origen que no cambiaron. No sustituye la comparación contra destino ni acredita una entrega exitosa. |
| **Dependencias inteligentes** | Una integración puede consultar primero un sistema para decidir qué pedirle al segundo (ej.: tomar la lista de empleados choferes de RR.HH. y con ella consultar sus fichadas), con filtros configurables. |
| **Consolidación de datos** | Combina información de varios sistemas en un único documento por empleado/entidad, con el formato de salida exacto que el destino requiere. Puede entregar un documento por entidad o un único archivo por ejecución, y filtrar qué entidades se entregan sin programar. |
| **Entrega flexible** | Los datos integrados se entregan por API al sistema destino, como archivos JSON en un directorio local o mediante alta/actualización (UPSERT) en tablas de SQL Server — con cola y reintentos limitados. Los errores agotados requieren análisis y recuperación autorizada; el panel no permite reencolarlos. |
| **Multi-empresa** | Gestiona tenants operativos, autenticaciones e indicadores. No constituye aislamiento completo entre clientes de un SaaS. |
| **Monitoreo y auditoría** | Panel de control con estado de cada ejecución y el **rastro completo de cada una**: qué paso hizo, cuántos registros entraron, cuántos salieron y cuántos se descartaron, con las páginas HTTP llamadas, los datos extraídos, los documentos generados (descargables) y el resultado de cada entrega. La consulta posterior depende de la retención; incluye exportación a CSV. |
| **Seguridad y privacidad** | SQLCipher cuando está habilitado, clave protegida por Windows y provisión cifrada de credenciales. El modo Cliente restringe staging/payloads; respuestas, errores y logs pueden contener datos personales y requieren controles adicionales. |
| **Implementación autónoma** | Se instala como servicio de Windows en el servidor del cliente. El proveedor prepara la integración en su entorno y la entrega; los cambios de configuración no requieren reinstalar. |
| **Mantenimiento incorporado** | Refresco automático de tokens, depuración de archivos de salida por antigüedad y purga del histórico con vista previa de impacto. |

**Reconciliación:** la identidad entre sistemas es distinta de los campos comparados. Según su configuración, el motor determina alta, modificación u omisión y genera el payload correspondiente. La programación decide cuándo ejecutar, no selecciona por sí sola qué empleados consultar.

## 4. Fuera de alcance — qué NO es ni hace (por ahora)

Definir los límites evita expectativas incorrectas:

- **No es una plataforma en la nube (SaaS/iPaaS).** Es software de instalación local en el
  servidor del cliente. Sí consulta y entrega datos a sistemas externos según los endpoints configurados; permisos, contratos y tratamiento de esos datos deben acordarse.
- **No es una herramienta de Business Intelligence ni un ETL masivo.** Su objetivo es
  integrar información operativa entre sistemas (miles a decenas de miles de registros por
  ejecución), no data warehouses ni analítica de grandes volúmenes.
- **No transforma datos con reglas de negocio complejas.** La consolidación combina y da forma;
  no calcula haberes, ni aplica lógicas de liquidación — eso sigue perteneciendo a los
  sistemas de origen y destino. Las reglas que ofrece son de **selección y forma**: qué campos
  salen, con qué estructura y qué entidades se entregan.
- **No reemplaza a los sistemas integrados.** No almacena la "fuente de la verdad": mueve y
  combina datos entre sistemas que siguen siendo los dueños de su información.
- **El cumplimiento regulatorio no lo otorga el producto.** IntegraRH aporta el habilitador
  técnico (cifrado, trazabilidad, minimización de datos); la adecuación legal (por ejemplo, a
  la ley de protección de datos personales) es responsabilidad del cliente con su asesor.
- **No expone APIs de consulta para terceros.** La interfaz es de administración y
  monitoreo interno.

## 5. Beneficios esperados para el negocio

1. **Reutilización** de conexiones, mappings y flujos para reducir desarrollo repetitivo.
2. **Agilidad** en integraciones compatibles; plazos sujetos a contratos, calidad de datos y pruebas.
3. **Mantenimiento centralizado** de configuración y trazas; cambios de proveedores pueden requerir código.
4. **Confianza y auditoría**: cada ejecución deja evidencia consultable (qué se pidió, qué se
   recibió, qué se entregó, cuándo y con qué resultado).
5. **Protección en reposo** con SQLCipher habilitado, clave protegida y controles de acceso. Logs, exportaciones y transporte a sistemas externos requieren protección adicional.

## 6. Sistemas de referencia

El proyecto incluye configuración, mecanismos y evidencia histórica de casos con:

- **GeoVictoria** (control de horarios/accesos) — APIs OAuth con fechas y filtros dinámicos.
- **Visma** (legajos de empleados) — APIs multi-empresa con paginación y cabeceras por tenant.
- **SAP SuccessFactors** — extracción OData y soporte de autenticación con certificado para contratos que lo requieran.
- Gateways como Azure API Management, según configuración.

Esta revisión documental no volvió a ejecutar estos contratos ni certifica todos los endpoints, entornos o combinaciones.

La evidencia histórica de **entrega** incluye ensayos de envío por API y generación de archivos JSON en disco — incluida la modalidad de un único archivo por ejecución
con filtro de contenido y cabecera de conciliación.

## 7. Cómo es una implementación

```
 1. Relevamiento       →  qué sistemas integrar, qué datos, qué destino, qué periodicidad
 2. Configuración      →  el proveedor arma y prueba la integración en su entorno
 3. Entrega e          →  instalación del paquete en el servidor del cliente;
    instalación           con cifrado habilitado, recibe credenciales en el
                          primer arranque, de forma segura
 4. Puesta en marcha   →  verificaciones de aceptación; el servicio queda autónomo
 5. Operación          →  monitoreo desde el panel; cambios de configuración sin reinstalar
```

La instalación requiere Windows compatible, recursos del paquete, permisos y conectividad a las APIs. También deben acordarse credenciales, protección Web, respaldo, retención y aceptación funcional.

## 8. Estado actual del proyecto

Capacidad implementada no equivale a validación de cada contrato. Los estados «probado» de la tabla remiten a evidencia histórica, no a ensayos de esta revisión. La simulación evita entregas outbound, pero consulta APIs y persiste datos locales; no debe presentarse como ejecución sin efectos.

| Aspecto | Estado |
|---|---|
| Núcleo de la plataforma (motor + panel + cifrado) | **Completado y en funcionamiento** |
| Integraciones de referencia (GeoVictoria, Visma, SuccessFactors) | **Configuradas y probadas contra APIs reales** |
| Consolidación con formato de salida y entrega a API/archivo | **Completada y probada contra APIs reales** |
| Encadenamiento dinámico entre sistemas (dependencias entre APIs) | **Completado** |
| Filtro de entrega, un archivo por ejecución y rastro de pipeline por ejecución | **Completado** |
| Entrega a base de datos SQL Server (alta/actualización por clave) | **Implementada; pendiente de validación end-to-end contra una base de datos real** |
| Suite de pruebas automatizadas | Disponible; no ejecutada nuevamente en esta revisión documental |
| Documentación funcional | **Emitida (este resumen + documento funcional completo)** |
| Documentación técnica para desarrolladores | **Emitida** |
| Demo actual SSFF → Visma | Ejecución manual por legajo; la interfaz decide la acción |
| Comparación del empleado IF16 | Identidad por legajo; compara documento. Nombre/apellido aún pendientes de incorporación y validación |
| Próximos hitos | Validar ampliación de comparaciones y payload completo; posteriormente definir descubrimiento automático general |

---

*Documento generado para presentación gerencial. El detalle completo de capacidades está en la
"Documentación Funcional de IntegraRH" (documento aparte).*
