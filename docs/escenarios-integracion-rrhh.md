# Escenarios de integración RR.HH. — SAP SuccessFactors → Visma (por sub-recurso)

> **Propósito:** extender el análisis de alta/modificación del **empleado core** (documentado en
> [`contexto-alta-empleados.md`](contexto-alta-empleados.md)) al **catálogo completo de APIs de empleado
> de Visma**. Define cómo se descompone cada escenario en **interfaces**, cómo se **encadenan los pasos**
> y qué **casos especiales** impone el catálogo.
>
> **Estado:** ANÁLISIS con **supuestos a confirmar**, revisado el 17/11/2026 para IntegraRH — Integration Manager, producto de BlatoRH. No es un contrato cerrado ni evidencia de nuevas pruebas. `Reconcile` implementa C1–C7 con los límites indicados abajo; C8–C16 son escenarios conceptuales, no ramas adicionales. Las variables/políticas F3 se aplicaron al aislado el 17/11/2026, después del ensayo en copia; **el despliegue no valida estos escenarios ni equivale a UAT**. Las demás referencias de configuración conservan el relevamiento del 12/11. Estado de la aplicación y capturas propias en el manual técnico §3.8.4. La adaptación posterior de IF16 a 24 pasos se registra en §3.8.5; tampoco acredita estos escenarios de extremo a extremo.
>
> **Referencias:** primitiva y decisiones de la categoría core en
> [`contexto-alta-empleados.md`](contexto-alta-empleados.md) (§5 matriz, §5.4 Opción A, §7 contrato de alta).
> Configuración paso a paso de una interface: [`guia-configurar-interfaz.md`](guia-configurar-interfaz.md).
> Transformaciones y pasos: [`documentacion-tecnica.md`](documentacion-tecnica.md).

---

## 1. Supuestos adoptados (confirmar o revertir)

Los siguientes supuestos pertenecen al análisis inicial. **Configuración de referencia relevada el 12/11/2026:** IF16 agrupa empleado, familiares, domicilio y documento en cuatro reconciliaciones dentro de una interfaz. La demo inmediata es manual por legajo; nombre/apellido del empleado aún deben incorporarse a la lista comparada. La población automática queda para una fase posterior.

1. **Fase 1 = Employee-core + Address + Contacts (teléfono/email).** Cubren los escenarios de ejemplo
   (alta de empleado, domicilio, segundo apellido). El resto del catálogo (Organization, Education,
   Family, Documents, Notes, WorkElements) va en fase 2.
2. **Offboarding propuesto, no implementado como C4→ENQUEUE.** C4 solo registra NO-TOCAR. Una baja requiere una señal de negocio autoritativa y diseño específico; la ausencia en un snapshot filtrado no es esa señal.
3. **Alta de email** ocurre vía `POST Creación de datos de contacto` (o dentro del alta del colaborador);
   `PUT Edición de Emails` cubre la modificación. No hay `POST` propio de email en el catálogo.
4. **Acciones especiales** (`Actualización número de legajo`, `Reporta A`, `Reincorporación`) **no** son
   create/update genérico: se dejan para **fase 2** como interfaces dedicadas con `Filtro` por condición.
5. **La identidad depende de la reconciliación.** IF8 histórica usa documento; IF16 empleado usa `personIdExternal ↔ fileNumber` (legajo). La lista de atributos comparados es independiente: hoy `nationalId ↔ document` para ese empleado. Tanto documentos como legajos mutables requieren tratamiento de cambios de identidad.

---

## 2. El catálogo de Visma (referencia de verbos)

Unidad natural = **sub-recurso**, cada uno con sus verbos. Esto es lo que **fuerza** la descomposición:
no existe un "upsert" combinado del empleado.

| Colección | Lectura (snapshot derecha) | Alta | Modificación | Notas |
|---|---|---|---|---|
| **Employee** | Consulta de Colaboradores | POST Alta | PUT Modificación | + lifecycle: PUT Baja, POST Reincorporación, PUT legajo, PATCH Reporta A |
| **Address** | Consulta Domicilios | POST Alta | PUT Modificación | limpio (alta+modif) |
| **Contacts (tel)** | Consulta teléfonos | POST Creación | PUT Modificación | limpio |
| **Contacts (email)** | Consulta Email | *(sin POST)* | PUT Edición | alta por "Creación de datos de contacto" (supuesto §1.3) |
| **Contacts (emergencia)** | Contactos de emergencia | POST Creación | PUT Modificación | limpio |
| **Organization** | Consulta Estructuras | POST Alta | PUT Modificación | + PUT Asociación Modelo Organizacional |
| **Education** | Consulta Estudios / Nivel | POST Alta Estudios | PUT Actualización Nivel | dos GET/verbos |
| **Family** | Consulta Familiares | POST Alta (EP37) | PUT Modificación (EP38 configurado) | entrega real por IF16 no verificada en el relevamiento previo; §8 |
| **Documents** | Consulta documentos | POST Alta | PUT Modificación | limpio |
| **Notes** | Consulta notas | POST Alta | PUT Modificación | limpio |
| **WorkElements** | Consulta elementos de trabajo | POST Creación | PUT Modificación | limpio |
| **Health** | Consulta controles médicos | *(solo lectura)* | — | dominio read, fuera del pipeline de escritura |
| **Absences & holidays** | varios GET + POST saldos | — | — | mayormente lectura; dominio aparte |

