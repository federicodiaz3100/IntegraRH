namespace IntegraRH.Core.Exceptions;

/// <summary>
/// La configuración de incidencias no es válida, por ejemplo un motivo inexistente o inactivo.
/// </summary>
public sealed class IncidenciaConfiguracionException : InvalidOperationException
{
    public IncidenciaConfiguracionException(string mensaje) : base(mensaje) { }
}
