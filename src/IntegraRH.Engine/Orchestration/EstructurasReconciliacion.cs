namespace IntegraRH.Engine.Orchestration;

/// <summary>
/// Fila del historial de estructuras de Visma (EP_HIST) ya validada y normalizada.
/// <see cref="Id"/> es null cuando Visma no lo informa; solo hace falta para un PUT.
/// </summary>
public sealed record FilaHistorial(long? Id, int IdTypeStructure, long IdStructure, string? StartDateNorm);

/// <summary>Decisión para una estructura. Clase: C1, C2, C3, C7 o BLOQUEADA.</summary>
public sealed record ClasificacionEstructura(string Clase, long? IdFila, string Motivo);

/// <summary>
/// Clasificación pura de una estructura contra el historial de Visma, por la clave
/// (idTypeStructure, startDate). Sin acceso a base de datos.
/// </summary>
public static class EstructurasReconciliacion
{
    public const string C1 = "C1";
    public const string C2 = "C2";
    public const string C3 = "C3";
    public const string C7 = "C7";
    public const string Bloqueada = "BLOQUEADA";

    public static ClasificacionEstructura Clasificar(
        int idTypeStructure, string fechaInicioNorm, long idStructure, IReadOnlyList<FilaHistorial> historial)
    {
        var coincidentes = historial
            .Where(f => f.IdTypeStructure == idTypeStructure
                        && string.Equals(f.StartDateNorm, fechaInicioNorm, StringComparison.Ordinal))
            .ToList();

        if (coincidentes.Count == 0)
            return new ClasificacionEstructura(C1, null, "sin asignación para el tipo y la fecha de inicio");
        if (coincidentes.Count > 1)
            return new ClasificacionEstructura(C7, null, "par (tipo, fecha de inicio) duplicado en Visma");

        var fila = coincidentes[0];
        if (fila.IdStructure == idStructure)
            return new ClasificacionEstructura(C2, fila.Id, "valor igual en Visma");
        if (fila.Id is null)
            return new ClasificacionEstructura(Bloqueada, null, "valor distinto en Visma sin id; no se puede modificar");
        return new ClasificacionEstructura(C3, fila.Id, "valor distinto en Visma: modificación");
    }
}
