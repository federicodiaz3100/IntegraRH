using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;
using IntegrationContext = IntegraRH.Core.Models.IntegrationContext;

namespace IntegraRH.Engine.Orchestration;

/// <summary>
/// Primitiva general de reconciliación origen -&gt; destino (implementa la matriz C1..C16
/// del modelo de correlación). Reutiliza la consolidación de <see cref="StagingToJsonTransform"/>
/// para armar las entidades IZQUIERDA (origen candidato), pero además:
///   - construye el conjunto DERECHA (estado actual del destino) como un mapa
///     clave-normalizada -&gt; filas, tenant-scoped (C12);
///   - clasifica cada entidad izquierda (C1 nuevo / C2 sin cambio / C3 modificado /
///     C5 clave nula / C6 destino sin claves / C7 ambiguo) contra el EntityKey;
///   - enruta según Config_ReconciliacionAcciones: ENQUEUE al destino de la acción
///     (C1 -&gt; alta ep21; C3 -&gt; update), SKIP, CUARENTENA o NOTOUCH.
///
/// Guarda del lado derecho: un DERECHA sin claves útiles no es evidencia de que "nadie
/// exista en el destino", porque la misma foto la da un destino realmente vacío (tenant
/// nuevo) y una lectura fallida que devuelve 200 con cero nodos (JSONPath roto, API
/// degradada). Con C1 a secas eso encolaría cada entidad izquierda y produciría una
/// avalanche de altas rechazadas (Visma responde 400 por fileNumber) que además no abren
/// el breaker (los 4xx no cuentan como error transitorio). Por eso esa situación se
/// clasifica <b>C6</b> y, si
/// nadie configuró una acción C6, el paso <b>falla sin encolar nada</b>. Habilitar C6 es el
/// acto explícito de "este destino está vacío de verdad, cargalo todo".
///
/// Todo guiado por config (Config_Reconciliaciones + Acciones + Campos + TransformMappings):
/// el par SAP/Visma es solo el primer consumidor, nada del par está hardcodeado aquí.
///
/// Se referencia desde Config_InterfaceSteps con:
///   TipoPaso = 'CONSOLIDATE_TRANSFORM', TransformHandler = 'Reconcile',
///   Filtro = guarda de volumen (p. ej. 'personIdExternal=12345'), TenantId = tenant destino.
/// Los destinos de salida los decide la matriz de acciones, NO el paso (un paso OUTBOUND
/// drena un destino; la interface lleva un paso OUTBOUND por destino habilitado).
/// </summary>
public class ReconcileTransform : ITransformStep
{
    public string HandlerName => "Reconcile";

    private readonly IRepository _repo;
    private readonly ILogger<ReconcileTransform> _log;
    private readonly IncidenciaRegistrador? _incidencias;

    public ReconcileTransform(IRepository repo, ILogger<ReconcileTransform> log, IncidenciaRegistrador? incidencias = null)
    {
        _repo = repo;
        _log  = log;
        _incidencias = incidencias;
    }

    /// <summary>Registra cada bloqueo de la entidad como incidencia (T12, diseño 2.1). Nunca lanza.</summary>
    private async Task RegistrarBloqueosAsync(
        IntegrationContext ctx, IList<StagingRow> grupo, IEnumerable<EntidadJsonBuilder.IncidenciaMapping> bloqueos,
        int? endpointDestino, int? reconciliacionID, CancellationToken ct)
    {
        if (_incidencias is null) return;
        try
        {
            var cfg = await _repo.GetIncidenciaInterfaceConfigAsync(ctx.InterfaceID, ct);
            var legajo = IncidenciaRegistrador.LegajoDe(grupo, cfg?.CampoLegajo);
            foreach (var bloqueo in bloqueos)
                await _incidencias.RegistrarMapeoAsync(ctx, ctx.TenantPaso, legajo, bloqueo,
                    reconciliacionID, endpointDestino, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "[Reconcile] Lote {Lote}: no se pudieron registrar las incidencias de una entidad bloqueada.",
                ctx.LoteID);
        }
    }

