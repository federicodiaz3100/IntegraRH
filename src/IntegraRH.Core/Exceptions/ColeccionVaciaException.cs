namespace IntegraRH.Core.Exceptions;

/// <summary>
/// La colección de un collect no tiene valores y la plantilla no usa @oreq ni @quote.
/// Deriva de InvalidOperationException para que los catch existentes sigan capturándola.
/// </summary>
public sealed class ColeccionVaciaException : InvalidOperationException
{
    public ColeccionVaciaException(string mensaje) : base(mensaje) { }
}
