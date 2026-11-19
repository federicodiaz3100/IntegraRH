namespace IntegraRH.Core.Models;

/// <summary>
/// Dominio de traducción del diccionario configurable <c>Config_CatalogoDominios</c>. Cada
/// dominio agrupa las equivalencias de un concepto de referencia (tipo de documento, estado
/// civil, país, tipo de relación, ...). Agregar un dominio nuevo ("tipo de estudio", "puesto")
/// es una fila aquí, no código. El token <c>xlate:&lt;Codigo&gt;:&lt;campoLogico&gt;</c> de
/// <c>Config_TransformMappings.Transformacion</c> referencia el <see cref="Codigo"/> de este
/// dominio; el motor ramifica sobre datos (la fila), nunca sobre el literal del código.
/// </summary>
public class ConfigCatalogoDominio
{
    public int     DominioID   { get; set; }
    public string  Codigo      { get; set; } = string.Empty;
    public string  Nombre      { get; set; } = string.Empty;
    public string? Descripcion { get; set; }
}

/// <summary>
/// Fila del crosswalk de traducción de códigos (<c>Config_CodigoEquivalencias</c>): traduce un
/// <see cref="CodigoOrigen"/> crudo del sistema de origen a un <see cref="ValorDestino"/> del
/// proveedor (Visma). Es tenant-scoped (<see cref="TenantId"/> = tenant destino) y está
/// referenciada a un <see cref="ConfigCatalogoDominio"/>. La clave de resolución es
/// (<see cref="TenantId"/>, <see cref="DominioID"/>, <see cref="CampoLogico"/>,
/// <see cref="CodigoOrigen"/>): el caso bidimensional (documento) usa DOS filas con distinto
/// <see cref="CampoLogico"/> (<c>idType</c>/<c>idCountry</c>) que salen del mismo código origen,
/// lo que elimina la desincronización que provoca el HTTP 400. Con provenance AUTO/MANUAL y baja
/// lógica (<see cref="EsVigente"/>); el override MANUAL gana y el flip MANUAL→AUTO es por fila.
/// </summary>
public class ConfigCodigoEquivalencia
{
    public int     EquivalenciaID    { get; set; }

    /// <summary>Tenant DESTINO (conexión Visma). '' = equivalencia no tenant-scoped.</summary>
    public string  TenantId          { get; set; } = string.Empty;

    /// <summary>Dominio de traducción (FK lógica a <c>Config_CatalogoDominios</c>).</summary>
    public int     DominioID         { get; set; }

    /// <summary>Campo lógico del destino que esta fila alimenta (ej. <c>idType</c>, <c>idCountry</c>).</summary>
    public string  CampoLogico       { get; set; } = string.Empty;

    /// <summary>Valor crudo del origen que se traduce (ej. <c>cuil</c>). '' = default de clave vacía.</summary>
    public string  CodigoOrigen      { get; set; } = string.Empty;

    /// <summary>Valor traducido que se emite al destino (ej. <c>10</c>).</summary>
    public string  ValorDestino      { get; set; } = string.Empty;

    /// <summary>
    /// Catálogo destino (<c>Staging_Catalogo</c>) contra el que validar referencialmente
    /// <see cref="ValorDestino"/> (ej. 29=document-types, 24=countries). NULL = sin validación.
    /// </summary>
    public int?    EndpointIDDestino { get; set; }

    /// <summary>Provenance: <c>AUTO</c> (deriva del catálogo) / <c>MANUAL</c> (carga por UI).</summary>
    public string  Origen            { get; set; } = "MANUAL";

    /// <summary>Baja lógica: el crosswalk sólo resuelve filas vigentes (<c>EsVigente=1</c>).</summary>
    public bool    EsVigente         { get; set; } = true;

    public DateTime? FechaCreacion     { get; set; }
    public DateTime? FechaModificacion { get; set; }

    /// <summary>Auditoría de la carga/edición manual.</summary>
    public string? ModificadoPor     { get; set; }
}
