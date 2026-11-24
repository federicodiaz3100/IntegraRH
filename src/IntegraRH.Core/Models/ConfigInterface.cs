using IntegraRH.Core.Enums;

namespace IntegraRH.Core.Models;

/// <summary>
/// Unidad de integración ejecutable.
/// Agrupa pasos ordenados que forman un pipeline completo.
/// Mapea la tabla Config_Interfaces.
/// </summary>
public class ConfigInterface
{
    public int    InterfaceID       { get; set; }
    public string NombreInterface   { get; set; } = string.Empty;
    public string? Descripcion      { get; set; }

    /// <summary>
    /// Tipo de interfaz (FK lógica a Config_InterfaceTipos). NULL = sin clasificar.
    /// El motor lee los flags del tipo (<see cref="Tipo"/>), nunca el Codigo/Nombre.
    /// </summary>
    public int?   TipoInterfaceID   { get; set; }

    /// <summary>
    /// Tipo resuelto (con sus flags de capacidad) al cargar la interfaz. Null si
    /// <see cref="TipoInterfaceID"/> es null o el tipo no existe. El motor ramifica sobre
    /// estos flags (<see cref="ConfigInterfaceTipo.SoloLectura"/>, etc.), no sobre el nombre.
    /// </summary>
    public ConfigInterfaceTipo? Tipo { get; set; }

    public string TipoUnidadTiempo  { get; set; } = "MINUTOS";
    public int    IntervaloTiempo   { get; set; } = 60;
    public TimeOnly? HoraInicioPermitida { get; set; }
    public TimeOnly? HoraFinPermitida    { get; set; }
    public DateTime? UltimaEjecucion    { get; set; }
    public DateTime? ProximaEjecucion   { get; set; }

    /// <summary>
    /// Reserva de trabajo del scheduler (§10.6). Identificador de la instancia del Engine
    /// que está ejecutando la interfaz: "máquina:pid". Null = libre, se puede reclamar.
    /// </summary>
    public string?  EjecutandoPor       { get; set; }

    /// <summary>
    /// Instante UTC en que vence el lease de <see cref="EjecutandoPor"/>. Un lease vencido
    /// deja la interfaz disponible de nuevo, así que un Engine que muere a mitad no la
    /// bloquea para siempre.
    /// </summary>
    public DateTime? LeaseHasta         { get; set; }

    /// <summary>
    /// Scratch efímero de parámetros de corrida a demanda (<c>{{param:clave}}</c>) en JSON
   /// {"clave":"valor"}. Lo escribe el disparo manual (TriggerInterfaceAsync) y lo consume/limpia
    /// el Engine al abrir el lote (ConsumeParametrosEjecucionAsync). Null = sin parámetros.
    /// </summary>
    public string?  ParametrosEjecucion { get; set; }

    public bool   EsActivo          { get; set; } = true;
    public DateTime FechaCreacion   { get; set; } = DateTime.UtcNow;

    /// <summary>Pasos ordenados del pipeline de esta interfaz.</summary>
    public List<ConfigInterfaceStep> Steps { get; set; } = new();

    /// <summary>
    /// Calcula la próxima ejecución a partir del momento actual
    /// según la unidad y el intervalo configurados.
    /// </summary>
    public DateTime CalcularProximaEjecucion(DateTime desde) =>
        TipoUnidadTiempo.ToUpperInvariant() switch
        {
            "HORAS" => desde.AddHours(IntervaloTiempo),
            "DIAS"  => desde.AddDays(IntervaloTiempo),
            _       => desde.AddMinutes(IntervaloTiempo) // MINUTOS por default
        };