    public async Task<StepResult> ExecuteAsync(
        IntegrationContext ctx, int? endpointIdDestino, CancellationToken ct = default)
    {
        try
        {
            var rec = ctx.ReconciliacionID.HasValue
                ? await _repo.GetReconciliacionPorIdAsync(ctx.ReconciliacionID.Value, ct)
                : await _repo.GetReconciliacionActivaAsync(ctx.InterfaceID, ct);
            if (rec is null)
                return StepResult.Fail(ctx.ReconciliacionID.HasValue
                    ? $"[Reconcile] No existe Config_Reconciliaciones Id={ctx.ReconciliacionID} para la interfaz {ctx.InterfaceID}."
                    : $"[Reconcile] No hay Config_Reconciliaciones activa para la interfaz {ctx.InterfaceID}.");

            if (rec.InterfaceID != ctx.InterfaceID)
                return StepResult.Fail("La reconciliación no pertenece a esta interfaz.");
            ctx.ResultadosReconciliacion[rec.ReconciliacionID] =
                $"La reconciliación {rec.ReconciliacionID} no produjo candidatos evaluables en este lote.";
            var mappings = await _repo.GetTransformMappingsAsync(ctx.InterfaceID, rec.ReconciliacionID, ct);
            if (mappings.Count == 0)
                return StepResult.Fail(
                    $"[Reconcile] No hay Config_TransformMappings para la interfaz {ctx.InterfaceID}.");

            var nombresClave = mappings.Where(m => m.EsClaveConsolidacion)
                .OrderBy(m => m.Orden).Select(m => m.NombreCampoOrigen)
                .Where(n => !string.IsNullOrEmpty(n)).Distinct().ToList();
            if (nombresClave.Count == 0)
                return StepResult.Fail(
                    "[Reconcile] Falta una Config_TransformMappings con EsClaveConsolidacion=1 " +
                    "(clave de agrupamiento de la izquierda).");

            // Crosswalk de traducción (token xlate:) pre-resuelto para el tenant del paso. El builder
            // es estático/puro: el lookup contra Config_CodigoEquivalencias se hace acá, una sola vez,
            // y sólo si alguna mapping usa xlate: (ver CrosswalkResolver.CargarAsync).
            var crosswalk = await CrosswalkResolver.CargarAsync(_repo, mappings, ctx.TenantPaso, ct,
                (dominio, campo) => _log.LogWarning(
                    "[Crosswalk] Lote {Lote}, tenant {Tenant}: xlate:{Dominio}:{Campo} sin coincidencia; se aplica la política configurada del mapping.",
                    ctx.LoteID, ctx.TenantPaso, dominio, campo));

            var acciones = (await _repo.GetReconciliacionAccionesAsync(rec.ReconciliacionID, ct))
                .Where(a => a.EsActivo)
                .GroupBy(a => a.Codigo.ToUpperInvariant())
                .ToDictionary(g => g.Key, g => g.First());
            var camposComp = (await _repo.GetReconciliacionCamposAsync(rec.ReconciliacionID, ct))
                .Where(c => c.EsActivo).ToList();
            foreach (var campo in camposComp)
                Normalizacion.NormalizarComparacion(null, campo.Normalizacion);

            // El Filtro del paso puede embeber {{param:clave}} (p. ej. el legajo de corrida:
            // 'personIdExternal={{param:empleado}}'). Se resuelven los parametros ANTES de
            // parsear las condiciones; sin placeholders param es no-op (retrocompatible).
            var filtroResuelto = TemplateResolver.ResolverParametros(ctx.FiltroPaso ?? "", ctx.Parametros);
            var condiciones = FiltroCondiciones.Parsear(filtroResuelto);

            var filas = await _repo.GetStagingLoteAsync(ctx.LoteID, ct);
            if (filas.Count == 0)
            {
                _log.LogInformation("[Reconcile] Lote {Lote}: staging vacío.", ctx.LoteID);
                return StepResult.Ok(0);
            }

            // Reproceso de un legajo (diseño 3.6, punto 4): solo las filas de ese legajo. Sin filas, el paso se omite.
            string? campoLegajoRepro = null;
            if (ctx.EsReprocesoLegajo)
            {
                var cfgRepro = await _repo.GetIncidenciaInterfaceConfigAsync(ctx.InterfaceID, ct);
                campoLegajoRepro = cfgRepro?.CampoLegajo;
                filas = filas.Where(f => string.Equals(
                    IncidenciaRegistrador.LegajoDe(new List<StagingRow> { f }, campoLegajoRepro),
                    ctx.LegajoReproceso, StringComparison.Ordinal)).ToList();
                if (filas.Count == 0)
                {
                    _log.LogInformation("[Reconcile] Reproceso: el legajo {Legajo} no tiene filas en el lote; paso omitido.",
                        ctx.LegajoReproceso);
                    return new StepResult { Exitoso = true, Omitido = true };
                }
            }

            // ── Conjunto DERECHA: clave normalizada -> filas del destino que la aportan ──
            // CampoClave_Derecha puede ser compuesta ('name;lastName'); ClaveCompuestaDe
            // normaliza cada parte y las une con '||'.
            var camposDer = rec.CamposClaveDerecha();
            var derecha = new Dictionary<string, List<StagingRow>>();
            foreach (var f in filas.Where(f => f.EndpointID == rec.EndpointID_Derecha
                            && AcotaPorTenant(f, ctx.TenantPaso)))
            {
                var (kDer, _) = ClaveCompuestaDe(new[] { f }, camposDer, rec.Normalizacion_Derecha);
                if (kDer.Length == 0) continue;
                if (!derecha.TryGetValue(kDer, out var lst)) derecha[kDer] = lst = new List<StagingRow>();
                lst.Add(f);
            }

            // ── Consolidar IZQUIERDA por la clave de consolidación ──
            // EndpointsIzquierda acota qué endpoints alimentan ESTA reconciliación (necesario
            // cuando una interfaz alberga varias, una por entidad). Sin él, entra toda fila que
            // no sea la derecha (comportamiento histórico).
            var izqEndpoints = rec.IzquierdaEndpoints();
            // En reproceso se acota al tenant del paso. Las filas sin tenant siguen entrando (retrocompatible, R5-1).
            bool EnIzquierda(StagingRow f) =>
                (izqEndpoints.Count > 0
                    ? izqEndpoints.Contains(f.EndpointID)
                    : f.EndpointID != rec.EndpointID_Derecha)
                && (!ctx.EsReprocesoLegajo
                    || string.IsNullOrEmpty(f.TenantId)
                    || string.Equals(f.TenantId, ctx.TenantPaso, StringComparison.OrdinalIgnoreCase));

            var grupos = new Dictionary<string, List<StagingRow>>();
            foreach (var f in filas.Where(EnIzquierda))
            {
                var clave = ClaveDeFila(f, nombresClave);
                if (string.IsNullOrEmpty(clave)) continue; // la fila no aporta la clave de agrupamiento
                if (!grupos.TryGetValue(clave, out var lst)) grupos[clave] = lst = new List<StagingRow>();
                lst.Add(f);
            }

            // ── Guardia M1: lectura del lado derecho con error en el lote ──
            // Si la lectura del destino falló (HTTP no exitoso, excepción o página con error), la
            // foto del destino está incompleta y una clave ausente no prueba que el empleado no
            // exista. No se clasifica ni se encola nada: C6 con alta configurada crearía un
            // duplicado. Se usa fallo del paso (no SKIP/NOTOUCH/CUARENTENA por entidad): esas
            // acciones afirman una clasificación confiable por entidad, y acá no la hay. El
            // resultado queda visible en el DetalleError del paso y en el log del lote, y bloquea
            // los pasos que dependen de esta reconciliación.
            if (ctx.EndpointsConLecturaFallida.Contains(rec.EndpointID_Derecha))
            {
                var msgM1 =
                    $"[Reconcile] Lote {ctx.LoteID}: la lectura del lado derecho (endpoint {rec.EndpointID_Derecha}, " +
                    $"reconciliación '{rec.Nombre}') tuvo páginas con error (HTTP no exitoso, excepción o página " +
                    "no procesable). La reconciliación queda no concluyente: no se clasificó ni se encoló nada. " +
                    "Revise el paso INBOUND de ese endpoint en el log del lote y reejecute el lote.";
                _log.LogWarning(msgM1);
                ctx.ResultadosReconciliacion[rec.ReconciliacionID] = msgM1;
                return StepResult.Fail(msgM1);
            }

            // ── Guarda del lado derecho (antes de clasificar: garantiza que no se encola nada) ──
            // Un DERECHA sin claves útiles es ambiguo por construcción: destino realmente vacío
            // (tenant nuevo) o lectura que devolvió 200 con cero nodos. No se decide desde acá,
            // así que se exige una decisión explícita: una acción C6 configurada.
            // En reproceso de un legajo que no existe en el destino, la derecha vacía es esperable si el endpoint
            // derecho se leyó completo (R5-3): la entidad se clasifica y se encola, en lugar de fallar el paso.
            if (derecha.Count == 0 && grupos.Count > 0 && !acciones.ContainsKey("C6")
                && !(ctx.EsReprocesoLegajo && ctx.EndpointsLeidos.Contains(rec.EndpointID_Derecha)))
            {
                var msg =
                    $"[Reconcile] Lote {ctx.LoteID}: el lado derecho (endpoint {rec.EndpointID_Derecha}, " +
                    $"reconciliación '{rec.Nombre}') no aportó ninguna clave y hay {grupos.Count} " +
                    "entidades izquierda. No se puede distinguir 'el destino está vacío de verdad' de " +
                    "'no pude leer el destino', así que no se encoló nada. Si el destino está vacío " +
                    "(alta inicial de un tenant nuevo), configure una acción C6 explícita en " +
                    "Config_ReconciliacionAcciones; si no, revise el paso inbound del endpoint derecho " +
                    "(HTTP, JSONPath, tenant).";
                _log.LogWarning(msg);
                return StepResult.Fail(msg);
            }

            // ── Clasificar y enrutar cada entidad izquierda ──
            // Invariante del embudo: Entrada = Salida + Descartados + SinCambios + Cuarentena.
            int encolados = 0, descartadas = 0, cuarentena = 0, omisos = 0, bloqueadas = 0, variablesPendientes = 0;
            var camposFaltantes = new HashSet<string>();
            var porClase = new Dictionary<string, int>();
            var encoladosPorClase = new Dictionary<string, int>();
            var clavesIzquierda = new HashSet<string>();
            // Ledger por entidad: una fila por cada izquierda procesada + una por cada C4.
            // Es observabilidad, no lógica de negocio: si el insert final falla se loguea
            // y el paso sigue siendo válido.
            var detalle = new List<ReconciliacionDetalle>();

            foreach (var (claveConsol, filasGrupo) in grupos)
            {
                ct.ThrowIfCancellationRequested();

                // Desempate entre múltiples filas del endpoint de clave (ep10: isPrimary/cuil).
                ReordenarPorPreferencia(filasGrupo, rec);

                // Guarda de volumen (Filtro del paso) sobre los campos de la entidad.
                if (condiciones.Count > 0)
                {
                    var camposEntidad = FiltroCondiciones.NormalizarCampos(
                        filasGrupo.SelectMany(f => f.Campos));
                    if (!FiltroCondiciones.Cumple(camposEntidad, condiciones))
                    {
                        descartadas++;
                        var (_, rawFiltro) = ClaveCompuestaDe(filasGrupo, rec.CamposClaveIzquierda(), rec.Normalizacion_Izquierda);
                        detalle.Add(new ReconciliacionDetalle
                        {
                            ClaveNegocio      = rawFiltro,
                            ClaveNormalizada  = claveConsol,
                            Codigo            = "FILTRO",
                            Accion            = "DESCARTADO",
                            Motivo            = "no cumple el filtro del paso",
                        });
                        continue;
                    }
                }

                var (codigo, claveNorm, claveRaw, diffs) =
                    Clasificar(filasGrupo, rec, derecha, camposComp, clavesIzquierda);
                porClase[codigo] = porClase.TryGetValue(codigo, out var n) ? n + 1 : 1;

                string accionResuelta;
                int?   destino = null;
                string motivo;

                if (!acciones.TryGetValue(codigo, out var accion))
                {
                    omisos++; // sin acción configurada para esta clase → no se entrega
                    // T15a: la clase no tiene acción; se registra como incidencia SIN_ACCION_CONFIGURADA.
                    await RegistrarBloqueosAsync(ctx, filasGrupo, new[]
                    {
                        new EntidadJsonBuilder.IncidenciaMapping(rec.Nombre, rec.Nombre, null, claveRaw ?? string.Empty,
                            "SIN_ACCION_CONFIGURADA", "sin acción configurada para la clase " + codigo)
                    }, null, rec.ReconciliacionID, ct);
                    accionResuelta = "OMITIDA";
                    motivo = "sin acción configurada para " + codigo;
                }
                else switch (accion.Accion.ToUpperInvariant())
                {
                    case "ENQUEUE":
                        if (!accion.EndpointID_Destino.HasValue)
                        {
                            _log.LogWarning(
                                "[Reconcile] Acción {Cod} es ENQUEUE sin EndpointID_Destino; se omite.", codigo);
                            omisos++;
                            accionResuelta = "OMITIDA";
                            motivo = "acción ENQUEUE sin EndpointID_Destino configurado";
                            // T15b: ENQUEUE sin destino configurado; se registra como SIN_ACCION_CONFIGURADA.
                            await RegistrarBloqueosAsync(ctx, filasGrupo, new[]
                            {
                                new EntidadJsonBuilder.IncidenciaMapping(rec.Nombre, rec.Nombre, null, claveRaw ?? string.Empty,
                                    "SIN_ACCION_CONFIGURADA", "acción ENQUEUE sin EndpointID_Destino configurado")
                            }, null, rec.ReconciliacionID, ct);
                        }
                        else
                        {
                            var destinoAccion = accion.EndpointID_Destino.Value;

                            // Un mismo dominio puede exigir cuerpos DISTINTOS según el destino: la
                            // alta de empleado usa documents[].number/idType y la modificación
                            // documents[].documentIdentifier/idDocumentType. Las mappings sin
                            // destino aplican a todos, así que lo configurado antes no cambia.
                            var mappingsDestino = mappings
                                .Where(m => m.EndpointID_Destino is null
                                         || m.EndpointID_Destino == destinoAccion)
                                .ToList();

                            // El body se arma con las filas izquierdas MÁS la fila derecha matched,
                            // para que una mapping cuyo EndpointIDOrigen sea el snapshot del destino
                            // lea ids internos que el origen no conoce (id de domicilio, id e
                            // idDocumentType de documento). C1/C6 no tienen derecha matched.
                            var grupo = filasGrupo;
                            if (claveNorm.Length > 0
                                && derecha.TryGetValue(claveNorm, out var filasDer) && filasDer.Count > 0)
                                grupo = filasGrupo.Concat(filasDer).ToList();

                            var construida = EntidadJsonBuilder.ConstruirValidada(mappingsDestino, grupo, crosswalk);
                            var jsonResuelto = construida.Entidad.ToJsonString();
                            string? pathVariables = null;
                            var faltantes = construida.Incidencias.Select(i => i.ToString()).ToList();
                            var incidenciasEntidad = construida.Incidencias.ToList();
                            // Informativas (T24, T25): se registran sin bloquear el envío.
                            await RegistrarBloqueosAsync(ctx, grupo, construida.Informativas, destinoAccion,
                                rec.ReconciliacionID, ct);
                            if (faltantes.Count == 0)
                            {
                                try
                                {
                                    var endpointDestino = await _repo.GetEndpointAsync(destinoAccion, ct);
                                    (jsonResuelto, pathVariables) = await new InterfaceVariableResolver(_repo, ctx, ctx.TenantPaso)
                                        .ResolverJsonAsync(jsonResuelto, endpointDestino is null ? null : IntegraRH.Engine.Http.UrlBuilder.Build(endpointDestino), ct);
                                }
                                catch (VariableNoDisponibleException ex)
                                {
                                    if (ctx.EsSimulacion && ex.Pendiente)
                                    {
                                        variablesPendientes++;
                                        omisos++;
                                        accionResuelta = "OMITIDA";
                                        destino = destinoAccion;
                                        motivo = ex.Message;
                                        break;
                                    }
                                    // T13: la variable no disponible se registra con su código (diseño 3.9), en ambos modos.
                                    var codigoVariable = ex.CodigoMotivo ?? (ex.Pendiente ? "DATO_PENDIENTE" : "VALOR_INVALIDO");
                                    await RegistrarBloqueosAsync(ctx, grupo, new[]
                                    {
                                        new EntidadJsonBuilder.IncidenciaMapping(ex.Nombre, "VARIABLE", null, ex.Nombre,
                                            codigoVariable, ex.Message)
                                    }, destinoAccion, rec.ReconciliacionID, ct);
                                    faltantes.Add(ex.Message);
                                }
                            }
                            var obligatorios = EntidadJsonBuilder.ValidarObligatorios(
                                System.Text.Json.Nodes.JsonNode.Parse(jsonResuelto), mappingsDestino, construida.Incidencias);
                            incidenciasEntidad.AddRange(obligatorios);
                            faltantes.AddRange(obligatorios.Select(o => o.ToString()));
                            if (faltantes.Count > 0)
                            {
                                bloqueadas++;
                                ctx.HuboErroresValidacion = true;
                                await RegistrarBloqueosAsync(ctx, grupo, incidenciasEntidad, destinoAccion,
                                    rec.ReconciliacionID, ct);
                                camposFaltantes.UnionWith(faltantes);
                                accionResuelta = "BLOQUEADA";
                                destino = destinoAccion;
                                motivo = "Datos ausentes, inválidos o sin equivalencia: " + string.Join(", ", faltantes);
                                break;
                            }
                            await _repo.EnqueueOutboundAsync(
                                ctx.LoteID, ctx.InterfaceID, destinoAccion,
                                jsonResuelto, pathVariables, ct);
                            encolados++;
                            encoladosPorClase[codigo] =
                                encoladosPorClase.TryGetValue(codigo, out var q) ? q + 1 : 1;
                            accionResuelta = "ENQUEUE";
                            destino        = accion.EndpointID_Destino;
                            motivo         = MotivoDe(codigo, camposComp, diffs);
                        }
                        break;
                    case "CUARENTENA":
                        cuarentena++;
                        // T14: entidad en cuarentena. Si la clase es C7 (ambigua), el motivo es RECONCILIACION_AMBIGUA.
                        await RegistrarBloqueosAsync(ctx, filasGrupo, new[]
                        {
                            new EntidadJsonBuilder.IncidenciaMapping(rec.Nombre, rec.Nombre, null, claveRaw ?? string.Empty,
                                codigo == "C7" ? "RECONCILIACION_AMBIGUA" : "CUARENTENA", "clase " + codigo)
                        }, accion.EndpointID_Destino, rec.ReconciliacionID, ct);
                        _log.LogInformation(
                            "[Reconcile] {Cod} clave='{K}' consolid='{C}' → CUARENTENA.",
                            codigo, claveNorm, claveConsol);
                        accionResuelta = "CUARENTENA";
                        motivo         = MotivoDe(codigo, camposComp, diffs);
                        break;
                    case "SKIP":
                    case "NOTOUCH":
                        omisos++;
                        accionResuelta = accion.Accion.ToUpperInvariant();
                        motivo         = MotivoDe(codigo, camposComp, diffs);
                        break;
                    default:
                        omisos++;
                        accionResuelta = accion.Accion.ToUpperInvariant();
                        motivo         = MotivoDe(codigo, camposComp, diffs);
                        break;
                }

                detalle.Add(new ReconciliacionDetalle
                {
                    ClaveNegocio      = claveRaw,
                    ClaveNormalizada  = claveNorm,
                    Codigo            = codigo,
                    Accion            = accionResuelta,
                    EndpointID_Destino = destino,
                    Motivo            = motivo,
                });

                // Reproceso (diseño 3.1): el legajo queda evaluado para el cierre de incidencias (F-1).
                if (ctx.EsReprocesoLegajo)
                    ctx.LegajosEvaluados.Add((ctx.PasoOrden, IncidenciaRegistrador.LegajoDe(filasGrupo, campoLegajoRepro)));
            }

            // C4 (derecha no vista en izquierda) es informativo con NOTOUCH por default.
            // Se registra también por entidad en el ledger para que el Monitor pueda listarla.
            var c4Claves = derecha.Keys.Where(k => !clavesIzquierda.Contains(k)).ToList();
            var c4 = c4Claves.Count;
            foreach (var k in c4Claves)
            {
                string? rawDer = null;
                if (derecha.TryGetValue(k, out var filasDer) && filasDer.Count > 0)
                {
                    var (_, disp) = ClaveCompuestaDe(filasDer, camposDer, rec.Normalizacion_Derecha);
                    rawDer = disp;
                }
                detalle.Add(new ReconciliacionDetalle
                {
                    ClaveNegocio     = rawDer,
                    ClaveNormalizada = k,
                    Codigo           = "C4",
                    Accion           = "NO-TOCAR",
                    Motivo           = "existe en el destino, no reportado por el origen",
                });
            }

            var resumen = string.Join(", ", porClase.OrderBy(kv => kv.Key)
                .Select(kv => $"{kv.Key}:{kv.Value}"));
            _log.LogInformation(
                "[Reconcile] Lote {Lote}: {Grupos} entidades izquierda; {Enc} encolados; " +
                "descartadas {Desc}; cuarentena {Cu}; omitidas {Om}; [{Resumen}]; C4(no-tocar)={C4}.",
                ctx.LoteID, grupos.Count, encolados, descartadas, cuarentena, omisos, resumen, c4);

            // Ledger por entidad: se persiste al final del paso. Es observabilidad, no
            // lógica de negocio: si el insert falla se loguea como warning y el paso
            // sigue siendo válido (clasificación y payloads ya encolados se conservan).
            if (detalle.Count > 0)
            {
                try
                {
                    await _repo.RegistrarReconciliacionDetalleAsync(
                        ctx.LoteID, ctx.InterfaceID, rec.ReconciliacionID, detalle, ct);
                }
                catch (Exception exLedger)
                {
                    _log.LogWarning(exLedger,
                        "[Reconcile] Lote {Lote}: no se pudo persistir el ledger por entidad ({N} filas); " +
                        "el paso sigue siendo válido.", ctx.LoteID, detalle.Count);
                }
            }

            if (bloqueadas > 0)
                ctx.ResultadosReconciliacion[rec.ReconciliacionID] =
                    $"Reconciliación {rec.ReconciliacionID} bloqueada: datos ausentes, inválidos o sin equivalencia ({string.Join(", ", camposFaltantes)}).";
            else if (cuarentena > 0 || detalle.Any(d => d.Accion == "OMITIDA"))
                ctx.ResultadosReconciliacion[rec.ReconciliacionID] =
                    $"Reconciliación {rec.ReconciliacionID} con entidades en cuarentena o acciones no preparadas.";
            else if (encolados > 0 || detalle.Any(d => d.Codigo == "C2"))
                ctx.ResultadosReconciliacion[rec.ReconciliacionID] = null;

            var resultado = StepResult.Ok(encolados);
            resultado.Omitido = variablesPendientes > 0 && encolados == 0 && bloqueadas == 0;
            if (resultado.Omitido) resultado.DetalleError = "Variables pendientes en simulación; consultar el detalle por entidad.";
            resultado.BloqueosValidacion = bloqueadas;
            if (bloqueadas > 0) resultado.DetalleError = ctx.ResultadosReconciliacion[rec.ReconciliacionID];
            resultado.RegistrosEntrada     = grupos.Count;
            resultado.RegistrosSalida      = encolados;
            resultado.RegistrosDescartados = descartadas;
            // Desglose persistido del embudo: lo que se entregó como novedad (C1), como
            // modificación (C3) y lo que no se entregó (C2 y clases sin acción), para que el
            // Monitor cierre la cuenta sin leer el log del Engine.
            resultado.RegistrosNuevos      = encoladosPorClase.GetValueOrDefault("C1")
                                            + encoladosPorClase.GetValueOrDefault("C6");
            resultado.RegistrosModificados = encoladosPorClase.GetValueOrDefault("C3");
            resultado.RegistrosSinCambios  = omisos;
            // Se anexa al ContextoPayload del paso (C4 y cuarentena no tienen columna propia).
            // El token rec={id} fija la reconciliación que EFECTIVAMENTE corrió este paso
            // (incluso si cayó al fallback de la activa única), para que el Monitor acote el
            // ledger por paso y no repita todas las entidades del lote bajo cada transform.
            resultado.ResumenPaso =
                $"rec={rec.ReconciliacionID} | [{resumen}] encolados {encolados}; omitidas {omisos}; " +
                $"cuarentena {cuarentena}; bloqueadas {bloqueadas}; C4(no-tocar) {c4}";
            return resultado;
        }
        catch (AltaIdPendienteException) when (ctx.EsSimulacion)
        {
            // En simulación se propaga (no se convierte en StepResult.Fail) para que el
            // orquestador marque el transform como OMITIDO sin abortar el lote: el payload
            // hijo depende del id de Visma que solo existe tras enviar el alta en firme.
            throw;
        }
        catch (FormatException ex)
        {
            return StepResult.Fail($"[Reconcile] {ex.Message}");
        }
        catch (Exception ex)
        {
            return StepResult.Fail($"[Reconcile] {ex.Message}");
        }
    }

