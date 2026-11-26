using System.Globalization;
using System.Text.Json.Nodes;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;
using Microsoft.Extensions.Logging;

namespace IntegraRH.Engine.Orchestration;

/// <summary>
/// Handler <c>EstructurasVisma</c> de IF_ESTRUCTURAS (SSFF → Visma). Por cada dominio de
/// estructura del empleado, toma el valor del EmpJob o del picklist, lo traduce a idStructure
/// con el crosswalk de equivalencias, lo clasifica contra el historial de Visma y encola un POST
/// (C1) o un PUT (C3). Toda la configuración (endpoints, tipos, motivos, fecha abierta, acciones)
/// sale de la base; en código quedan solo los nombres de campo de la API y los valores de enum.
/// </summary>
public sealed class EstructurasVismaTransform : ITransformStep
{
    public string HandlerName => "EstructurasVisma";

    private const string RolEmpleado = "EMPLEADO";
    private const string RolHistorial = "HISTORIAL";
    private const string RolDominio = "DOMINIO";
    private const string RolPendiente = "PENDIENTE";
    private const string RolFechaInicio = "FECHA_INICIO";
    private const string RolFechaFin = "FECHA_FIN";
    private const string OperacionAlta = "ALTA";
    private const string OperacionModificacion = "MODIFICACION";
    private const string CampoIdStructure = "idStructure";
    private const string AccionEnqueue = "ENQUEUE";

    private readonly IRepository _repo;
    private readonly ILogger<EstructurasVismaTransform> _log;

    public EstructurasVismaTransform(IRepository repo, ILogger<EstructurasVismaTransform> log)
    {
        _repo = repo;
        _log = log;
    }

