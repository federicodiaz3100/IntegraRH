namespace IntegraRH.Core.Enums;

/// <summary>
/// Categorías del motor para incidencias que no vienen de un dominio de configuración.
/// Se guardan en Log_Incidencias.Dominio con el mismo nombre.
/// </summary>
public enum DominioIncidencia
{
    VARIABLE,
    HISTORIAL,
    EMPJOB,
    OUTBOUND
}
