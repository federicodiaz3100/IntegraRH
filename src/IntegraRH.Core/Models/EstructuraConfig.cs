namespace IntegraRH.Core.Models;

/// <summary>Endpoint de rol de IF_ESTRUCTURAS (EMPLEADO o HISTORIAL) para un tenant.</summary>
public sealed record EstructuraEndpointConfig(string TenantId, string Rol, int EndpointID);

/// <summary>
/// Fila de dominio de IF_ESTRUCTURAS. Rol DOMINIO se traduce con equivalencias; PENDIENTE
/// (área de personal) se registra y se bloquea; FECHA_INICIO y FECHA_FIN no se recorren.
/// </summary>
public sealed record EstructuraDominioConfig(
    string TenantId, string Rol, string Codigo, int? DominioID, int? IdTypeStructure,
    int EndpointIDOrigen, string CampoOrigen, bool EsActivo);

/// <summary>Motivo y tipo de operación (ALTA o MODIFICACION) de IF_ESTRUCTURAS.</summary>
public sealed record EstructuraOperacionConfig(
    string TenantId, string Operacion, int IdReasonType, string Reason, string FechaFinAbierta);
