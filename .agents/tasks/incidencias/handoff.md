# Handoff: módulo de incidencias (IntegraRH)

Documento para retomar el trabajo desde otra sesión de Kiro. Fecha de corte: 2026-11-26.

## 1. Estado en una línea

Fase 1 del módulo de incidencias en curso en `feature/incidencias-v2`. El run `modulo-incidencias-v2` (`wf_59e3fa70bbea97f5`) sigue activo, con el paso `code-motor` trabajando en E4. Fase 2 (cierre de reproceso y reproceso automático) queda para después de terminar la fase 1.

## 2. Qué hacer al retomar

1. Comprobar si el run sigue vivo con `inspect_workflow` sobre `wf_59e3fa70bbea97f5`. Si el paso `code-motor` ya no responde, leer el estado real del worktree (sección 4) antes de decidir.
2. Revisar si E4 quedó escrito y sin compilar. El paso pidió confirmación para cambiar `IncidenciaMapping.ToString` a `"{CampoDestino}: {MotivoCodigo}"`. Esa confirmación se dio. Si una prueba existente depende del texto anterior, el paso debía reportarla y no cambiarla.
3. No avanzar sin que el usuario corra `dotnet test IntegraRH.sln` desde la raíz del worktree. Las herramientas de Kiro no pueden ejecutar la suite de forma confiable. El usuario corre la suite y hace los commits fuera de Kiro.
4. Cuando la suite pase, el usuario decide el siguiente paso del plan.

## 3. Commits de la rama `feature/incidencias-v2`

| Commit | Contenido | Suite al cerrar |
|---|---|---|
| `bdf2f7a` | M1 | 653 |
| `1bfbcda` | M2 | 655 |
| `c546e70` | M3 | 663 |
| `fa88c33` | M4 | 669 |
| `402e343` | E1 | 673 |
| `42d6b50` | E2: despacho acotado al lote y registro de `DESTINO_RECHAZADO` (6 pruebas nuevas en `IncidenciasDespachoTests.cs`) | 679 |
| `8f8fbae` | E3: modo reproceso de legajo en el orquestador | 679 |
| `f02b06b` | E4: registro de bloqueos en armado y reconciliación (incluye `IncidenciasArmadoTests.cs`, cambio de `CampoDestino` en `AusenciasF3Tests.cs` y ajuste de subcadenas de texto en pruebas de reconciliación) | 684 |

| `53a6d14` | E5 y E6 en un solo commit: E5 reproceso con filtro por legajo y tenant en izquierda (solo reproceso), registros T13, T14, T15a y T15b | 686 |
| `53a6d14` | E6: `CapturaCompleta` en `PaginationEngine`, registro de `COLECCION_VACIA` en `TemplateResolver`, códigos de motivo en `InterfaceVariableResolver`. Se ajustaron dos asserts existentes en `DynamicCollectTests.cs` a `ThrowsAny<InvalidOperationException>` (líneas 402 y 468) | 686 (pasan todas) |

Pendientes de E5 y E6 (fase 1): `IncidenciasReconcileTests.cs` (E5) queda sin escribir por decisión del usuario. Prueba de `@oreq` y pruebas de `CapturaCompleta` y causa diferida pasan a E7.

Último paso activo al cierre de este documento: E7 (idempotencia y `EstadoEjecucion`), no iniciado. El run `wf_59e3fa70bbea97f5` queda pausado en el checkpoint de E6 hasta que el usuario decida seguir.

Repositorio remoto: `https://github.com/ddeagustini/IntegraRH` (privado). Ramas subidas: `master` y `feature/incidencias-v2`.

Pendiente de decisión del usuario: el mensaje de `8f8fbae` no incluye la aclaración de que el cierre de reproceso queda para la fase 2. Solo corregir si el usuario lo pide.

Base de la rama: `dc89846` (steering en `master`). `master` está en `5c2b735` (fusión de `feature/estructuras-visma`).

## 4. Pendientes de la fase 1

