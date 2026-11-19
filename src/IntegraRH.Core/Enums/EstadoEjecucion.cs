namespace IntegraRH.Core.Enums;

/// <summary>
/// Estado de un lote de ejecución (Log_ExecutionBatches).
/// </summary>
public enum EstadoBatch
{
    EnProceso,
    Completado,
    ConErrores,
    Fallido
}

/// <summary>
/// Estado de un paso de ejecución (Log_ExecutionSteps).
/// </summary>
public enum EstadoPaso
{
    Iniciado,
    Exito,
    Error,
    Omitido
}

/// <summary>
/// Estado de un payload en la cola de salida (Outbound_PayloadQueue).
/// </summary>
public enum EstadoOutbound
{
    Pendiente,
    EnProceso,
    Enviado,
    Error,
    Reintento
}

/// <summary>
/// Estado de una página en el log de paginación (Log_PaginacionInbound).
/// </summary>
public enum EstadoPagina
{
    EnProceso,
    Completado,
    Error,
    Reintento
}