    /// <summary>Si hay tenant de paso, acota; si no, deja pasar toda fila derecha.</summary>
    private static bool AcotaPorTenant(StagingRow f, string? tenantPaso) =>
        string.IsNullOrEmpty(tenantPaso) ||
        string.Equals(f.TenantId, tenantPaso, StringComparison.OrdinalIgnoreCase);


    private static string ClaveDeFila(StagingRow fila, List<string> nombresClave)
    {
        var partes = new List<string>(nombresClave.Count);
        foreach (var nombre in nombresClave)
        {
            if (!fila.Campos.TryGetValue(nombre, out var v) || string.IsNullOrEmpty(v))
                return ""; // la fila no aporta esta parte de la clave → no agrupa
            partes.Add(v);
        }
        return string.Join("||", partes);
    }

    /// <summary>
    /// Construye el EntityKey para un conjunto de filas dado los campos que forman la
    /// clave. <paramref name="campos"/> sale de <c>CampoClave_Izquierda/Derecha</c> partido
    /// por ';'. Cada parte se busca en las filas y se normaliza individualmente con
    /// <see cref="Normalizacion.NormalizarClave"/> (los tokens 'digits'/'upper'/'trim' se
    /// aplican por parte, no al resultado concatenado). Las partes normalizadas se unen
    /// con <c>||</c> (clave de lookup); las crudas con <c> / </c> (display para el ledger).
    /// Si algún campo no aparece en NINGUNA fila, o alguna parte normaliza a cadena vacía,
    /// devuelve ('', null) y el caller trata eso como clave nula (C5).
    /// Backward compat: con un solo campo en <paramref name="campos"/>, el resultado es
    /// idéntico al camino antiguo (RawClaveIzquierda + NormalizarClave sobre ese valor).
    /// </summary>
    private static (string ClaveNorm, string? ClaveRaw) ClaveCompuestaDe(
        IReadOnlyList<StagingRow> filas, IReadOnlyList<string> campos, string? normalizacion)
    {
        if (campos.Count == 0 || filas.Count == 0) return ("", null);
        var partesNorm = new List<string>(campos.Count);
        var partesRaw  = new List<string>(campos.Count);
        foreach (var campo in campos)
        {
            string? primerValor = null;
            foreach (var f in filas)
            {
                if (f.Campos.TryGetValue(campo, out var v) && !string.IsNullOrWhiteSpace(v))
                { primerValor = v; break; }
            }
            if (primerValor is null) return ("", null);
            var n = Normalizacion.NormalizarClave(primerValor, normalizacion);
            if (n.Length == 0) return ("", null);
            partesNorm.Add(n);
            partesRaw.Add(primerValor.Trim());
        }
        return (string.Join("||", partesNorm), string.Join(" / ", partesRaw));
    }

