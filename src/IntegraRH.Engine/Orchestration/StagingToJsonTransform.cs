using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;

namespace IntegraRH.Engine.Orchestration;

/// <summary>
/// Transform genérico y configurable: consolida registros de varios endpoints
/// inbound del lote en un JSON por entidad de negocio, y encola un payload por
/// entidad en Outbound_PayloadQueue.
///
/// Totalmente configurable vía Config_TransformMappings (no requiere recompilar):
///   - Cada fila define un campo del JSON de salida (CampoDestino) que toma su
///     valor del NombreCampoOrigen de un EndpointIDOrigen.
///   - Los campos marcados EsClaveConsolidacion forman la clave por la que se
///     agrupan (join N:1) los registros de los distintos endpoints.
///   - RutaDestino permite anidar el campo en el JSON (ej: 'person.name').
///
/// Unidad de entrega configurable en el endpoint destino (Config_EndpointParams):
///   - Por defecto: un payload por entidad consolidada (ideal para APIs, una
///     petición por registro).
///   - Parametro 'PayloadPorLote' = true/1: UN solo payload con el array JSON de
///     todas las entidades del lote (ideal para destinos file://: un archivo por
///     corrida con todas las novedades).
///   - Parametro 'EnvelopeInformativo' = true/1 (solo modo lote): el array se
///     envuelve en { meta, registros } con contadores del lote (recibidos/nuevos/
///     modificados/sin cambios/entregadas/descartadas por filtro) para trazabilidad
///     y reconciliación del consumidor.
///
/// Join: left por clave de consolidación. Si un endpoint no tiene registro para
/// una clave, sus campos quedan null (no se descarta la entidad).
///
/// Se referencia desde Config_InterfaceSteps con:
///   TipoPaso = 'CONSOLIDATE_TRANSFORM', TransformHandler = 'StagingToJson',
///   EndpointID_Outbound = &lt;endpoint destino&gt;, Filtro = condiciones opcionales
///   ('campo op valor' separados por ';') que la entidad consolidada debe cumplir
///   para ser entregada. Ver <see cref="FiltroCondiciones"/>.
/// </summary>
public class StagingToJsonTransform : ITransformStep
{
    public string HandlerName => "StagingToJson";

    private readonly IRepository _repo;
    private readonly ILogger<StagingToJsonTransform> _log;
    private readonly IncidenciaRegistrador? _incidencias;

    public StagingToJsonTransform(IRepository repo, ILogger<StagingToJsonTransform> log, IncidenciaRegistrador? incidencias = null)
    {
        _repo = repo;
        _log = log;
        _incidencias = incidencias;
    }

    /// <summary>Registra cada bloqueo de la entidad como incidencia (T17, diseño 2.1). Nunca lanza.</summary>
    private async Task RegistrarBloqueosAsync(
        IntegrationContext ctx, IList<StagingRow> grupo, IEnumerable<EntidadJsonBuilder.IncidenciaMapping> bloqueos,
        int? endpointDestino, CancellationToken ct)
    {
        if (_incidencias is null) return;
        try
        {
            var cfg = await _repo.GetIncidenciaInterfaceConfigAsync(ctx.InterfaceID, ct);
            var legajo = IncidenciaRegistrador.LegajoDe(grupo, cfg?.CampoLegajo);
            foreach (var bloqueo in bloqueos)
                await _incidencias.RegistrarMapeoAsync(ctx, ctx.TenantPaso, legajo, bloqueo, null, endpointDestino, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "[Transform] Lote {Lote}: no se pudieron registrar las incidencias de una entidad bloqueada.",
                ctx.LoteID);
        }
    }

