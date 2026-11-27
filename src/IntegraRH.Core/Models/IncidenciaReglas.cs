using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace IntegraRH.Core.Models;

/// <summary>
/// Reglas puras del módulo de incidencias: clave de idempotencia, modo de ejecución,
/// filtro de tenant en reproceso y decisión de cierre (diseño 3.3, 3.1, 3.6 y 3.7).
/// </summary>
public static class IncidenciaReglas
{
    /// <summary>Clave de la corrida de reproceso de legajo en Config_Interfaces.ParametrosEjecucion.</summary>
    public const string ReprocesoLegajo = "reprocesoLegajo";

    /// <summary>Clave de la corrida de simulación en ParametrosEjecucion ("true" o "false").</summary>
    public const string DryRun = "dryRun";

    /// <summary>Clave del tenant en ParametrosEjecucion.</summary>
    public const string TenantId = "tenantId";

    private const char Separador = '\u001f';

    /// <summary>
    /// SHA-256 en hexadecimal de los ocho campos de la incidencia, unidos con \u001f.
    /// Cada campo se normaliza con Trim(); nulo equivale a cadena vacía. La comparación es ordinal.
    /// </summary>
    public static string ClaveIdempotencia(
        int interfaceId,
        string? tenant,
        string? legajo,
        string? dominio,
        string? campoDestino,
        string? motivoCodigo,
        string? valorCrudo,
        string? modoEjecucion)
    {
        var partes = new[]
        {
            interfaceId.ToString(CultureInfo.InvariantCulture),
            Normalizar(tenant),
            Normalizar(legajo),
            Normalizar(dominio),
            Normalizar(campoDestino),
            Normalizar(motivoCodigo),
            Normalizar(valorCrudo),
            Normalizar(modoEjecucion)
        };
        var bytes = Encoding.UTF8.GetBytes(string.Join(Separador, partes));
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    /// <summary>Valor guardado en Log_Incidencias.ModoEjecucion según el modo de la corrida.</summary>
    public static string ModoEjecucion(bool esSimulacion) => esSimulacion ? "SIMULACIÓN" : "REAL";

    /// <summary>
    /// Un paso se ejecuta en un reproceso si no tiene tenant (lectura compartida) o si su tenant
    /// es el del reproceso. Un paso de otro tenant se omite.
    /// </summary>
    public static bool EjecutaEnReproceso(string? stepTenant, string tenantReproceso)
    {
        if (string.IsNullOrWhiteSpace(stepTenant))
            return true;
        return string.Equals(stepTenant.Trim(), (tenantReproceso ?? string.Empty).Trim(), StringComparison.Ordinal);
    }

    /// <summary>
    /// Decide si una incidencia abierta se cierra tras un reproceso del legajo (3.7), en este orden:
    /// 1) si su clave sigue registrada en la corrida, sigue bloqueando;
    /// 2) si su paso no evaluó el legajo, no se puede cerrar;
    /// 3) si tiene causa de ingesta y el paso de origen no evaluó el legajo, no se puede cerrar;
    /// 4) en otro caso se cierra.
    /// </summary>
    public static ResultadoCierre DecidirCierre(
        IncidenciaCierre inc,
        IReadOnlySet<string> clavesRegistradas,
        IReadOnlySet<int> pasosCompletadosOk,
        IReadOnlySet<(int PasoOrden, string Legajo)> legajosEvaluados)
    {
        if (clavesRegistradas.Contains(inc.ClaveIdempotencia))
            return new ResultadoCierre(false, "sigue bloqueando");

        if (!pasosCompletadosOk.Contains(inc.PasoOrden) || !legajosEvaluados.Contains((inc.PasoOrden, inc.Legajo)))
            return new ResultadoCierre(false, "legajo no evaluado en el paso");

        if (inc.CausaPasoOrden is int causa
            && (!pasosCompletadosOk.Contains(causa) || !legajosEvaluados.Contains((causa, inc.Legajo))))
            return new ResultadoCierre(false, "paso de origen no evaluado");

        return new ResultadoCierre(true, "reprocesada");
    }

    private static string Normalizar(string? valor) => valor?.Trim() ?? string.Empty;
}