    /// <summary>
    /// Clasifica una entidad izquierda devolviendo el código Cn, su EntityKey normalizado,
    /// el valor crudo de la clave (para exhibición en el ledger) y, cuando es C3, la lista
    /// de campos comparados que difieren. Llena <paramref name="clavesIzquierda"/> para C4.
    /// </summary>
    private static (string Codigo, string ClaveNorm, string? ClaveRaw, List<string>? Diferencias) Clasificar(
        List<StagingRow> grupo, ReconciliacionConfig rec,
        Dictionary<string, List<StagingRow>> derecha,
        List<ReconciliacionCampo> camposComp, HashSet<string> clavesIzquierda)
    {
        // Clave (compuesta o simple) de la izquierda. La primera fila del grupo que aporte
        // cada parte es la que gana (tras ReordenarPorPreferencia la preferida queda primero).
        var (claveNorm, raw) = ClaveCompuestaDe(grupo, rec.CamposClaveIzquierda(), rec.Normalizacion_Izquierda);

        if (claveNorm.Length == 0)
            return (PoliticaNull(rec), claveNorm, raw, null); // C5

        clavesIzquierda.Add(claveNorm);

        // Derecha sin claves útiles: solo se llega acá si la guarda está desactivada porque el
        // operador configuró una acción C6 explícita (p. ej. alta inicial de un tenant nuevo).
        // Sin acción C6 el paso falla antes de clasificar y no se encola nada.
        if (derecha.Count == 0)
            return ("C6", claveNorm, raw, null);

        if (!derecha.TryGetValue(claveNorm, out var filasDer))
            return ("C1", claveNorm, raw, null);              // ausente en destino → nuevo

        if (filasDer.Count > 1)
            return ("C7", claveNorm, raw, null);              // ambiguo (matchea >1)

        if (camposComp.Count == 0)
            return ("C2", claveNorm, raw, null);              // existe, sin campos comparados

        var diffs = Diferencias(grupo, filasDer[0], camposComp);
        return diffs.Count == 0
            ? ("C2", claveNorm, raw, null)                    // existe, coincide en todo
            : ("C3", claveNorm, raw, diffs);                  // existe, modificado
    }

