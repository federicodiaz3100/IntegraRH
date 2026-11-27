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
