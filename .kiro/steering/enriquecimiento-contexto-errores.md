# Enriquecimiento de Contexto de Errores - Decisiones de Diseño

**Fecha:** 2026-12-14
**Estado:** EN_IMPLEMENTACION (Opción B - Lazy-load)
**Responsables:** Usuario, Kiro
**Próxima Revisión:** Después de testeos (1-2 semanas)

---

## Problema Identificado

El sistema captura errores (TRANSFORM_FALLO, INBOUND_FALLO, etc.) pero **sin contexto accionable** para resolver el problema:

- ❌ Se sabe QUE falló (tipo de error, mensaje)
- ❌ Se sabe DÓNDE falló (paso, lote, endpoint)
- ❌ **NO se sabe QUÉ HACER para corregirlo**

Ejemplo:
```
Error #25: TRANSFORM_FALLO paso 290
DetalleError: "[Estructuras] Lectura fallida en endpoint 58"
→ ¿Qué está mal en la configuración? ¿Qué datos intentó procesar?
→ ¿Cuál debería ser el resultado?
```

---

## Solución Requerida

**Capturar datos accionables** para que el operador pueda:
1. Ver configuración actual vs esperada
2. Comparar datos de entrada vs salida
3. Identificar reglas de validación específicas que fallaron
4. Tomar decisiones: reintentar, editar config, escalar

---

## Decisión: OPCIÓN B - Lazy-Load API

### Resumen de Opciones Evaluadas

| Aspecto | Opción A (Todo en BD) | Opción B (Lazy-load) |
|--------|----------------------|---------------------|
| **Ubicación de datos** | Columnas en Log_ErrorDiagnostico | BD + Endpoints API |
| **Tamaño de BD** | Grande (ContextoAtajo_JSON denso) | Compacta (referencias) |
| **Velocidad UI** | Rápida (cero latencia) | Media (1 query por sección) |
| **Complejidad inicial** | Alta (capturar TODO en Orchestrator) | Media (endpoints + UI) |
| **Flexibilidad** | Baja (todo o nada) | Alta (lazy-load) |
| **Tiempo implementación** | 6-8h | 8-10h |
| **Reversibilidad A←B** | ✅ Fácil (2-3h) | ❌ Difícil (6-8h) |
| **Reversibilidad B←A** | ❌ Muy difícil | ✅ Trivial |

**→ ELEGIDA: Opción B**

### Justificación

1. **Reversibilidad**
   - Si B no funciona → migrar a A es rápido (2-3h)
   - Si A no funciona → migrar a B es complejo (6-8h)
   - Elegir B ahora = máxima flexibilidad futura

2. **Aprendizaje**
   - Implementar B = entender qué datos son realmente útiles
   - En 1-2 semanas de testeos, clarificamos si necesitamos TODO en BD o no
   - Decisión informada, no especulativa

3. **Mantenibilidad**
   - BD más limpia durante fase de desarrollo
   - Puedo iterar endpoints sin impactar schema
   - Fácil agregar nuevos datos sin ALTER TABLE

4. **UX**
   - Lazy-load permite mostrar error rápido (resumen)
   - Detalles se cargan bajo demanda (no ralentiza carga inicial)
   - Mejor para operadores con conexiones lentas

---

## Plan de Implementación (Opción B)

### Fase 1: Enriquecimiento en Orchestrator (Esta semana)

**Objetivo:** Que Orchestrator **calcule** (pero no persista) datos accionables

**Ubicación:** `src/IntegraRH.Engine/Orchestration/Orchestrator.cs`

**Datos a calcular para cada error:**

```csharp
// TRANSFORM_FALLO
var registrosEntradaMuestra = result.RegistrosEntrada?
  .Take(2)  // 1-2 ejemplos
  .Select(r => new { r.Id, r.Campos })
  .ToList();

var configuracionHandler = new {
  handler = step.TransformHandler,
  version = "2.1.4",  // desde config
  mappings = GetMappeosActivos(step.InterfaceID),
  filtros = step.FiltroPaso,
  reconciliacion_id = ctx.ReconciliacionID
};

var detallesValidacion = result.BloqueosValidacion
  .Select(b => new {
    campo = b.Campo,
    regla = b.TipoValidacion,
    valor_actual = b.ValorActual,
    valor_esperado = b.ValorEsperado,
    accion_sugerida = SugerirAccion(b)
  })
  .ToList();

// INBOUND_FALLO
var httpDetails = new {
  status_code = response.StatusCode,
  method = "GET",
  url = step.UrlEndpoint,
  response_body = response.Content,  // si disponible
  response_time_ms = stopwatch.ElapsedMilliseconds,
  tentativas = reintentosRealizados
};

// VALIDACION_FALLO
var validacionesEspecificas = new {
  reglas_fallidas = new[] {
    new { regla = "RANGO", campo = "edad", valor = 150, rango = "0-120" },
    new { regla = "FORMATO", campo = "email", valor = "invalid", formato = "RFC5322" }
  },
  registros_afectados = 25,
  muestra_registros = registrosConError.Take(2)
};
```

