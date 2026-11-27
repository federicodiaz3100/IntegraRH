namespace IntegraRH.Core.Models;

/// <summary>
/// Causa de un bloqueo de ingesta por variable pendiente (I1). Se guarda en el contexto de la corrida
/// y la consume el transform que encuentra la fuente vacía (3.8 del diseño).
/// </summary>
public sealed record CausaIngesta(
    string Variable,
    string CodigoMotivo,
    int PasoOrden,
    string PasoNombre,
    string Detalle,
    bool Consumida);

/// <summary>
/// Datos mínimos de una incidencia abierta que necesita el cierre por reproceso (3.7).
/// </summary>
public sealed record IncidenciaCierre(
    string ClaveIdempotencia,
    int PasoOrden,
    string Legajo,
    int? CausaPasoOrden);

/// <summary>Resultado de DecidirCierre: si la incidencia se cierra y el motivo para el log de eventos.</summary>
public sealed record ResultadoCierre(bool Cierra, string Motivo);

/// <summary>
/// Datos de una incidencia que el Engine registra. Lo arma IncidenciaRegistrador (E1).
/// ClaveIdempotencia viene calculada por IncidenciaReglas.ClaveIdempotencia.
/// </summary>
public sealed record IncidenciaRegistro(
    string ClaveIdempotencia,
    int InterfaceID,
    string? TenantId,
    string? Legajo,
    string Dominio,
    int? DominioID,
    string? CampoDestino,
    string? CampoLogico,
    string? ValorCrudo,
    string MotivoCodigo,
    string? Detalle,
    string Origen,
    long LoteID,
    int PasoOrden,
    string PasoNombre,
    string ModoEjecucion,
    int? ReconciliacionID,
    int? EndpointID_Destino,
    string? CausaDetalle,
    int? CausaPasoOrden);

/// <summary>Filtros del listado de incidencias. Los null no filtran.</summary>
public sealed record IncidenciaFiltro(
    int? InterfaceID,
    string? TenantId,
    string? MotivoCodigo,
    string? Estado,
    string? ModoEjecucion,
    string? Legajo);

/// <summary>Fila de Config_IncidenciaMotivos.</summary>
public sealed class IncidenciaMotivo
{
    public string Codigo { get; set; } = string.Empty;
    public string Descripcion { get; set; } = string.Empty;
    public bool PermiteEquivalencia { get; set; }
    public bool EsActivo { get; set; }
}

/// <summary>Fila de Config_IncidenciaTiposResolucion.</summary>
public sealed class IncidenciaTipoResolucion
{
    public string Codigo { get; set; } = string.Empty;
    public string Descripcion { get; set; } = string.Empty;
    public string EstadoResultante { get; set; } = string.Empty;
    public bool EsManual { get; set; }
    public bool RequiereNota { get; set; }
    public bool DisparaReproceso { get; set; }
    public bool EsActivo { get; set; }
}

/// <summary>Fila de Config_IncidenciaInterfaces. Sin fila, la interfaz no admite reproceso.</summary>
public sealed class IncidenciaInterfaceConfig
{
    public int InterfaceID { get; set; }
    public string? ParametroLegajo { get; set; }
    public string? CampoLegajo { get; set; }
    public bool ReprocesoHabilitado { get; set; }
    public bool ReprocesoRealHabilitado { get; set; }
}

/// <summary>Fila de Log_Incidencias. Los nombres coinciden con las columnas para que Dapper las materialice.</summary>
public sealed class Incidencia
{
    public long IncidenciaID { get; set; }
    public string ClaveIdempotencia { get; set; } = string.Empty;
    public int InterfaceID { get; set; }
    public string TenantId { get; set; } = string.Empty;
    public string Legajo { get; set; } = string.Empty;
    public string Dominio { get; set; } = string.Empty;
    public int? DominioID { get; set; }
    public string? CampoDestino { get; set; }
    public string? CampoLogico { get; set; }
    public string ValorCrudo { get; set; } = string.Empty;
    public string MotivoCodigo { get; set; } = string.Empty;
    public string? Detalle { get; set; }
    public string Origen { get; set; } = string.Empty;
    public long LoteID_Origen { get; set; }
    public long LoteID_Ultimo { get; set; }
    public int PasoOrden { get; set; }
    public string PasoNombre { get; set; } = string.Empty;
    public string ModoEjecucion { get; set; } = string.Empty;
    public int? ReconciliacionID { get; set; }
    public int? EndpointID_Destino { get; set; }
    public string? CausaDetalle { get; set; }
    public int? CausaPasoOrden { get; set; }
    public string Estado { get; set; } = string.Empty;
    public string? TipoResolucion { get; set; }
    public string? NotaResolucion { get; set; }
    public string? ResueltoPor { get; set; }
    public int Ocurrencias { get; set; }
    /// <summary>1 si hay un reproceso del legajo pendiente para esta incidencia.</summary>
    public int ReprocesoPendiente { get; set; }
    public string FechaCreacion { get; set; } = string.Empty;
    public string FechaUltimaOcurrencia { get; set; } = string.Empty;
    public string? FechaResolucion { get; set; }
}

/// <summary>Fila de Log_IncidenciaEventos.</summary>
public sealed class IncidenciaEvento
{
    public long EventoID { get; set; }
    public long IncidenciaID { get; set; }
    public string Evento { get; set; } = string.Empty;
    public long? LoteID { get; set; }
    public string? Detalle { get; set; }
    public string? Usuario { get; set; }
    public string Fecha { get; set; } = string.Empty;
}
