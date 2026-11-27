namespace IntegraRH.Core.Models;

/// <summary>Resultado de una acción de incidencias. Si no está permitida, Motivo explica por qué.</summary>
public sealed record ResultadoAccion(bool Permitido, string? Motivo);

/// <summary>
/// Política de modo de las acciones de escritura de incidencias.
/// El modo Desarrollo habilita escribir; el modo Cliente solo permite leer.
/// Core no referencia Web, así que la capa web pasa el modo como bool.
/// </summary>
public static class PoliticaIncidencias
{
    public const string MotivoModoCliente = "Modo cliente: solo lectura. Las acciones de resolución requieren modo desarrollo.";

    public static ResultadoAccion PuedeEscribir(bool esDesarrollo) =>
        esDesarrollo
            ? new ResultadoAccion(true, null)
            : new ResultadoAccion(false, MotivoModoCliente);
}
