using System.Text.Json;
using IntegraRH.Core.Models;

namespace IntegraRH.Engine.Helpers;

/// <summary>
/// Generador de atajos navegables basado en tipo de error y contexto disponible.
/// Los atajos permiten redirigir al auditor a la página correcta para resolver el error.
/// </summary>
public static class AtaljoGenerator
{
    /// <summary>
    /// Genera información de atajo para un error específico.
    /// Devuelve ruta, tipo, contexto y estado del atajo.
    /// </summary>
    public static void GenerarAtajo(
        LogErrorDiagnostico error,
        long loteID,
        int interfaceID,
        int? endpointID = null,
        string? legajoId = null,
        List<string>? camposFaltantes = null,
        int? paso = null,
        int bloqueosValidacion = 0,
        string? detalleRaiz = null,
        List<Dictionary<string, object>>? detallesBloqueos = null)
    {
        // Defaults
        error.EstadoAtajo = "NO_APLICA";
        error.TipoAtajo = null;
        error.RutaAtajo = null;
        error.ContextoAtajo_JSON = null;

        switch (error.TipoError)
        {
            case "LEGAJO_INCOMPLETO":
                GenerarAtaljoLegajoIncompleto(error, legajoId, camposFaltantes, interfaceID);
                break;

            case "VALIDACION_FALLIDA":
                GenerarAtaljoValidacionFallida(error, interfaceID, camposFaltantes);
                break;

            case "RECONCILIACION_DEUDA":
                GenerarAtaljoReconciliacion(error, interfaceID, endpointID);
                break;

            case "PARAMETRO_FALTANTE":
                GenerarAtaljoParametroFaltante(error, interfaceID);
                break;

            case "DEPENDENCIA_FALLIDA":
                GenerarAtajoDependenciaFallida(error, endpointID);
                break;

            case "INBOUND_FALLO":
                GenerarAtaljoInboundFallo(error, loteID, paso);
                break;

            case "TRANSFORM_FALLO":
                GenerarAtaljoTransformFallo(error, loteID, paso, bloqueosValidacion, detalleRaiz, detallesBloqueos);
                break;

            case "OUTBOUND_FALLO":
                GenerarAtaljoOutboundFallo(error, loteID, paso);
                break;

            default:
                // Sin atajo específico
                error.EstadoAtajo = "NO_APLICA";
                break;
        }
    }

    /// <summary>
    /// Finaliza la generación de atajo una vez que se conoce el ID asignado en la BD.
    /// Debe llamarse DESPUÉS de InsertErrorDiagnosticoAsync.
    /// </summary>
    public static void FinalizarAtajoConId(LogErrorDiagnostico error)
    {
        if (string.IsNullOrEmpty(error.TipoAtajo))
            return;

        // Para INBOUND_FALLO y TRANSFORM_FALLO, generar la URL con el ID
        if (error.TipoAtajo == "INBOUND" || error.TipoAtajo == "TRANSFORM")
        {
            error.RutaAtajo = $"/error-resolver/{error.ErrorDiagnosticoID}";
        }
    }

    private static void GenerarAtaljoLegajoIncompleto(
        LogErrorDiagnostico error,
        string? legajoId,
        List<string>? camposFaltantes,
        int interfaceID)
    {
        if (string.IsNullOrEmpty(legajoId))
        {
            // No se puede navegar sin legajoId
            error.EstadoAtajo = "PENDIENTE_CONF";
            error.AccionRecomendada = "Completar legajo manualmente desde Alta Legajo (legajoId no disponible)";
            return;
        }

        error.TipoAtajo = "LEGAJO_INCOMPLETO";
        error.EstadoAtajo = "DISPONIBLE";
        error.RutaAtajo = $"/legajo-alta?legajoId={legajoId}&interfaceID={interfaceID}";

        var contexto = new
        {
            legajoId,
            interfaceID,
            camposFaltantes = camposFaltantes ?? new(),
            accion = "completar_campos"
        };

        error.ContextoAtajo_JSON = JsonSerializer.Serialize(contexto);
        error.AccionRecomendada = $"Ir a Alta Legajo y completar campos: {string.Join(", ", camposFaltantes ?? new())}";
    }

    private static void GenerarAtaljoValidacionFallida(
        LogErrorDiagnostico error,
        int interfaceID,
        List<string>? reglasRechazadas)
    {
        error.TipoAtajo = "VALIDACION_FALLIDA";
        error.EstadoAtajo = "DISPONIBLE";
        error.RutaAtajo = $"/validacion-detalle?interfaceID={interfaceID}";

        var contexto = new
        {
            interfaceID,
            reglasRechazadas = reglasRechazadas ?? new(),
            accion = "revisar_validacion"
        };

        error.ContextoAtajo_JSON = JsonSerializer.Serialize(contexto);
        error.AccionRecomendada = "Revisar configuración de reglas de validación en página de Validación";
    }