    private static string PoliticaNull(ReconciliacionConfig rec)
    {
        // C5 siempre; la política decide qué hace la ACCIÓN, no la clasificación.
        _ = rec.PoliticaNullClave;
        return "C5";
    }

    /// <summary>
    /// Devuelve los nombres de <c>CampoIzquierda</c> cuyo valor no coincide con el de la fila
    /// derecha comparada. Vacío = todas las comparaciones coinciden (el caso C2).
    /// </summary>
    private static List<string> Diferencias(
        List<StagingRow> izquierda, StagingRow derecha, List<ReconciliacionCampo> camposComp)
    {
        var camposIzq = FiltroCondiciones.NormalizarCampos(izquierda.SelectMany(f => f.Campos));
        var diffs = new List<string>();
        foreach (var c in camposComp)
        {
            var vi = Normalizacion.NormalizarComparacion(
                camposIzq.TryGetValue(c.CampoIzquierda, out var a) ? a : null, c.Normalizacion);
            var vd = Normalizacion.NormalizarComparacion(
                derecha.Campos.TryGetValue(c.CampoDerecha, out var b) ? b : null, c.Normalizacion);
            if (!string.Equals(vi, vd, StringComparison.Ordinal))
                diffs.Add(c.CampoIzquierda);
        }
        return diffs;
    }