> **Liquidación de sueldo** es un dominio **separado** (otras APIs), no entra en este catálogo de empleado.

---

## 3. Principio rector: una reconciliación por subrecurso

Cada subrecurso necesita su propia identidad, snapshot, campos comparados y acciones. Puede vivir en una interfaz independiente **o en varios pasos de una misma interfaz**, como IF16. Cada reconciliación puede tener dos pasos `OUTBOUND_API` (uno por destino), siguiendo el enrutamiento de la Opción A:

- `C1` (en SAP, no en Visma) → `ENQUEUE` al endpoint **POST alta**.
- `C3` (en ambos, campos comparados difieren) → `ENQUEUE` al endpoint **PUT modificación**.
- `C2` (en ambos, sin cambio) → `SKIP`.
- `C4` (en Visma, no visto en el conjunto izquierdo procesado) → registro NO-TOCAR, sin encolado de baja.

**Por qué una interfaz por categoría y no una por campo:** el `PUT` de Visma es **por sub-recurso**
(domicilios, emails, estructuras…), no por campo. Un cambio de "segundo apellido" cae en el `PUT
Modificación` del **Employee-core**; un cambio de "domicilio" cae en el `PUT Modificación` de **Address**.
La unidad de reconciliación se corresponde con el subrecurso; no obliga a crear una interfaz por cada uno.

**Múltiples reconciliaciones:** una sola reconciliación no debe mezclar snapshots o listas comparadas de distintos recursos. El paso selecciona `ReconciliacionID`, permitiendo que una interfaz complete varios ciclos inbound → snapshot → classify → outbound.

---

## 4. Mapeo escenario → mecanismo

| Escenario del usuario | Interfaz | Mecanismo |
|---|---|---|
| Alta de empleados nuevos | Employee-core | `C1`→POST Alta |
| Modificación de domicilio | Address | `C3`→PUT Modif. Domicilios |
| Modificación de segundo apellido | Employee-core | Propuesta: agregar el par correspondiente a `Config_ReconciliacionCampos` y validar el PUT. No está habilitada por el solo mapping del payload |
| Datos de distintas APIs (nombre + doc + fecha) | Employee-core | consolidación N:1 por `EsClaveConsolidacion` + `{{collect:<ep>:<campo>}}` entre inbounds |
| Cambios que van a APIs específicas de Visma | la categoría correspondiente | la reconciliación de cada categoría enruta al `PUT` configurado |
| Orden de ejecución / encadenamiento | — | §6 (dentro de la interfaz) y §7 (entre interfaces) |

---

## 5. Matriz C-código → verbo Visma

Clasificaciones implementadas y una propuesta de ciclo de vida; no interpretar el catálogo conceptual C1–C16 como implementación completa:

| Clase | Situación | Destino Visma (default) |
|---|---|---|
| `C1` | nuevo en origen, ausente en destino | **POST alta** |
| `C2` | existe e igual | **SKIP** |
| `C3` | existe, campos comparados difieren | **PUT modificación** |
| `C4` | clave derecha no vista desde izquierda | Solo ledger **NO-TOCAR**; no equivale a baja |
| `C5` | clave null/vacía en origen | **CUARENTENA** (nunca alta) |
| `C6` | derecha sin claves útiles, incluso si contiene filas | Política explícita; sin acción configurada y con candidatos falla antes de encolar. No prueba ausencia del padre |
| `C7` | clave ambigua (match >1) | **CUARENTENA** + log |
| `C13` (conceptual) | inactivo en destino (`active=false`) | Reactivación propuesta; no existe una rama C13 en el clasificador actual |

C8–C16 documentan riesgos de consolidación, normalización, identidad, consistencia y fallos parciales. El sellado de un código SAP es una propuesta, no una garantía implementada.

La comparación C2/C3 usa los pares activos y su `Normalizacion` explícita, con comparación Ordinal; sin normalización configurada aplica Trim. Las conversiones del payload no se heredan en esa comparación. C3 construye el payload completo. Las filas sin clave de consolidación pueden excluirse antes de llegar a C5.