    private static void GenerarAtaljoReconciliacion(
        LogErrorDiagnostico error,
        int interfaceID,
        int? endpointID)
    {
        error.TipoAtajo = "RECONCILIACION";
        error.EstadoAtajo = "DISPONIBLE";
        error.RutaAtajo = $"/reconciliacion?interfaceID={interfaceID}";

        var contexto = new
        {
            interfaceID,
            endpointID,
            accion = "reconciliar_deuda"
        };

        error.ContextoAtajo_JSON = JsonSerializer.Serialize(contexto);
        error.AccionRecomendada = "Ir a Reconciliación para resolver la deuda pendiente";
    }

    private static void GenerarAtaljoParametroFaltante(
        LogErrorDiagnostico error,
        int interfaceID)
    {
        error.TipoAtajo = "PARAMETRO_FALTANTE";
        error.EstadoAtajo = "DISPONIBLE";
        error.RutaAtajo = $"/parametros-interfaz?interfaceID={interfaceID}";

        var contexto = new
        {
            interfaceID,
            accion = "configurar_parametro"
        };

        error.ContextoAtajo_JSON = JsonSerializer.Serialize(contexto);
        error.AccionRecomendada = "Configurar parámetro faltante en página de Parámetros de Interfaz";
    }

    private static void GenerarAtajoDependenciaFallida(
        LogErrorDiagnostico error,
        int? endpointID)
    {
        if (!endpointID.HasValue)
        {
            error.EstadoAtajo = "PENDIENTE_CONF";
            error.AccionRecomendada = "Revisar dependencia externa manualmente (endpointID no disponible)";
            return;
        }

        error.TipoAtajo = "DEPENDENCIA";
        error.EstadoAtajo = "DISPONIBLE";
        error.RutaAtajo = $"/integraciones-estado?endpointID={endpointID}";

        var contexto = new
        {
            endpointID,
            accion = "revisar_integracion"
        };

        error.ContextoAtajo_JSON = JsonSerializer.Serialize(contexto);
        error.AccionRecomendada = "Ir a Integraciones para revisar estado de dependencia externa";
    }

private static void GenerarAtaljoInboundFallo(
        LogErrorDiagnostico error,
        long loteID,
        int? paso)
    {
        error.TipoAtajo = "INBOUND";
        error.EstadoAtajo = "DISPONIBLE";
        // La RutaAtajo se asigna DESPUÉS de insertar (cuando se conoce el ID)
        error.RutaAtajo = null;

        var contexto = new
        {
            loteID,
            paso,
            accion = "revisar_inbound"
        };

        error.ContextoAtajo_JSON = JsonSerializer.Serialize(contexto);
        error.AccionRecomendada = $"Revisar paso de INBOUND (Paso {paso ?? 0}) y resolver el problema del endpoint";
    }

    private static void GenerarAtaljoTransformFallo(
        LogErrorDiagnostico error,
        long loteID,
        int? paso,
        int bloqueosValidacion = 0,
        string? detalleRaiz = null,
        List<Dictionary<string, object>>? detallesBloqueos = null)
    {
        error.TipoAtajo = "TRANSFORM";
        error.EstadoAtajo = "DISPONIBLE";
        // La RutaAtajo se asigna DESPUÉS de insertar (cuando se conoce el ID)
        error.RutaAtajo = null;

        var contexto = new
        {
            loteID,
            paso,
            bloqueosValidacion,
            detalleRaiz,
            detallesBloqueos = detallesBloqueos ?? new List<Dictionary<string, object>>(),
            accion = "revisar_transform"
        };

        error.ContextoAtajo_JSON = JsonSerializer.Serialize(contexto);
        error.AccionRecomendada = $"Revisar paso de TRANSFORM (Paso {paso ?? 0}) y resolver el problema de transformación";
    }

    private static void GenerarAtaljoOutboundFallo(
        LogErrorDiagnostico error,
        long loteID,
        int? paso)
    {
        error.TipoAtajo = "OUTBOUND";
        error.EstadoAtajo = "DISPONIBLE";
        error.RutaAtajo = $"/cola?loteID={loteID}";

        var contexto = new
        {
            loteID,
            paso,
            accion = "revisar_outbound"
        };

        error.ContextoAtajo_JSON = JsonSerializer.Serialize(contexto);
        error.AccionRecomendada = "Revisar payloads del lote en la cola de salida";
    }
}