    /// <summary>
    /// Motivo legible por clase para el ledger. No reemplaza el campo Accion (que dice qué
    /// hizo el router); explica el "por qué" de la clasificación. Para C3 se listan los campos
    /// que difieren; para C2 se dice si hubo campos comparados o no.
    /// </summary>
    private static string MotivoDe(
        string codigo, List<ReconciliacionCampo> camposComp, List<string>? diffs) => codigo switch
    {
        "C1" => "no existe en el destino",
        "C6" => "destino sin claves útiles (alta inicial)",
        "C5" => "clave nula tras normalizar",
        "C7" => "coincide con varias filas del destino (ambiguo)",
        "C2" => camposComp.Count == 0
                    ? "existe en el destino; sin campos comparados"
                    : $"existe en el destino; coincide en {camposComp.Count} campo(s) comparado(s)",
        "C3" => "difiere en: " + string.Join(", ", diffs ?? new List<string>()),
        _    => codigo,
    };

    /// <summary>
    /// Entre las filas del grupo que aportan la PRIMERA parte de <c>CampoClave_Izquierda</c>
    /// (en una clave simple es el propio campo; en 'firstName;lastName' es 'firstName'),
    /// coloca la que matchea <c>CampoPreferencia_Izquierda == ValorPreferencia_Izquierda</c>
    /// como primera de su endpoint, de modo que tanto el EntityKey como el campo de salida
    /// (p. ej. <c>documents[].number</c>) usen la MISMA fila (ep10: cuil isPrimary, no DNI).
    /// Con clave simple o sin CampoPreferencia configurado es un no-op.
    /// </summary>
    private static void ReordenarPorPreferencia(List<StagingRow> grupo, ReconciliacionConfig rec)
    {
        if (string.IsNullOrEmpty(rec.CampoPreferencia_Izquierda)) return;

        // El endpoint de referencia es el que aporta la primera parte de la clave.
        var campoPrimera = rec.CamposClaveIzquierda().FirstOrDefault() ?? rec.CampoClave_Izquierda;
        if (string.IsNullOrEmpty(campoPrimera)) return;

        var epClave = grupo.FirstOrDefault(f => f.Campos.ContainsKey(campoPrimera))?.EndpointID;
        if (epClave is null) return;

        var candidatas = grupo
            .Where(f => f.EndpointID == epClave && f.Campos.ContainsKey(campoPrimera))
            .ToList();
        if (candidatas.Count < 2) return; // sin ambigüedad de filas

        var preferida = candidatas.FirstOrDefault(f =>
            f.Campos.TryGetValue(rec.CampoPreferencia_Izquierda!, out var pv) &&
            string.Equals((pv ?? "").Trim(), (rec.ValorPreferencia_Izquierda ?? "").Trim(),
                          StringComparison.OrdinalIgnoreCase));
        if (preferida is null) return; // sin preferencia clara → dejar orden natural

        // Reubicar la preferida justo antes de la primera fila de su endpoint.
        grupo.Remove(preferida);
        int idx = grupo.FindIndex(f => f.EndpointID == epClave);
        grupo.Insert(idx < 0 ? 0 : idx, preferida);
    }
}
