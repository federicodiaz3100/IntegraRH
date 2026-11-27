using IntegraRH.Core.Enums;
using IntegraRH.Core.Exceptions;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;
using Microsoft.Extensions.Logging;

namespace IntegraRH.Engine.Orchestration;

/// <summary>
/// Datos de un bloqueo que un paso reporta. El registrador completa la clave, el modo y el lote.
/// Sus campos siguen el diseño 3.2 (dominio, campo, valor crudo, motivo y causa).
/// </summary>
public sealed record IncidenciaBloqueo(
    string Dominio,
    int? DominioID,
    string CampoDestino,
    string? CampoLogico,
    string? ValorCrudo,
    string MotivoCodigo,
    string? Detalle,
    string Origen,
    int PasoOrden,
    string PasoNombre,
    int? ReconciliacionID,
    int? EndpointID_Destino,
    string? CausaDetalle,
    int? CausaPasoOrden);

/// <summary>
/// Registra incidencias desde los pasos del Engine (diseño 3.1). Nunca lanza hacia el paso: si la escritura
/// o la validación del motivo fallan, registra un log y devuelve null.
/// No cachea configuración: consulta el repositorio en cada llamada (decisión D8).
/// </summary>
public sealed class IncidenciaRegistrador(IRepository repo, ILogger<IncidenciaRegistrador>? logger = null)
{
    /// <summary>Largo máximo de ValorCrudo en Log_Incidencias. Lo que excede se trunca con "…".</summary>
    public const int LargoMaximoValorCrudo = 500;

    /// <summary>Registra un bloqueo y devuelve el id de la incidencia, o null si no se pudo registrar.</summary>
    public async Task<long?> RegistrarAsync(
        IntegrationContext ctx, string? tenantId, string legajo, IncidenciaBloqueo bloqueo, CancellationToken ct)
    {
        try
        {
            var tenant = tenantId?.Trim() ?? string.Empty;
            var leg = legajo.Trim();
            var valor = Truncar(bloqueo.ValorCrudo ?? string.Empty, ctx);
            var modo = IncidenciaReglas.ModoEjecucion(ctx.EsSimulacion);
            var clave = IncidenciaReglas.ClaveIdempotencia(
                ctx.InterfaceID, tenant, leg, bloqueo.Dominio, bloqueo.CampoDestino,
                bloqueo.MotivoCodigo, valor, modo);

            // La clave entra antes de escribir: un fallo de escritura no debe cerrar la incidencia por error.
            ctx.ClavesIncidenciaRegistradas.Add(clave);

            var registro = new IncidenciaRegistro(
                ClaveIdempotencia: clave,
                InterfaceID: ctx.InterfaceID,
                TenantId: tenant,
                Legajo: leg,
                Dominio: bloqueo.Dominio,
                DominioID: bloqueo.DominioID,
                CampoDestino: bloqueo.CampoDestino,
                CampoLogico: bloqueo.CampoLogico,
                ValorCrudo: valor,
                MotivoCodigo: bloqueo.MotivoCodigo,
                Detalle: bloqueo.Detalle,
                Origen: bloqueo.Origen,
                LoteID: ctx.LoteID,
                PasoOrden: bloqueo.PasoOrden,
                PasoNombre: bloqueo.PasoNombre,
                ModoEjecucion: modo,
                ReconciliacionID: bloqueo.ReconciliacionID,
                EndpointID_Destino: bloqueo.EndpointID_Destino,
                CausaDetalle: bloqueo.CausaDetalle,
                CausaPasoOrden: bloqueo.CausaPasoOrden);

            var (id, _) = await repo.RegistrarIncidenciaAsync(registro, ct);
            return id;
        }
        catch (IncidenciaConfiguracionException ex)
        {
            logger?.LogError(ex, "Incidencia no registrada: motivo {Motivo} en paso {Paso}.",
                bloqueo.MotivoCodigo, bloqueo.PasoNombre);
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogWarning(ex, "Incidencia no registrada para la interfaz {Interfaz}, motivo {Motivo}.",
                ctx.InterfaceID, bloqueo.MotivoCodigo);
            return null;
        }
    }

    /// <summary>
    /// Registra una fila por cada causa de ingesta que ningún transform consumió (diseño 3.8). Si una escritura
    /// falla, sigue con las demás.
    /// </summary>
    public async Task EscribirCausasSinConsumirAsync(IntegrationContext ctx, string? tenantId, string legajo, CancellationToken ct)
    {
        foreach (var causa in ctx.CausasIngesta.Values.Where(c => !c.Consumida).ToList())
        {
            await RegistrarAsync(ctx, tenantId, legajo, new IncidenciaBloqueo(
                Dominio: DominioIncidencia.VARIABLE.ToString(),
                DominioID: null,
                CampoDestino: causa.Variable,
                CampoLogico: null,
                ValorCrudo: causa.Variable,
                MotivoCodigo: causa.CodigoMotivo,
                Detalle: causa.Detalle,
                Origen: "INBOUND",
                PasoOrden: causa.PasoOrden,
                PasoNombre: causa.PasoNombre,
                ReconciliacionID: null,
                EndpointID_Destino: null,
                CausaDetalle: null,
                CausaPasoOrden: null), ct);
        }
    }

    /// <summary>
    /// Legajo de un grupo de staging: el valor de <paramref name="campoLegajo"/> (con Trim) en la primera fila.
    /// Devuelve cadena vacía si no hay campo de legajo configurado, si el grupo está vacío o si la fila no lo tiene.
    /// </summary>
    public static string LegajoDe(IList<StagingRow> grupo, string? campoLegajo)
    {
        if (string.IsNullOrEmpty(campoLegajo) || grupo.Count == 0) return string.Empty;
        return grupo[0].Campos.TryGetValue(campoLegajo, out var valor) ? valor?.Trim() ?? string.Empty : string.Empty;
    }

    /// <summary>Registra un bloqueo de campo del armado de entidad (diseño 3.2, T12 y T17).</summary>
    public Task<long?> RegistrarMapeoAsync(
        IntegrationContext ctx, string? tenantId, string legajo,
        EntidadJsonBuilder.IncidenciaMapping mapeo, int? reconciliacionID, int? endpointDestino, CancellationToken ct) =>
        RegistrarAsync(ctx, tenantId, legajo, new IncidenciaBloqueo(
            Dominio: mapeo.Dominio ?? mapeo.CampoDestino,
            DominioID: null,
            CampoDestino: mapeo.CampoDestino,
            CampoLogico: mapeo.CampoLogico,
            ValorCrudo: mapeo.ValorCrudo,
            MotivoCodigo: mapeo.MotivoCodigo,
            Detalle: mapeo.Detalle,
            Origen: "TRANSFORM",
            PasoOrden: ctx.PasoOrden,
            PasoNombre: ctx.PasoNombre,
            ReconciliacionID: reconciliacionID,
            EndpointID_Destino: endpointDestino,
            CausaDetalle: null,
            CausaPasoOrden: null), ct);

    /// <summary>Trunca ValorCrudo a LargoMaximoValorCrudo caracteres, con "…" al final, y lo avisa en el log.</summary>
    private string Truncar(string valor, IntegrationContext ctx)
    {
        if (valor.Length <= LargoMaximoValorCrudo) return valor;
        logger?.LogWarning("ValorCrudo truncado a {Largo} caracteres en la interfaz {Interfaz}.",
            LargoMaximoValorCrudo, ctx.InterfaceID);
        return valor[..(LargoMaximoValorCrudo - 1)] + "…";
    }
}
