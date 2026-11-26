using System.Text.RegularExpressions;

namespace IntegraRH.Core.Models;

/// <summary>Variable de corrida: snapshot acotado y fallback HTTP opcional, nunca código ejecutable.</summary>
public sealed class ConfigInterfaceVariable
{
    public int InterfaceVariableID { get; set; }
    public int InterfaceID { get; set; }
    public string Nombre { get; set; } = string.Empty;
    public int EndpointIDOrigen { get; set; }
    public string CampoOrigen { get; set; } = string.Empty;
    public string CampoFiltro { get; set; } = string.Empty;
    public string ParametroCorrelacion { get; set; } = string.Empty;
    public string TipoDato { get; set; } = "INTEGER";
    public int? EndpointIDFallback { get; set; }
    public string? CampoCorrelacionFallback { get; set; }
    public string? RutaRespuestaFallback { get; set; }
    public bool EsActivo { get; set; } = true;

    public static bool EsIdentificador(string? valor) => valor is not null &&
        Regex.IsMatch(valor, @"\A[A-Za-z_][A-Za-z0-9_]*\z", RegexOptions.CultureInvariant);

    public void Validar()
    {
        if (!EsIdentificador(Nombre) || !EsIdentificador(CampoOrigen) ||
            !EsIdentificador(CampoFiltro) || !EsIdentificador(ParametroCorrelacion))
            throw new InvalidOperationException("Variable: nombre, campos y parámetro deben ser identificadores simples.");
        if (EndpointIDOrigen <= 0 || TipoDato is not ("INTEGER" or "STRING" or "FECHA"))
            throw new InvalidOperationException($"Variable '{Nombre}': origen o tipo inválido.");
        if (EndpointIDFallback.HasValue)
        {
            if (EndpointIDFallback <= 0 || !EsIdentificador(CampoCorrelacionFallback) ||
                RutaRespuestaFallback is null || !Regex.IsMatch(RutaRespuestaFallback,
                    @"\A\$(?:\.[A-Za-z_][A-Za-z0-9_]*)*\z", RegexOptions.CultureInvariant))
                throw new InvalidOperationException($"Variable '{Nombre}': fallback incompleto o ruta de respuesta inválida.");
        }
        else if (!string.IsNullOrEmpty(CampoCorrelacionFallback) || !string.IsNullOrEmpty(RutaRespuestaFallback))
            throw new InvalidOperationException($"Variable '{Nombre}': falta el endpoint del fallback.");
    }

    public ConfigInterfaceVariable CopiarPara(int interfaceID) => new()
    {
        InterfaceID = interfaceID, Nombre = Nombre, EndpointIDOrigen = EndpointIDOrigen,
        CampoOrigen = CampoOrigen, CampoFiltro = CampoFiltro, ParametroCorrelacion = ParametroCorrelacion,
        TipoDato = TipoDato, EndpointIDFallback = EndpointIDFallback,
        CampoCorrelacionFallback = CampoCorrelacionFallback, RutaRespuestaFallback = RutaRespuestaFallback,
        EsActivo = EsActivo
    };
}

/// <summary>Evidencia efímera de un envío HTTP confirmado y persistido durante esta corrida.</summary>
public sealed record RespuestaOutboundConfirmada(
    int InterfaceID, long LoteIDOrigen, long LoteIDEjecucion, int EndpointID,
    string TenantId, string PayloadJson, string RespuestaJson);