    public async Task<StepResult> ExecuteAsync(
        IntegrationContext ctx, int? endpointIdDestino, CancellationToken ct = default)
    {
        try
        {
            var mappings = await _repo.GetTransformMappingsAsync(ctx.InterfaceID, ct);
            if (mappings.Count == 0)
                return StepResult.Fail(
                    $"[Transform] No hay Config_TransformMappings para la interfaz {ctx.InterfaceID}.");

            if (!endpointIdDestino.HasValue)
                return StepResult.Fail("[Transform] El paso no tiene EndpointID_Outbound (destino).");

            mappings = mappings.Where(m => m.EndpointID_Destino is null ||
                m.EndpointID_Destino == endpointIdDestino).ToList();

            // Crosswalk de traducción (token xlate:) pre-resuelto para el tenant del paso. El builder
            // es estático/puro: el lookup contra Config_CodigoEquivalencias se hace acá, una sola vez,
            // y sólo si alguna mapping usa xlate: (ver CrosswalkResolver.CargarAsync).
            var crosswalk = await CrosswalkResolver.CargarAsync(_repo, mappings, ctx.TenantPaso, ct,
                (dominio, campo) => _log.LogWarning(
                    "[Crosswalk] Lote {Lote}, tenant {Tenant}: xlate:{Dominio}:{Campo} sin coincidencia; se aplica la política configurada del mapping.",
                    ctx.LoteID, ctx.TenantPaso, dominio, campo));

            // Filtro del paso (Config_InterfaceSteps.Filtro): condiciones que debe
            // cumplir la entidad consolidada para ser entregada. Vacío = pasan todas.
            List<FiltroCondiciones.Condicion> condiciones;
            try
            {
                condiciones = FiltroCondiciones.Parsear(ctx.FiltroPaso);
            }
            catch (FormatException ex)
            {
                return StepResult.Fail($"[Transform] {ex.Message}");
            }

            var clavesMap = mappings.Where(m => m.EsClaveConsolidacion).ToList();
            if (clavesMap.Count == 0)
                return StepResult.Fail(
                    "[Transform] Ningún Config_TransformMappings tiene EsClaveConsolidacion=1.");

            // Filas de staging del lote (NombreCampo -> valor por endpoint)
            var filas = await _repo.GetStagingLoteAsync(ctx.LoteID, ct);
            if (filas.Count == 0)
            {
                _log.LogInformation("[Transform] Lote {Lote}: staging vacío, nada que consolidar.", ctx.LoteID);
                return StepResult.Ok(0);
            }

            // ── Agrupar por clave de consolidación ────────────────────────────
            // La clave se define por NOMBRE de campo (no por endpoint): cada fila,
            // venga del endpoint que venga, aporta su valor para esos nombres de campo.
            // Así los registros de distintos endpoints que comparten el mismo valor de
            // clave (ej. entityId) se unen (join N:1). Una fila que no tiene el campo
            // clave queda fuera del agrupamiento.
            var nombresClave = clavesMap
                .OrderBy(k => k.Orden)
                .Select(k => k.NombreCampoOrigen)
                .Distinct()
                .ToList();

            string ClaveDeFila(StagingRow fila)
            {
                var partes = new List<string>();
                foreach (var nombre in nombresClave)
                {
                    if (!fila.Campos.TryGetValue(nombre, out var v) || string.IsNullOrEmpty(v))
                        return ""; // la fila no aporta esta parte de la clave → no agrupa
                    partes.Add(v);
                }
                return string.Join("||", partes);
            }

            // Agrupar filas por su clave (solo las que aportan clave no vacía)
            var grupos = new Dictionary<string, List<StagingRow>>();
            foreach (var fila in filas)
            {
                var clave = ClaveDeFila(fila);
                if (string.IsNullOrEmpty(clave)) continue; // endpoint que no aporta clave en esta fila
                if (!grupos.TryGetValue(clave, out var lista))
                    grupos[clave] = lista = new List<StagingRow>();
                lista.Add(fila);
            }

            if (grupos.Count == 0)
                return StepResult.Fail(
                    "[Transform] No se pudo derivar ninguna clave de consolidación de los datos. " +
                    "Verificar que NombreCampoOrigen de las claves coincida con los field mappings.");

            // ── Construir un JSON por entidad y encolar ───────────────────────
            // Modo lote: el destino declara 'PayloadPorLote' → un único payload
            // con el array de todas las entidades (un archivo por corrida en file://).
            var destino = await _repo.GetEndpointAsync(endpointIdDestino.Value, ct);
            var payloadPorLote = destino?.Params.Any(p =>
                string.Equals(p.NombreParametro?.Trim(), "PayloadPorLote", StringComparison.OrdinalIgnoreCase)
                && EsVerdad(p.ValorParametro)) == true;
            // Envelope informativo (solo modo lote): el array se envuelve en
            // { meta, registros } con contadores del lote para trazabilidad/reconciliación.
            var envelope = destino?.Params.Any(p =>
                string.Equals(p.NombreParametro?.Trim(), "EnvelopeInformativo", StringComparison.OrdinalIgnoreCase)
                && EsVerdad(p.ValorParametro)) == true;

            int encolados = 0;
            int descartadas = 0, bloqueadas = 0;
            var faltantes = new HashSet<string>();
            var entidades = new List<JsonObject>();
            foreach (var (clave, filasGrupo) in grupos)
            {
                ct.ThrowIfCancellationRequested();

                // Filtro del paso: se evalúa sobre los campos de origen de la entidad
                // (mismos nombres que NombreCampoOrigen de los mappings).
                if (condiciones.Count > 0)
                {
                    var camposEntidad = FiltroCondiciones.NormalizarCampos(
                        filasGrupo.SelectMany(f => f.Campos));
                    if (!FiltroCondiciones.Cumple(camposEntidad, condiciones))
                    {
                        descartadas++;
                        continue;
                    }
                }

                var construida = EntidadJsonBuilder.ConstruirValidada(mappings, filasGrupo, crosswalk);
                var raiz = construida.Entidad;
                // Informativas (T24, T25): se registran sin bloquear el envío.
                await RegistrarBloqueosAsync(ctx, filasGrupo, construida.Informativas, endpointIdDestino, ct);
                var incidenciasEntidad = construida.Incidencias.ToList();
                var obligatorios = EntidadJsonBuilder.ValidarObligatorios(raiz, mappings, construida.Incidencias);
                incidenciasEntidad.AddRange(obligatorios);
                var errores = incidenciasEntidad.Select(i => i.ToString()).ToList();
                if (errores.Count > 0)
                {
                    bloqueadas++;
                    ctx.HuboErroresValidacion = true;
                    await RegistrarBloqueosAsync(ctx, filasGrupo, incidenciasEntidad, endpointIdDestino, ct);
                    faltantes.UnionWith(errores);
                    _log.LogWarning("[Transform] Lote {Lote}: entidad bloqueada: {Motivos}",
                        ctx.LoteID, string.Join("; ", errores));
                    continue;
                }

                if (payloadPorLote)
                {
                    entidades.Add(raiz);
                }
                else
                {
                    var payloadJson = raiz.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
                    await _repo.EnqueueOutboundAsync(
                        ctx.LoteID, ctx.InterfaceID, endpointIdDestino.Value, payloadJson, null, ct);
                    encolados++;
                }
            }

            if (payloadPorLote && entidades.Count > 0)
            {
                var arreglo = new JsonArray(entidades.ToArray());
                JsonNode salida = arreglo;
                if (envelope)
                {
                    salida = new JsonObject
                    {
                        ["meta"] = new JsonObject
                        {
                            ["loteID"] = ctx.LoteID,
                            ["interfaz"] = ctx.NombreInterface,
                            ["generadoEn"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
                            ["recibidos"] = ctx.Auditoria.Recibidos,
                            ["nuevos"] = ctx.Auditoria.Nuevos,
                            ["modificados"] = ctx.Auditoria.Modificados,
                            ["sinCambios"] = ctx.Auditoria.SinCambios,
                            ["entidadesEntregadas"] = entidades.Count,
                            ["descartadasPorFiltro"] = descartadas,
                            ["bloqueadasPorValidacion"] = bloqueadas
                        },
                        ["registros"] = arreglo
                    };
                }
                var payloadJson = salida.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
                await _repo.EnqueueOutboundAsync(
                    ctx.LoteID, ctx.InterfaceID, endpointIdDestino.Value, payloadJson, null, ct);
                encolados = 1;
            }

            _log.LogInformation(
                "[Transform] Lote {Lote}: {Grupos} entidades consolidadas, {Desc} descartadas por filtro → {Enc} payloads encolados ({Modo}).",
                ctx.LoteID, grupos.Count, descartadas, encolados, payloadPorLote ? "modo lote" : "modo entidad");

            // Embudo del paso para el log: 68 entidades entraron, 24 salieron, 44 descartadas.
            var resultado = StepResult.Ok(encolados);
            resultado.BloqueosValidacion = bloqueadas;
            if (bloqueadas > 0)
                resultado.DetalleError = $"{bloqueadas} entidad(es) bloqueada(s). Datos ausentes, inválidos o sin equivalencia: {string.Join(", ", faltantes)}";
            resultado.RegistrosEntrada = grupos.Count;
            resultado.RegistrosSalida = grupos.Count - descartadas - bloqueadas;
            resultado.RegistrosDescartados = descartadas;
            return resultado;
        }
        catch (Exception ex)
        {
            return StepResult.Fail($"[Transform] {ex.Message}");
        }
    }

    /// <summary>
    /// Interpreta un valor de configuración booleano tolerante a variantes
    /// ("1", "true", "yes", "si"/"sí", sin distinción de mayúsculas).
    /// </summary>
    private static bool EsVerdad(string? valor) =>
        valor?.Trim().ToLowerInvariant() is "1" or "true" or "yes" or "si" or "sí";
}