    public async Task<StepResult> ExecuteAsync(
        IntegrationContext ctx, int? endpointIdDestino, CancellationToken ct = default)
    {
        var tenant = ctx.TenantPaso;
        if (string.IsNullOrWhiteSpace(tenant))
            return StepResult.Fail("[Estructuras] El paso no tiene tenant configurado.");
        if (ctx.ReconciliacionID is not int recId)
            return StepResult.Fail("[Estructuras] El paso requiere la reconciliación de estructuras.");
        var rec = await _repo.GetReconciliacionPorIdAsync(recId, ct);
        if (rec is null || rec.InterfaceID != ctx.InterfaceID)
            return StepResult.Fail($"[Estructuras] La reconciliación {recId} no existe para la interfaz {ctx.InterfaceID}.");

        // ── Configuración: validada antes de leer o encolar nada ──
        var endpoints = await _repo.GetEstructurasEndpointsAsync(tenant, ct);
        var epEmpleado = endpoints.FirstOrDefault(e => e.Rol == RolEmpleado)?.EndpointID;
        var epHistorial = endpoints.FirstOrDefault(e => e.Rol == RolHistorial)?.EndpointID;
        if (epEmpleado is null || epHistorial is null)
            return StepResult.Fail("[Estructuras] Config_EstructurasEndpoints incompleta para el tenant.");

        var filas = (await _repo.GetEstructurasDominiosAsync(tenant, ct)).Where(d => d.EsActivo).ToList();
        var dominios = filas.Where(d => d.Rol == RolDominio).ToList();
        var pendientes = filas.Where(d => d.Rol == RolPendiente).ToList();
        var fechaInicioCfg = filas.SingleOrDefault(d => d.Rol == RolFechaInicio);
        var fechaFinCfg = filas.SingleOrDefault(d => d.Rol == RolFechaFin);
        if (dominios.Count == 0 || fechaInicioCfg is null || fechaFinCfg is null
            || dominios.Any(d => d.IdTypeStructure is null || d.DominioID is null))
            return StepResult.Fail("[Estructuras] Config_EstructurasDominio incompleta: faltan dominios, tipos o fechas.");

        var operaciones = await _repo.GetEstructurasOperacionesAsync(tenant, ct);
        var alta = operaciones.FirstOrDefault(o => o.Operacion == OperacionAlta);
        var modificacion = operaciones.FirstOrDefault(o => o.Operacion == OperacionModificacion);
        if (alta is null || modificacion is null || alta.FechaFinAbierta != modificacion.FechaFinAbierta)
            return StepResult.Fail("[Estructuras] Config_EstructurasOperacion incompleta o con fecha abierta distinta.");
        var fechaFinAbierta = alta.FechaFinAbierta;

        var acciones = (await _repo.GetReconciliacionAccionesAsync(rec.ReconciliacionID, ct))
            .Where(a => a.EsActivo)
            .GroupBy(a => a.Codigo.ToUpperInvariant())
            .ToDictionary(g => g.Key, g => g.First());

        // ── Lecturas: cada endpoint debe estar leído y no fallido ──
        var endpointsNecesarios = new List<int> { epEmpleado.Value, epHistorial.Value };
        endpointsNecesarios.AddRange(dominios.Select(d => d.EndpointIDOrigen));
        endpointsNecesarios.AddRange(pendientes.Select(p => p.EndpointIDOrigen));
        foreach (var ep in endpointsNecesarios.Distinct())
            if (ctx.EndpointsConLecturaFallida.Contains(ep))
                return StepResult.Fail($"[Estructuras] Lectura fallida en el endpoint {ep}; no se encola nada.");

        if (!ctx.EndpointsLeidos.Contains(epEmpleado.Value))
            return StepResult.Fail("[Estructuras] El EmpJob del empleado no fue leído en este lote.");
        if (!ctx.EndpointsLeidos.Contains(epHistorial.Value))
        {
            // Sin historial no se puede decidir C1/C2/C3: en simulación el paso se omite, en real falla.
            if (ctx.EsSimulacion)
                return new StepResult
                {
                    Exitoso = true, Omitido = true,
                    ResumenPaso = "[Estructuras] Historial de Visma no leído en simulación: paso omitido, nada encolado."
                };
            return StepResult.Fail("[Estructuras] El historial de estructuras de Visma no fue leído; no se decide con historial parcial.");
        }

        var lote = await _repo.GetStagingLoteAsync(ctx.LoteID, ct);
        var empleados = lote.Where(f => f.EndpointID == epEmpleado.Value).ToList();
        if (empleados.Count != 1)
            return StepResult.Fail($"[Estructuras] EmpJob: se esperaba 1 fila y hay {empleados.Count}.");
        var emp = empleados[0];

        var fechaInicio = Normalizacion.AplicarTransformacion(Campo(emp, fechaInicioCfg.CampoOrigen), "fecha_dia");
        if (fechaInicio is null)
            return StepResult.Fail("[Estructuras] startDate del EmpJob vacío o no parseable; no se encola nada.");
        var fechaFin = Normalizacion.AplicarTransformacion(Campo(emp, fechaFinCfg.CampoOrigen), "fecha_dia");
        if (fechaFin is null)
            return StepResult.Fail("[Estructuras] endDate del EmpJob no parseable; no se encola nada.");
        // Fecha abierta: se envía null, no una fecha centinela.
        string? endDateBody = fechaFin == fechaFinAbierta ? null : fechaFin + "T00:00:00";

        // ── Historial: validación única de campos y clave ──
        var tiposConfig = dominios.Select(d => d.IdTypeStructure!.Value).ToHashSet();
        var historial = new List<FilaHistorial>();
        var detalle = new List<ReconciliacionDetalle>();
        foreach (var h in lote.Where(f => f.EndpointID == epHistorial.Value))
        {
            var tipoOk = int.TryParse(Campo(h, "idTypeStructure"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var tipo) && tipo > 0;
            var structOk = long.TryParse(Campo(h, "idStructure"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var structure) && structure > 0;
            var inicioNorm = Normalizacion.AplicarTransformacion(Campo(h, "startDate"), "fecha_dia");
            if (!tipoOk || !structOk || inicioNorm is null)
                return StepResult.Fail("[Estructuras] Historial de Visma: idTypeStructure, idStructure o startDate inválido.");

            long? idFila = null;
            var idTexto = Campo(h, "id");
            if (!string.IsNullOrEmpty(idTexto))
            {
                if (!long.TryParse(idTexto, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idValor) || idValor <= 0)
                    return StepResult.Fail("[Estructuras] Historial de Visma: id inválido.");
                idFila = idValor;
            }

            if (!tiposConfig.Contains(tipo))
            {
                detalle.Add(Detalle(ctx, rec.ReconciliacionID, $"{tipo};{inicioNorm}", $"{tipo};{inicioNorm}",
                    "C4", "C4", null, "tipo de estructura fuera de la configuración; no se modifica"));
                continue;
            }
            historial.Add(new FilaHistorial(idFila, tipo, structure, inicioNorm));
        }

        // ── Crosswalk de equivalencias para el tenant del paso ──
        var catalogo = await _repo.GetCatalogoDominiosAsync(ct);
        var equivalencias = await _repo.GetCodigoEquivalenciasAsync(tenant, soloVigentes: true, ct: ct);
        var crosswalk = CrosswalkResolver.Construir(catalogo, equivalencias,
            (dominio, campo) => _log.LogWarning(
                "[Estructuras] Lote {Lote}, tenant {Tenant}: {Dominio}:{Campo} sin equivalencia activa.",
                ctx.LoteID, tenant, dominio, campo));

        var encolados = 0; var sinCambio = 0; var bloqueadas = 0; var cuarentena = 0; var omitidas = 0;

        // ── Picklists sin dominio: se registran y se bloquean (área de personal) ──
        foreach (var pend in pendientes)
        {
            var filasPend = lote.Where(f => f.EndpointID == pend.EndpointIDOrigen).ToList();
            var motivo = filasPend.Count == 0
                ? "pendiente: picklist sin dato"
                : "pendiente: sin dominio ni equivalencia";
            bloqueadas++;
            detalle.Add(Detalle(ctx, rec.ReconciliacionID, pend.Codigo, pend.Codigo, pend.Codigo, "BLOQUEADA", null, motivo));
        }

        // ── Dominios: valor de origen → idStructure ──
        var valoresDominio = new List<(EstructuraDominioConfig Dom, long IdStructure)>();
        foreach (var dom in dominios)
        {
            var fuente = dom.EndpointIDOrigen == epEmpleado.Value
                ? empleados
                : lote.Where(f => f.EndpointID == dom.EndpointIDOrigen).ToList();
            var tipoClave = $"{dom.IdTypeStructure};{fechaInicio}";
            string? motivoBloqueo = null;
            long idStructure = 0;

            if (fuente.Count != 1)
                motivoBloqueo = fuente.Count == 0 ? "sin dato de origen" : "varias filas de origen";
            else
            {
                var valor = Campo(fuente[0], dom.CampoOrigen);
                if (string.IsNullOrEmpty(valor))
                    motivoBloqueo = "valor de origen vacío";
                else
                {
                    var codigoDominio = catalogo.FirstOrDefault(c => c.DominioID == dom.DominioID)?.Codigo ?? string.Empty;
                    var destino = crosswalk.Resolver(codigoDominio, CampoIdStructure, valor);
                    if (destino is null
                        || !long.TryParse(destino, NumberStyles.Integer, CultureInfo.InvariantCulture, out idStructure)
                        || idStructure <= 0)
                        motivoBloqueo = "sin equivalencia activa";
                }
            }

            if (motivoBloqueo is not null)
            {
                bloqueadas++;
                detalle.Add(Detalle(ctx, rec.ReconciliacionID, tipoClave, tipoClave, dom.Codigo, "BLOQUEADA", null, motivoBloqueo));
                continue;
            }
            valoresDominio.Add((dom, idStructure));
        }

        // ── Clasificar, armar el body y enrutar cada estructura ──
        foreach (var (dom, idStructure) in valoresDominio)
        {
            var tipoClave = $"{dom.IdTypeStructure};{fechaInicio}";
            var clas = EstructurasReconciliacion.Clasificar(dom.IdTypeStructure!.Value, fechaInicio, idStructure, historial);
            var operacion = clas.Clase == EstructurasReconciliacion.C3 ? modificacion : alta;

            if (clas.Clase == EstructurasReconciliacion.Bloqueada)
            {
                bloqueadas++;
                detalle.Add(Detalle(ctx, rec.ReconciliacionID, tipoClave, tipoClave, dom.Codigo, "BLOQUEADA", null, clas.Motivo));
                continue;
            }
            if (clas.Clase == EstructurasReconciliacion.C7)
            {
                cuarentena++;
                detalle.Add(Detalle(ctx, rec.ReconciliacionID, tipoClave, tipoClave, dom.Codigo, "CUARENTENA", null, clas.Motivo));
                continue;
            }
            if (clas.Clase == EstructurasReconciliacion.C2)
            {
                sinCambio++;
                detalle.Add(Detalle(ctx, rec.ReconciliacionID, tipoClave, tipoClave, dom.Codigo, "SKIP", null, clas.Motivo));
                continue;
            }

            // C1 (POST sin id) o C3 (PUT con el id de la fila de Visma).
            if (!acciones.TryGetValue(clas.Clase, out var accion))
            {
                omitidas++;
                detalle.Add(Detalle(ctx, rec.ReconciliacionID, tipoClave, tipoClave, dom.Codigo, "OMITIDA", null,
                    "sin acción configurada para " + clas.Clase));
                continue;
            }
            if (!accion.Accion.Equals(AccionEnqueue, StringComparison.OrdinalIgnoreCase) || accion.EndpointID_Destino is null)
            {
                omitidas++;
                detalle.Add(Detalle(ctx, rec.ReconciliacionID, tipoClave, tipoClave, dom.Codigo, "OMITIDA", accion.EndpointID_Destino,
                    "acción " + clas.Clase + " sin ENQUEUE a un destino"));
                continue;
            }

            var destinoAccion = accion.EndpointID_Destino.Value;
            var cuerpo = new JsonObject();
            if (clas.IdFila is long idFila) cuerpo["id"] = idFila;
            cuerpo["idEmployee"] = "{{idEmployee}}";
            cuerpo["idReasonType"] = operacion!.IdReasonType;
            cuerpo["idStructure"] = idStructure;
            cuerpo["startDate"] = fechaInicio + "T00:00:00";
            cuerpo["endDate"] = endDateBody is null ? null : JsonValue.Create(endDateBody);
            cuerpo["reason"] = operacion.Reason;

            try
            {
                var endpointDestino = await _repo.GetEndpointAsync(destinoAccion, ct);
                var (json, pathVariables) = await new InterfaceVariableResolver(_repo, ctx, tenant)
                    .ResolverJsonAsync(cuerpo.ToJsonString(),
                        endpointDestino is null ? null : IntegraRH.Engine.Http.UrlBuilder.Build(endpointDestino), ct);
                await _repo.EnqueueOutboundAsync(ctx.LoteID, ctx.InterfaceID, destinoAccion, json, pathVariables, ct);
                encolados++;
                detalle.Add(Detalle(ctx, rec.ReconciliacionID, tipoClave, tipoClave, dom.Codigo, AccionEnqueue, destinoAccion, clas.Motivo));
            }
            catch (VariableNoDisponibleException ex) when (ctx.EsSimulacion && ex.Pendiente)
            {
                omitidas++;
                detalle.Add(Detalle(ctx, rec.ReconciliacionID, tipoClave, tipoClave, dom.Codigo, "OMITIDA", destinoAccion, ex.Message));
            }
            catch (VariableNoDisponibleException ex)
            {
                bloqueadas++;
                detalle.Add(Detalle(ctx, rec.ReconciliacionID, tipoClave, tipoClave, dom.Codigo, "BLOQUEADA", destinoAccion, ex.Message));
            }
        }

        try
        {
            await _repo.RegistrarReconciliacionDetalleAsync(ctx.LoteID, ctx.InterfaceID, rec.ReconciliacionID, detalle, ct);
        }
        catch (Exception ex)
        {
            // El ledger es observabilidad: su fallo no invalida lo ya decidido.
            _log.LogWarning(ex, "[Estructuras] Lote {Lote}: no se pudo registrar el detalle de reconciliación.", ctx.LoteID);
        }

        _log.LogInformation(
            "[Estructuras] Lote {Lote}: encolados={Enq}, sin cambio={Sin}, bloqueados={Blq}, cuarentena={Cua}, omitidos={Omi}.",
            ctx.LoteID, encolados, sinCambio, bloqueadas, cuarentena, omitidas);

        return new StepResult
        {
            Exitoso = true,
            RegistrosAfectados = encolados,
            RegistrosSalida = encolados,
            BloqueosValidacion = bloqueadas,
            ResumenPaso = $"Estructuras: encolados {encolados}, sin cambio {sinCambio}, bloqueados {bloqueadas}, " +
                          $"cuarentena {cuarentena}, omitidos {omitidas}."
        };
    }

    private static string? Campo(StagingRow fila, string nombre) =>
        fila.Campos.TryGetValue(nombre, out var valor) ? valor?.Trim() : null;

    private static ReconciliacionDetalle Detalle(
        IntegrationContext ctx, int reconciliacionID, string claveNegocio, string claveNormalizada,
        string codigo, string accion, int? endpointDestino, string motivo) => new()
    {
        LoteID = ctx.LoteID,
        InterfaceID = ctx.InterfaceID,
        ReconciliacionID = reconciliacionID,
        ClaveNegocio = claveNegocio,
        ClaveNormalizada = claveNormalizada,
        Codigo = codigo,
        Accion = accion,
        EndpointID_Destino = endpointDestino,
        Motivo = motivo
    };
}
