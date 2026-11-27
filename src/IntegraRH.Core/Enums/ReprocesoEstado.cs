namespace IntegraRH.Core.Enums;

/// <summary>Estado de un reproceso de legajo pendiente, según el scratch de Config_Interfaces.ParametrosEjecucion.</summary>
public enum ReprocesoEstado
{
    NINGUNO,
    EN_COLA,
    PENDIENTE_VENTANA,
    PENDIENTE_INTERFAZ_INACTIVA,
    EN_EJECUCION
}
