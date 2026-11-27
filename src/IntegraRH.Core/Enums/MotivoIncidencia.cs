namespace IntegraRH.Core.Enums;

/// <summary>
/// Motivo normalizado de una incidencia. Cada valor coincide con el código de
/// Config_IncidenciaMotivos.MotivoCodigo (seed de M2). El nombre del miembro es el código guardado.
/// </summary>
public enum MotivoIncidencia
{
    COLECCION_VACIA,
    SIN_EQUIVALENCIA,
    PICKLIST_SIN_VALOR,
    SIN_DATO_ORIGEN,
    VALOR_ORIGEN_VACIO,
    OBLIGATORIO_VACIO,
    FECHA_VACIA,
    VALOR_INVALIDO,
    DATO_PENDIENTE,
    VARIABLE_AMBIGUA,
    CUARENTENA,
    RECONCILIACION_AMBIGUA,
    BLOQUEO_CLASIFICACION,
    SIN_ACCION_CONFIGURADA,
    DESTINO_RECHAZADO
}