**NO persistir** todavía. Solo **calcular y mantener en memoria** durante la sesión.

### Fase 2: Endpoints API (Esta semana - siguientes 2-3 días)

**Ubicación:** `src/IntegraRH.Web/Controllers/DiagnosticoController.cs` (nuevo)

**Endpoints:**

```csharp
[HttpGet("/api/diagnostico/{errorID}/entrada")]
public async Task<IActionResult> GetDatosEntrada(int errorID)
{
  // Query staging + Log_ExecutionSteps para obtener registros
  // Retornar muestra de registros que fallaron
  return Ok(new { registros_muestra, total, tipos_datos });
}

[HttpGet("/api/diagnostico/{errorID}/configuracion")]
public async Task<IActionResult> GetConfiguracionHandler(int errorID)
{
  // Query Log_ErrorDiagnostico + tablas de config
  // Retornar: handler usado, versión, mappings, filtros
  return Ok(new { handler, version, mappings, filtros });
}

[HttpGet("/api/diagnostico/{errorID}/validaciones")]
public async Task<IActionResult> GetDetallesValidacion(int errorID)
{
  // Parse ContextoAtajo_JSON
  // Retornar: reglas específicas que fallaron con ejemplos
  return Ok(new { reglas_fallidas, registros_afectados });
}

[HttpGet("/api/diagnostico/{errorID}/http-response")]
public async Task<IActionResult> GetHttpResponse(int errorID)
{
  // Para INBOUND_FALLO: status code, body, tiempo
  // Query Log_ExecutionPages si existe
  return Ok(new { status_code, response_body, latency_ms });
}
```

### Fase 3: UI Comparación Visual (Esta semana - últimos 2-3 días)

**Ubicación:** `src/IntegraRH.Web/Components/Pages/ErrorResolver.razor`

**Componente new:** `ErrorComparacionComponent.razor`

```html
<!-- Tab: Comparación -->
<div class="tab-pane">
  <h4>Entrada → Configuración → Salida Esperada</h4>
  
  <table class="comparison-table">
    <thead>
      <tr>
        <th>Registro ID</th>
        <th>Campo</th>
        <th>Valor de Entrada</th>
        <th>Transformación</th>
        <th>Valor Esperado</th>
        <th>Estado</th>
      </tr>
    </thead>
    <tbody>
      @foreach (var row in comparacion)
      {
        <tr class="@row.Estado">
          <td>@row.RegistroId</td>
          <td>@row.Campo</td>
          <td><code>@row.ValorEntrada</code></td>
          <td><small>@row.Transformacion</small></td>
          <td><code>@row.ValorEsperado</code></td>
          <td>
            @if (row.Estado == "ERROR")
            {
              <span class="badge badge-danger">❌ Error</span>
              <small>@row.Motivo</small>
            }
          </td>
        </tr>
      }
    </tbody>
  </table>
  
  <div class="mt-3">
    <button @onclick="SugerirCorreccion" class="btn btn-primary">
      💡 Sugerir Corrección
    </button>
  </div>
</div>
```

---

## Criterios de Éxito (para decidir si mantener B o migrar a A)

### MANTENER Opción B si...
- ✅ Endpoints responden en <500ms
- ✅ UI carga los datos sin lag perceptible (<2s)
- ✅ Operadores encuentran fácilmente la información
- ✅ La mayoría de errores se resuelven con la info en pantalla

### MIGRAR a Opción A si...
- ❌ Endpoints lentos (>1s)
- ❌ Muchas queries repetidas (ineficiente)
- ❌ Operadores reclaman falta de contexto
- ❌ Logs muestran muchos timeouts en ErrorResolver

---

## Reversibilidad: Plan de Migración B → A

**Si decidimos ir a Opción A después de testeos:**