    /// <summary>
    /// True si hay una instancia dueña del claim y el lease todavía no venció, es decir,
    /// la interfaz está en ejecución ahora mismo. Un lease vencido (<see cref="LeaseHasta"/>
    /// en el pasado) ya no cuenta: la reserva quedó huérfana por un Engine que murió y está
    /// disponible de nuevo. <c>LeaseHasta</c> se guarda en UTC, por eso se compara con
    /// <see cref="DateTime.UtcNow"/> y no con la hora local.
    /// </summary>
    public bool EstaEnEjecucion =>
        !string.IsNullOrEmpty(EjecutandoPor) && LeaseHasta > DateTime.UtcNow;

    /// <summary>
    /// Indica si la interfaz está lista para ejecutarse ahora.
    /// Considera EsActivo, ProximaEjecucion y la ventana horaria.
    /// </summary>
    public bool ListaParaEjecutar()
    {
        if (!EsActivo) return false;

        var ahora = DateTime.Now;

        // Si nunca se ejecutó o ya pasó la próxima ejecución programada
        if (ProximaEjecucion.HasValue && ahora < ProximaEjecucion.Value)
            return false;

        // Validar ventana horaria
        var horaActual = TimeOnly.FromDateTime(ahora);
        var inicio     = HoraInicioPermitida ?? new TimeOnly(0, 0, 0);
        var fin        = HoraFinPermitida    ?? new TimeOnly(23, 59, 59);

        return horaActual >= inicio && horaActual <= fin;
    }
}

/// <summary>
/// Un paso dentro del pipeline de una interfaz.
/// Mapea la tabla Config_InterfaceSteps.
/// </summary>
public class ConfigInterfaceStep
{
    public int     StepID              { get; set; }
    public int     InterfaceID         { get; set; }
    public int     OrdenPaso           { get; set; }
    public string  TipoPasoRaw         { get; set; } = string.Empty;

    public TipoPaso TipoPaso => TipoPasoRaw.ToUpperInvariant() switch
    {
        "INBOUND_API"           => TipoPaso.InboundApi,
        "CONSOLIDATE_TRANSFORM" => TipoPaso.ConsolidateTransform,
        "OUTBOUND_API"          => TipoPaso.OutboundApi,
        "SYNC_TENANTS"          => TipoPaso.SyncTenants,
        "AUTH_REFRESH"          => TipoPaso.AuthRefresh,
        _                       => TipoPaso.InboundApi
    };

    public int?    EndpointID_Inbound   { get; set; }
    public int?    EndpointID_Outbound  { get; set; }
    /// <summary>
    /// Nombre de la clase C# que implementa ITransformStep.
    /// Ej: 'GeoVictoriaToJson', 'SFEmployeesToPayroll'
    /// </summary>
    public string? TransformHandler     { get; set; }

    /// <summary>
    /// Tenant con el que se ejecuta este paso (sistemas multi-tenant como Visma).
    /// Su valor se envía en el header indicado por <see cref="TenantHeaderNombre"/> y se registra
    /// en cada fila de staging para trazabilidad. Null = endpoint no multi-tenant.
    /// El endpoint se define una sola vez; el tenant vive en el paso de la interfaz.
    /// </summary>
    public string? TenantId             { get; set; }

    /// <summary>
    /// Nombre del header donde viaja <see cref="TenantId"/> en este paso (ej: 'X-RAET-Tenant-Id').
    /// Null o vacío = se usa el parámetro TenantHeader de la autenticación y, si tampoco existe,
    /// 'X-Tenant-Id'. Ver <see cref="TenantHeaderResolver"/>.
    /// </summary>
    public string? TenantHeaderNombre   { get; set; }

    /// <summary>
    /// Si es true, el ingest de este paso registra solo novedades (nuevos + modificados)
    /// respecto a la última ejecución, ignorando duplicados sin cambios. Default false (full).
    /// </summary>
    public bool    ModoIncremental      { get; set; } = false;

    /// <summary>
    /// Override del BodyTemplate del endpoint para este paso (reemplazo total).
    /// Permite que la dependencia dinámica entre pasos ({{collect:...}}) viva en la
    /// interfaz y no en el endpoint, que así queda genérico y reutilizable.
    /// Null/vacío = se usa el BodyTemplate del endpoint.
    /// </summary>
    public string? BodyTemplate         { get; set; }