- E4: registro de incidencias en todos los puntos de bloqueo (`ReconcileTransform.cs` rama ENQUEUE, `StagingToJsonTransform.cs` bloque de errores ~línea 179, `EntidadJsonBuilder.cs`, `ValidarObligatorios` que pasa a devolver `IReadOnlyList<IncidenciaMapping>`).
- E5 y E6: `Orchestrator`/`PaginationEngine`/`ReconcileTransform`. E6 asigna `CapturaCompleta` en `PaginationEngine`, requisito de H1 de la ingesta.
- E7: idempotencia y `EstadoEjecucion`.
- W1 a W3: páginas de incidencias en Web (listado agrupado, detalle, resolución solo en modo desarrollo con `ModoDevGuard`). No tocar `Catalogos.razor`. La interfaz 16 no se modifica.
- Aplicar R5-2, R5-6, R5-7 y R5-9 del diseño: botón "Crear equivalencia" solo si `CampoLogico` no es nulo; un campo obligatorio con equivalencia faltante produce una sola incidencia; `VariableNoDisponibleException` en Engine; legajo canónico = `CampoLegajo` de staging con Trim.
- Verificación final en copia de la base (A1) antes de tocar `deploy`.

Archivos de tarea del diseño: `.agents\tasks\incidencias\` (`design.md`, `design-review.json`, `design-review.md`, `plan.md`, `verification.md`).

## 5. Fase 2 (después de la fase 1)

- Cierre de reproceso: `AplicarCierreReprocesoAsync`. Quedó pendiente en E3 porque pertenece a esta fase. Sin él, las corridas de reproceso no cierran incidencias.
- Reproceso automático: `SolicitarReprocesoLegajoAsync`, `CancelarReprocesoPendienteAsync`, `TriggerInterfaceGuardadoAsync`, `PENDIENTE_VENTANA`.
- Decisiones: A5, reproceso real deshabilitado hasta probar el filtro por tenant. A13, el disparo manual no debe pisar otros parámetros.
- Probar el filtro por tenant y el reproceso primero en copia de la base (A1), no en `deploy`.
- Riesgo a tener en cuenta: R5-1 (filtro de tenant a la izquierda de Reconcile) cambia envíos reales. Ya se acotó el alcance en fase 1; en fase 2 requiere prueba en copia.

## 6. Decisiones de negocio abiertas

- Área de personal (`employmentType` U4, "Personal asalariado"): sin equivalencia. El paso 28 y la fila `PENDIENTE` de `Config_EstructurasDominio` están con `EsActivo=0` en la base de prueba.
- Situación de revista 4597: sin código en destino.
- Contrato del legajo 10000002: sin valor en SuccessFactors.
- Convenio: fuera de alcance por ahora.
- Tabla de equivalencias de `Catalogos.razor`: no tocar.

## 7. Estructuras Visma (ya en `master`)

- Interfaz nueva IF_ESTRUCTURAS, InterfaceID 20. Sin el paso 9 (snapshot de Visma endpoint 53). Está con `EsActivo=0`.
- Interfaz 19 (catálogo de estructuras): sin incremental, `ModoIncremental=0`. Frecuencia 2099; `ProximaEjecucion` vencida 2026-11-26 18:00, anotado.
- Header de tenant por paso: columna `Config_InterfaceSteps.TenantHeaderNombre`. Pasos 25 a 28 con `TenantId='3710'`.
- Escritura Visma: clave compuesta (idTypeStructure, startDate). POST si no existe, PUT con id de asignación si cambia, sin cambio si es igual. Motivo alta `idReasonType 2`, modificación `idReasonType 3`.
- Fecha vacía: bloquear el envío, nunca inventar fecha.
- Lotes de prueba en simulación: 811 (10000003 completado), 812 (10000004 completado), 813 (10000002 completado con 5 bloqueos).

## 8. Base de datos y ejecución

- Base de trabajo plana: `C:\Proyectos\IntegraRH\deploy\engine-alta\integrarh.db`. La base cifrada respaldada como `integrarh.db.cifrado.bak` (con `-wal` y `-shm`). Copia de migración: `integrarh.db.plain.bak`.
- `deploy\engine-alta\appsettings.json`: `"DatabasePath":"integrarh.db","CifradoEnReposo":false`. Lanzar el engine siempre desde `deploy`. Con el worktree como directorio de trabajo, la base se migró a SQLCipher.
- Respaldo previo a la fase: `C:\Proyectos\IntegraRH\deploy\respaldo-incidencias-2026-11-26`.
- Cifrar la base solo cuando el usuario avise que se entrega al cliente.
- CLI de SQLite: `C:\Proyectos\API Integrator\NexFlowIT\sqlite3.exe`. Usar `-readonly` para consultas, y `-list` o `-csv` según la regla de PowerShell.
- Simulación obligatoria para cualquier prueba con legajos (regla `testeo-simulacion`). Una ejecución en simulación no entrega datos al destino, pero consulta las APIs de origen y puede modificar staging, hash y checkpoint.

## 9. Reglas que aplican

- `.kiro\steering\comandos-powershell.md`: lógica compleja en `.ps1` escrito en `$env:TEMP`, salida a archivo y lectura con `read_file`, dos fallos seguidos del mismo tipo significan detenerse.
- Workflows: el paso `code-motor` no tiene terminal confiable. Las pruebas las corre el usuario.

## 10. Limpieza pendiente

- Archivos temporales en `$env:TEMP`: `incid_test.ps1`, `incid_test_sum.txt`, `incid_test_out.txt`, `incid_info.ps1`, `plan_probe.ps1`, `rv_probe.ps1`, `rv_files.txt`, `rv_lines.txt`, `rv_git.txt`, `s1.txt` a `s4.txt`, `merge_estructuras.ps1`, `prep_incidencias.ps1`, `sf_pos.ps1`, `sf_q*.ps1`, `off20*.sql`, `run*.sql`, `act20*.sql`.
- Worktree viejo `C:\Proyectos\IntegraRH\.worktrees\incidencias` y rama `feature/incidencias` (sin commits propios). Siguen bloqueados por un `git worktree remove` colgado. Eliminar solo cuando se libere el bloqueo; no forzar la eliminación.

## 11. Referencias de datos de prueba

- Legajo 10000002: Visma idEmployee 2261. Bloqueos: situación 4597 sin equivalencia, régimen sin equivalencia, contrato pendiente.
- Legajo 10000003: Visma idEmployee 2258, puesto 3001144.
- Legajo 10000004: no existe en Visma. Datos de SuccessFactors verificados.
- SuccessFactors: AuthID 4, BASIC, `https://apisalesdemo8.successfactors.com/odata/v2/`.
- Visma: AuthID 6, header `X-RAET-Tenant-Id` (`X-Tenant-Id` da 401). Tenant de prueba 3710.
- Endpoints de escritura: `POST`/`PUT https://apim.vismalatam.com/organization/api/employee-attributes`.
- Motivos de tipo: `https://apim.vismalatam.com/globalconfiguration/api/1/motive-types`.