1. **Agregar columnas:**
   ```sql
   ALTER TABLE Log_ErrorDiagnostico ADD COLUMN
     RegistrosEntrada_JSON TEXT,
     ConfiguracionHandler_JSON TEXT,
     DetallesValidacion_JSON TEXT,
     HttpResponse_JSON TEXT;
   ```

2. **Enriquecer Orchestrator:**
   - Los datos que calculamos en Fase 1 → ahora persistir en nuevas columnas
   - Cambio: 5-10 líneas por tipo de error

3. **Simplificar UI:**
   - Eliminar lazy-load
   - Leer directo de columnas JSON
   - Cambio: 2-3 horas en ErrorResolver.razor

**Tiempo total migración B→A: 2-3 horas**

---

## Decisiones Relacionadas

### Almacenamiento de Muestras de Datos
- **Decisión:** No persistir registros completos en BD, solo referencias (ID)
- **Razón:** Registros pueden contener datos sensibles; mejor queryar on-demand filtrado
- **Revisable:** Si hay performance issue, cambiar a persistencia con encriptación

### Versioning de Configuración
- **Decisión:** Capturar config "tal como está en el momento del error"
- **Razón:** El error puede ser por cambio reciente de config
- **Revisable:** Si necesitamos histórico de cambios, agregar tabla AuditoriaConfiguracion

### Sugerencias Automáticas
- **Decisión:** No automatizar correcciones (solo sugerir)
- **Razón:** Errores complejos necesitan análisis humano
- **Revisable:** Post-Phase 2, si patrones claros emergen, automatizar

---

## Riesgos Identificados

| Riesgo | Probabilidad | Impacto | Mitigación |
|--------|------------|--------|-----------|
| Endpoints lentos | Media | Alto | Implementar cachés, índices en BD |
| Datos sensibles en logs | Baja | Crítico | Sanitizar output, aplicar encriptación |
| UI compleja, operadores confundidos | Media | Medio | Testeo con usuarios, iteraciones UX |
| ContextoAtajo_JSON JSON mal formado | Baja | Medio | Tests unitarios, validación schema |

---

## Próximos Hitos

| Milestone | Fecha | Responsable | Estado |
|-----------|-------|-------------|--------|
| Fase 1: Cálculo en Orchestrator | Esta semana | Kiro | 🔄 TODO |
| Fase 2: Endpoints API | Esta semana | Kiro | 🔄 TODO |
| Fase 3: UI Comparación | Próxima semana | Kiro | 🔄 TODO |
| Testeos: Generación de errores deliberados | Próxima semana | Usuario | 🔄 TODO |
| Evaluación B vs A | 1-2 semanas | Usuario + Kiro | 🔄 TODO |
| Decisión: Mantener B o Migrar a A | 2 semanas | Usuario | 🔄 TODO |

---

## Notas para Futuras Sesiones

### Si continuamos con Opción B:
- Implementar cachés (Redis/memoria) para endpoints frecuentes
- Considerar agregación de errores por patrón (ej: "todos TRANSFORM_FALLO en paso 290")
- Dashboard de tendencias de errores

### Si migramos a Opción A:
- Evaluar compresión de JSON (ContextoAtajo_JSON puede crecer)
- Revisar query performance en Diagnóstico.razor
- Posible índice en (LoteID, TipoError, FechaError)

### Largo plazo:
- ML para detectar patrones de error recurrentes
- Correcciones automáticas basadas en histórico
- Webhook integrations: notificar a Slack/email cuando ciertos errores ocurran

---

## Referencias

- Decisión anterior (GitHub push + rename): `.kiro/NOTAS_PROYECTO.md`
- Implementación actual: `src/IntegraRH.Engine/Helpers/AtajoGenerator.cs`
- Flujo de captura: `src/IntegraRH.Engine/Orchestration/Orchestrator.cs` (líneas 284-430)
- Consultas actuales: `src/IntegraRH.Data/Repositories/SqliteRepository.cs` (método `GetTodosLosErroresDiagnosticoAsync`)

---

## Cambiar Esta Decisión

Si después de testeos queremos cambiar de opción:
1. Leer secciones "Reversibilidad" de arriba
2. Estimar tiempo: B→A es 2-3h, A→B es 6-8h
3. Pesar criterios de éxito vs overhead
4. Documentar nuevo estado en esta sección

**Última actualización:** 2026-12-14
**Próxima revisión:** Después de Fase 3 + testeos
