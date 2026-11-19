namespace IntegraRH.Core.Enums;

/// <summary>
/// Tipo de paso dentro de una interfaz de integración.
/// Define qué hace el motor en cada paso del pipeline.
/// </summary>
public enum TipoPaso
{
    /// <summary>
    /// Extracción desde API externa hacia tabla staging.
    /// Ejecuta autenticación, paginación e ingesta para el EndpointID_Inbound.
    /// </summary>
    InboundApi,

    /// <summary>
    /// Transformación y consolidación de datos en staging.
    /// Invoca el TransformHandler configurado (clase C# que implementa ITransformStep).
    /// Puede hacer merge, enriquecimiento, mapeo de campos y preparar payloads outbound.
    /// </summary>
    ConsolidateTransform,

    /// <summary>
    /// Envío de datos desde Outbound_PayloadQueue al sistema destino.
    /// Procesa los payloads pendientes llamando al EndpointID_Outbound.
    /// </summary>
    OutboundApi,

    /// <summary>
    /// Sincroniza el catálogo de tenants de un sistema multi-tenant (ej: Visma).
    /// Llama al EndpointID_Inbound (ej: GET /account/tenants) y hace upsert en
    /// Config_Tenants. Equivale a usp_Api_SincronizarTenants.
    /// </summary>
    SyncTenants,

    /// <summary>
    /// Renueva proactivamente los tokens OAuth próximos a vencer.
    /// No requiere endpoint: refresca todas las auth OAuth activas que estén
    /// dentro del umbral de vencimiento. Pensado como primer paso de una
    /// interfaz de bootstrap/mantenimiento de conexiones.
    /// </summary>
    AuthRefresh
}
