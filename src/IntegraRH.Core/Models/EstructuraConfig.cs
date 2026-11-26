namespace IntegraRH.Core.Models;

/// <summary>
/// Endpoint de rol de IF_ESTRUCTURAS (EMPLEADO o HISTORIAL) para un tenant. Clase con propiedades
/// (no record posicional): Dapper la materializa por nombre de columna.
/// </summary>
public sealed class EstructuraEndpointConfig
{
    public string TenantId { get; set; } = string.Empty;
    public string Rol { get; set; } = string.Empty;
    public int EndpointID { get; set; }
}

/// <summary>
/// Fila de dominio de IF_ESTRUCTURAS. Rol DOMINIO se traduce con equivalencias; PENDIENTE
/// (área de personal) se registra y se bloquea; FECHA_INICIO y FECHA_FIN no se recorren.
/// </summary>
public sealed class EstructuraDominioConfig
{
    public string TenantId { get; set; } = string.Empty;
    public string Rol { get; set; } = string.Empty;
    public string Codigo { get; set; } = string.Empty;
    public int? DominioID { get; set; }
    public int? IdTypeStructure { get; set; }
    public int EndpointIDOrigen { get; set; }
    public string CampoOrigen { get; set; } = string.Empty;
    public bool EsActivo { get; set; }
}

/// <summary>Motivo y tipo de operación (ALTA o MODIFICACION) de IF_ESTRUCTURAS.</summary>
public sealed class EstructuraOperacionConfig
{
    public string TenantId { get; set; } = string.Empty;
    public string Operacion { get; set; } = string.Empty;
    public int IdReasonType { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string FechaFinAbierta { get; set; } = string.Empty;
}