---

## 6. Encadenamiento de pasos dentro de una interfaz

Flujo genérico por categoría (los `OrdenPaso` suben de 1 en 1):

```
1..N  INBOUND_API   (fuentes SAP de la categoría; si son varias, se encadenan con {{collect:<ep>:<campo>}})
N+1   INBOUND_API   (snapshot Visma "Consulta ..." = derecha de la reconciliación)  ← SIEMPRE antes del Reconcile
N+2   CONSOLIDATE_TRANSFORM  TransformHandler='Reconcile'  (clasifica y encola)
N+3   OUTBOUND_API  → endpoint POST alta   (drena C1)
N+4   OUTBOUND_API  → endpoint PUT modif   (drena C3; puede nacer EsActivo=0 hasta tener el contrato)
```

Puntos de orden verificados en el motor:
- El **snapshot de Visma debe leerse en la misma corrida, antes del `Reconcile`**, porque la derecha se
  reconstruye desde `Staging_GenericData` del lote actual (no del lote pasado).
- Cada paso `OUTBOUND_API` **drena exactamente un** `EndpointID_Outbound`; por eso alta y modif son
  **pasos separados** aunque salgan de la misma clasificación. En REAL, la consulta de pendientes es por destino y puede entregar elementos anteriores de otros lotes/interfaces. Desde F2.5, SIMULACIÓN procesa únicamente la cola del lote actual, sin entregas outbound.
- `C1` y `C3` son **mutuamente excluyentes en una misma clasificación** por entidad y reconciliación. Esto no excluye acciones de otras reconciliaciones ni pendientes anteriores en la cola compartida; no garantiza ausencia de carreras entre corridas.

---

## 7. Precedencia entre interfaces (empleados nuevos)

Los subrecursos necesitan un empleado padre y sus IDs Visma resueltos. Un snapshot de domicilios vacío puede corresponder a un empleado existente sin domicilios: **C6 no verifica la existencia del padre**.

IF16 encadena recursos dentro de la misma interfaz. F3 reemplaza las convenciones EP16/EP21 por variables declaradas en `Config_InterfaceVariables`: `{{var:nombre}}` y alias configurables `{{idPerson}}`/`{{idEmployee}}`. El snapshot debe pertenecer a la interfaz/lote actuales, endpoint, tenant exacto y correlación. Cero filas deja el ID pendiente; múltiples filas son ambiguas aunque tengan el mismo ID.

La configuración actual de IF_LEGAJO conserva ep16 y `idPersonInicial` para la clasificación/modificación del empleado. Después de las salidas 7/8, el nuevo paso 9 consulta ep53: los hijos usan `idPerson` e `idEmployee` de ese snapshot posterior, sin fallback en las tres variables. ep53 conserva la consulta paginada del tenant completo; la correlación por `fileNumber`/`empleado` es local. Son 24 pasos, sin recuperar IDs históricos ni modificar el Engine.