    /// <summary>
    /// Condiciones sobre los campos de origen que debe cumplir una entidad consolidada
    /// para ser entregada (paso CONSOLIDATE_TRANSFORM). Sintaxis: 'campo op valor'
    /// separados por ';' (AND). Operadores: = != ~= (contiene, sin distinguir mayúsculas)
    /// &lt; &lt;= &gt; &gt;= (comparación textual) e in (lista separada por comas).
    /// Ej: 'GroupDescription ~= Chofer'. Null/vacío = sin filtro (pasan todas).
    /// No es un ETL: existe para acotar registros cuando la API de origen no ofrece filtro.
    /// </summary>
    public string? Filtro               { get; set; }

    /// <summary>
    /// Reconciliación (Config_Reconciliaciones.ReconciliacionID) que ejecuta este paso
    /// CONSOLIDATE_TRANSFORM con HandlerName 'Reconcile'. Permite que una sola interface
    /// tenga varias reconciliaciones (una por entidad de negocio: Empleado, Domicilio,
    /// Familiares), cada paso apuntando a la suya. Null = reconciliación activa única de
    /// la interfaz (comportamiento histórico, retrocompatible).
    /// </summary>
    public int?    ReconciliacionID     { get; set; }
    public int?    RequiereReconciliacionID { get; set; }

    /// <summary>Dependencias a nivel de paso; el padre debe preceder al dependiente.</summary>
    public static void ValidarDependencias(IEnumerable<ConfigInterfaceStep> pasos)
    {
        var previas = new HashSet<int>();
        foreach (var paso in pasos.OrderBy(p => p.OrdenPaso))
        {
            if (paso.RequiereReconciliacionID is int requerida && !previas.Contains(requerida))
                throw new InvalidOperationException(
                    $"Paso {paso.OrdenPaso}: la reconciliación requerida {requerida} debe estar en un paso Reconcile anterior de la misma interfaz.");
            if (paso.TipoPaso == TipoPaso.ConsolidateTransform &&
                string.Equals(paso.TransformHandler, "Reconcile", StringComparison.OrdinalIgnoreCase) &&
                paso.ReconciliacionID is int id) previas.Add(id);
        }
    }

    public bool    EsActivo             { get; set; } = true;
}

/// <summary>
/// Tipo de interfaz del diccionario configurable <c>Config_InterfaceTipos</c>. Porta los
/// flags de capacidad que el motor consume (nunca el <see cref="Codigo"/>/<see cref="Nombre"/>
/// como discriminante): agregar un tipo nuevo es una fila, no código.
/// </summary>
public class ConfigInterfaceTipo
{
    public int    TipoInterfaceID   { get; set; }
    public string Codigo            { get; set; } = string.Empty;
    public string Nombre            { get; set; } = string.Empty;
    public string? Descripcion      { get; set; }

    /// <summary>La interfaz no escribe en destino: el motor no despacha sus pasos OUTBOUND.</summary>
    public bool   SoloLectura       { get; set; }

    /// <summary>Probe/test/diagnóstico: excluida de KPIs productivos y del resguardo-real.</summary>
    public bool   EsSistema         { get; set; }

    /// <summary>Interfaz productiva: resguardo/confirmación extra antes de una corrida REAL.</summary>
    public bool   RequiereResguardoReal { get; set; }

    /// <summary>Intención de captura de catálogo; refuerza <see cref="SoloLectura"/> y expone vistas de catálogo.</summary>
    public bool   ModoCatalogo      { get; set; }

    public bool EsSoloLectura => SoloLectura || ModoCatalogo;
    public bool ExigeResguardoReal => RequiereResguardoReal && !EsSistema && !EsSoloLectura;
}
