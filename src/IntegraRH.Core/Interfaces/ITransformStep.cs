using IntegraRH.Core.Models;

namespace IntegraRH.Core.Interfaces;

/// <summary>
/// Contrato para los pasos de transformación dentro de una interfaz.
/// 
/// Cada integración que requiera lógica de transformación custom implementa esta interfaz.
/// El motor resuelve la implementación por nombre usando el TransformHandler configurado
/// en Config_InterfaceSteps.
/// 
/// Ejemplo de implementaciones:
///   GeoVictoriaToJsonTransform  → lee staging GeoVictoria, mapea al JSON de destino, encola outbound
///   SFEmployeesSyncTransform      → lee staging SF, merge con tabla local, prepara payloads
/// </summary>
public interface ITransformStep
{
    /// <summary>
    /// Nombre único que identifica este transform handler.
    /// Debe coincidir con el valor en Config_InterfaceSteps.TransformHandler.
    /// </summary>
    string HandlerName { get; }

    /// <summary>
    /// Ejecuta la transformación para el lote dado.
    /// Lee de staging, aplica lógica de negocio y produce el resultado
    /// (inserta en Outbound_PayloadQueue o en tabla destino).
    /// </summary>
    /// <param name="context">Contexto de ejecución con LoteID, InterfaceID, etc.</param>
    /// <param name="endpointIdDestino">
    /// EndpointID del sistema destino (para poblar Outbound_PayloadQueue).
    /// Puede ser null si el transform no tiene outbound.
    /// </param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <returns>StepResult con registros afectados o detalle de error.</returns>
    Task<StepResult> ExecuteAsync(
        IntegraRH.Core.Models.IntegrationContext context,
        int? endpointIdDestino,
        CancellationToken cancellationToken = default);
}