La adaptación pasó 20 comprobaciones locales en copia y se aplicó sin HTTP ni nuevas corridas, preservando IF16 activa y su agenda. El usuario había ejecutado la SIMULACIÓN 786 con 23 pasos; no acredita el recorrido integral. En SIMULACIÓN no se crea el empleado: la lectura posterior puede seguir sin IDs y dejar operaciones OMITIDAS. En REAL también puede haber visibilidad tardía, sin espera/reintentos nuevos. Ver [IF_LEGAJO paso a paso](if-legajo-paso-a-paso.md) y [registro técnico](documentacion-tecnica.md#385-adaptación-if16-con-snapshot-posterior).

Para interfaces separadas, una cadencia más frecuente no garantiza precedencia. Los estados PENDIENTE/REINTENTO pueden volver a drenarse; ERROR requiere intervención y no se resuelve automáticamente por una nueva corrida. No hay garantía de entrega exactly-once.

En las rutas del motor que informan el lote actual, `collect` queda acotado a ese lote y no recicla valores anteriores cuando el origen está vacío. Los consumidores legacy sin ese contexto conservan el último lote con datos por endpoint; `@alta` puede usar un alta anterior. La población múltiple requiere correlacionar cada padre con sus hijos y no se habilita retirando el filtro del legajo. El sellado SAP y una política para cambios de identidad siguen siendo decisiones a diseñar.

---

## 8. Casos especiales que impone el catálogo

1. **Family:** existen POST EP37 y PUT EP38 en la configuración. El PUT necesita validación de IDs propios y contrato; no se acreditó una entrega real por IF16 en el relevamiento previo. Su identidad por nombre/apellido es mutable: cambiarlos puede convertirse en una supuesta alta, no necesariamente C3.
2. **Email — `GET`+`PUT` sin `POST`:** la alta de email no es un endpoint propio. Supuesto §1.3: se crea vía
   `POST Creación de datos de contacto` o dentro del alta del colaborador. Si no hay alta propia, la acción
   `C1` de esa interfaz queda `SKIP` y solo vive el `C3` (`PUT Edición`).
3. **Acciones de ciclo de vida (fase 2):** `Baja`, `Reincorporación`, `Actualización de legajo`, `Reporta A`
   **no** son create/update. Son **condiciones** → interfaz dedicada con `Filtro` que seleccione el conjunto
   (p. ej. "empleado con `terminationDate` poblada" → `PUT Baja`; "el `manager` cambió" → `PATCH Reporta A`),
   o un `ITransformStep` custom que dispare el verbo específico.
   - **Baja:** requiere diseño específico y señal de negocio validada. C4 es solo observabilidad NO-TOCAR; cambiar su acción no implementa el encolado de bajas.
   - **Cambio de legajo:** IF16 lo usa como identidad. Su modificación requiere una estrategia de correlación y una acción especial; no debe tratarse como un cambio ordinario de atributo.
4. **Dominios read-only:** `Health` y `Absences & holidays` (mayormente `GET`) **no** son del pipeline de
   escritura SSFF→Visma. Son o **fuente** (traer ausencias a otro destino) o reporting. La **liquidación de
   sueldo** es un dominio aparte (otras APIs), fase independiente.

---

## 9. Roadmap por fases

> Propuesta original, no estado actual ni compromiso de entrega. IF16 ya incluye familiares y documentos. La prioridad acordada es la demo manual y validar nombre/apellido del empleado; después, descubrimiento automático. Las referencias a baja C4 y reactivación C13 siguientes son conceptos pendientes de diseño, no rutas disponibles.

- **Fase 1:** Employee-core (alta `C1` + modif `C3`, incluye apellidos), Address (domicilios), Contacts
  (teléfono; email según §8.2). Cada uno: interface `Reconcile` con POST/PUT.
- **Fase 2:** Organization, Education, Documents, Notes, WorkElements, Family (alta y modificación por validar). Acciones de ciclo
  de vida: Baja (`C4` con guardia), Reincorporación (`C13`), legajo, Reporta A.
- **Fase 3:** dominios read (Absences/Health) si se traen como fuente; liquidación de sueldo (otro catálogo).

---

## 10. Riesgos y pendientes heredados

- **Reverse-sweep:** no inferir bajas desde un origen filtrado. El motor actual no encola C4; una extensión debe diseñarse y validarse por separado.
- **Nulls obligatorios (riesgo histórico y resguardo actual):** los errores descritos en [`contexto-alta-empleados.md`](contexto-alta-empleados.md) §8.3.6 son evidencia anterior. El código actual valida `EsObligatorio` sobre el JSON final y F3 añade `ExigirEquivalencia`/`TratamientoVacio` por mapping. Una entidad inválida se excluye sin impedir las válidas. Los defaults conservan LEGACY: revisar configuración efectiva y contrato; la guardia no detecta por sí sola toda exigencia de Visma. El bloqueo de payload no es C5, que clasifica una clave de correlación vacía.
- **Traducciones de empleado:** la migración F3 ensayada bloquea nacionalidad vacía/desconocida, sin asignar Argentina ni SIN DATOS ficticio; país de nacimiento vacío usa la equivalencia explícita SIN DATOS. Un código informado desconocido bloquea. No modifica comparaciones, familiares ni históricos, y no fuerza salida para C2. La aplicación al aislado está completada y el legajo `10000002` tiene la SIMULACIÓN 786 revisada; la prueba REAL integral sigue pendiente. Las consultas SSFF de familiares/domicilio devolvieron cero filas: agregar el snapshot posterior no crea esos datos ni valida las constantes de negocio.
- **Costo del snapshot (`C14`):** cada categoría re-lee su consulta de Visma por corrida; IF16 agrega ahora otra lectura paginada del tenant completo después de las salidas del empleado. Dimensionar la cadencia.
- **Sin UI de reconciliación:** `Config_Reconciliaciones/Acciones/Campos` hoy se siembran por SQL
  ([`contexto-alta-empleados.md`](contexto-alta-empleados.md) §8.3.1).

---

## 11. Referencias cruzadas

- Categoría core, matriz C1–C16, Opción A, contrato de alta, E2E verificado:
  [`contexto-alta-empleados.md`](contexto-alta-empleados.md)
- Cómo configurar una interface paso a paso: [`guia-configurar-interfaz.md`](guia-configurar-interfaz.md)
- Transformaciones, pasos y orquestación: [`documentacion-tecnica.md`](documentacion-tecnica.md)