## 12. Dónde está cada cosa

- Código de estructuras: `src\IntegraRH.Engine\Orchestration\EstructurasVismaTransform.cs`, `EstructurasReconciliacion.cs`; `src\IntegraRH.Core\Models\EstructuraConfig.cs`.
- Código de incidencias: `src\IntegraRH.Core\Enums\MotivoIncidencia.cs`, `src\IntegraRH.Core\Models\IncidenciaReglas.cs`, `src\IntegraRH.Data\Repositories\SqliteRepository.Incidencias.cs`, `src\IntegraRH.Engine\Orchestration\IncidenciaRegistrador.cs`.
- Pruebas de incidencias: `tests\IntegraRH.Data.Tests\IncidenciasRegistroTests.cs`, `IncidenciasResolucionTests.cs`, `IncidenciasReglasTests.cs`, `IncidenciasEsquemaCopiasTests.cs`, `IncidenciasDespachoTests.cs`.
- Migración: `database\migrate_estructuras_visma.sql`. Esquema: `src\IntegraRH.Data\Migrations\schema_sqlite.sql` y `database\schema_sqlite.sql`.
- Prueba de paralelismo que fluctúa: `tests\IntegraRH.Data.Tests\GuardasParalelismoTests.cs`. Falló una vez por tiempo y pasó en la corrida siguiente.
