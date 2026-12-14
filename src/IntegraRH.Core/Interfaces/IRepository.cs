using IntegraRH.Core.Models;

namespace IntegraRH.Core.Interfaces;

/// <summary>
/// Repositorio principal: acceso a datos de configuración y staging.
/// Implementado en IntegraRH.Data usando Dapper + SQLite.
/// </summary>
public interface IRepository
{
    // ── Configuración ─────────────────────────────────────────────────────────

    Task<ConfigInterface?>        GetInterfaceAsync(int interfaceID, CancellationToken ct = default);
    Task<List<ConfigInterface>>   GetInterfacesPendientesAsync(CancellationToken ct = default);

    /// <summary>
    /// Reserva (claim) atómica de la próxima interfaz pendiente (§10.6). La fila queda asignada
    /// a <paramref name="instancia"/> con un lease de <paramref name="leaseSegundos"/> segundos,
    /// así que dos instancias del Engine nunca obtienen la misma interfaz y un Engine que muere
    /// no la bloquea para siempre (el lease vence y es re-clamable).
    /// </summary>
    /// <returns>InterfaceID reclamado, o null si no hay ninguna disponible.</returns>
    Task<int?>                    ReclamarInterfacePendienteAsync(
        string instancia, int leaseSegundos, CancellationToken ct = default);

    /// <summary>
    /// Reserva una interfaz concreta (ejecución por id / disparo manual). True si está libre
    /// (claim ausente o lease vencido) y la toma; false si otra corrida la tiene.
    /// </summary>
    Task<bool>                    ReclamarInterfaceAsync(
        int interfaceID, string instancia, int leaseSegundos, CancellationToken ct = default);

    /// <summary>
    /// Extiende el lease de una interfaz en ejecución (heartbeat). False si la reserva ya no es
    /// de esta instancia: el llamador debe dejar de refrescar.
    /// </summary>
    Task<bool>                    RenovarLeaseAsync(
        int interfaceID, string instancia, int leaseSegundos, CancellationToken ct = default);

    /// <summary>
    /// Interfaces activas cuya ProximaEjecucion está en el futuro, ordenadas ascendente.
    /// Vista "próximas ejecuciones" del dashboard.
    /// </summary>
    Task<List<ConfigInterface>>   GetInterfacesProximasAsync(CancellationToken ct = default);
    Task<ConfigEndpoint?>         GetEndpointAsync(int endpointID, CancellationToken ct = default);
    Task<ConfigAuthentication?>   GetAuthAsync(int authID, CancellationToken ct = default);

    /// <summary>
    /// Retorna los AuthID de todas las autenticaciones OAuth activas
    /// (OAUTH_CLIENT_CRED, OAUTH_SAML_BEARER). Usado por el TokenRefreshWorker
    /// para mantener los tokens vivos de forma proactiva.
    /// </summary>
    Task<List<int>>              GetAuthIdsOAuthActivasAsync(CancellationToken ct = default);

    // ── Tenants (multi-tenant: Visma) ─────────────────────────────────────────

    /// <summary>
    /// Inserta o actualiza un tenant en Config_Tenants por (AuthID, TenantCode).
    /// Marca el tenant como activo y actualiza FechaSincronizacion.
    /// Equivale al MERGE de usp_Api_SincronizarTenants.
    /// Retorna true si fue inserción (nuevo), false si fue actualización.
    /// </summary>
    Task<bool> UpsertTenantAsync(
        int authID,
        string tenantCode,
        string? nombreTenant,
        CancellationToken ct = default);

    /// <summary>
    /// Desactiva (EsActivo=0) los tenants de un Auth que NO llegaron en la última
    /// sincronización. Se usa como "reverse-sweep" tras el bucle de upsert de SYNC_TENANTS:
    /// los tenants presentes ya quedaron EsActivo=1 por UpsertTenantAsync; este método marca
    /// inactivos los que faltan (acceso revocado para el usuario del Auth). Idempotente y
    /// reversible: si el tenant vuelve a aparecer, el siguiente upsert lo reactiva.
    ///
    /// Solo afecta filas que estaban EsActivo=1 (no re-escribe las ya inactivas), por lo que
    /// el conteo devuelto es exactamente "cuántos tenants dejaron de ser accesibles en esta
    /// corrida". NO toca FechaSincronizacion de los tenants ausentes (su último 'visto' queda
    /// congelado, que es justo lo que se quiere mostrar en la UI).
    ///
    /// IMPORTANTE sobre lista vacía: ver la decisión documentada en el diseño. Si
    /// 'codigosPresentes' viene vacío, Dapper expande "NOT IN ()" como
    /// "NOT IN (SELECT 1 WHERE 1=0)", que es verdadero para toda fila, de modo que se
    /// desactivan TODOS los tenants activos del Auth. Esto es intencional: SyncAsync solo
    /// llega a este punto si la llamada HTTP fue exitosa, y un array vacío significa
    /// legítimamente "el usuario no ve ningún tenant".
    /// </summary>
    /// <param name="authID">Auth cuyos tenants se barren.</param>
    /// <param name="codigosPresentes">TenantCode recibidos en esta corrida (puede ser vacío).</param>
    /// <returns>Cantidad de tenants que pasaron de EsActivo=1 a EsActivo=0.</returns>
    Task<int> DesactivarTenantsAusentesAsync(
        int authID,
        IEnumerable<string> codigosPresentes,
        CancellationToken ct = default);

    /// <summary>
    /// Lista los tenants (activos e inactivos) uniendo Config_Tenants con
    /// Config_Authentication para traer el SistemaOrigen. Si authID tiene valor, filtra
    /// por ese Auth; si es null, devuelve todos. Ordena por SistemaOrigen y luego TenantCode.
    /// Es solo lectura para la UI de visibilidad de tenants.
    /// </summary>
    Task<List<TenantRow>> GetTenantsAsync(int? authID = null, CancellationToken ct = default);

    /// <summary>
    /// Lista los tenants que quedaron inaccesibles (EsActivo=0) pero que SIGUEN estando
    /// referenciados por un paso de una interfaz ACTIVA, es decir, la combinación que fallará
    /// en tiempo de ejecución. Es una alerta proactiva para el dashboard: avisa de los tenants
    /// que el usuario del Auth dejó de poder ver (reverse-sweep) y que todavía están en uso.
    ///
    /// El cruce entre tenant y paso se hace por código (Config_InterfaceSteps.TenantId =
    /// Config_Tenants.TenantCode), pero acotado al MISMO Auth: el paso referencia un endpoint
    /// (inbound u outbound) y ese endpoint pertenece a un Auth (Config_Endpoints.AuthID), que
    /// debe coincidir con el Auth del tenant. Así un mismo TenantCode usado bajo dos Auth
    /// distintos no produce falsos positivos cruzados.
    ///
    /// Solo lectura; sin entrada de usuario. Devuelve una fila por combinación distinta de
    /// (SistemaOrigen, TenantCode, Interfaz afectada).
    /// </summary>
    Task<List<TenantEnRiesgo>> GetTenantsInaccesiblesEnUsoAsync(CancellationToken ct = default);

    /// <summary>
    /// Salud de tenants agrupada por AuthID (solo auths con al menos un tenant). Usada por el
    /// semáforo "Tenants" del panel "Estado de conexiones" del dashboard. Para cada Auth cuenta
    /// total, activos (EsActivo=1), inactivos (EsActivo=0) e inactivos en uso (tenants inactivos
    /// cuyo TenantCode está referenciado por un paso de una interfaz activa, mismo cruce acotado
    /// por Auth que <see cref="GetTenantsInaccesiblesEnUsoAsync"/>).
    /// </summary>
    Task<List<TenantHealthAuth>> GetTenantHealthPorAuthAsync(CancellationToken ct = default);

    // ── Field mappings (auto-configurador) ─────────────────────────────────────

    /// <summary>Cuenta los field mappings existentes (activos o no) para un endpoint.</summary>
    Task<int> CountFieldMappingsAsync(int endpointID, CancellationToken ct = default);

    /// <summary>
    /// Reemplaza (borra e inserta) los field mappings de un endpoint con la lista dada.
    /// Cada tupla es (jsonPath, columnaStaging, tipoDato, nombreCampoDestino).
    /// Usado por el auto-configurador. Retorna la cantidad insertada.
    /// </summary>
    Task<int> ReplaceFieldMappingsAsync(
        int endpointID,
        IEnumerable<(string JsonPath, string ColumnaStaging, string TipoDato, string NombreCampo)> mappings,
        CancellationToken ct = default);

    // ── Transform (consolidación staging -> JSON) ─────────────────────────────

    /// <summary>Lee la configuración de transform (Config_TransformMappings) de una interfaz.</summary>
    Task<List<TransformMapping>> GetTransformMappingsAsync(int interfaceID, CancellationToken ct = default);

    /// <summary>
    /// Lee los mapeos del payload de una reconciliación concreta: los etiquetados con
    /// <paramref name="reconciliacionID"/> más los compartidos (ReconciliacionID NULL). Con
    /// <paramref name="reconciliacionID"/> null devuelve sólo los compartidos (típicamente
    /// todos, en interfaces de una sola reconciliación sin etiquetar).
    /// </summary>
    Task<List<TransformMapping>> GetTransformMappingsAsync(
        int interfaceID, int? reconciliacionID, CancellationToken ct = default);

    /// <summary>Variables configuradas por interfaz, incluidas las inactivas para edición.</summary>
    Task<List<ConfigInterfaceVariable>> GetInterfaceVariablesAsync(int interfaceID, CancellationToken ct = default);
    Task SaveInterfaceVariablesAsync(int interfaceID, List<ConfigInterfaceVariable> variables, CancellationToken ct = default);
    /// <summary>Snapshot exacto por interfaz, lote, tenant y correlación; conserva duplicados y nulos.</summary>
    Task<List<string?>> GetVariableSnapshotAsync(int interfaceID, long loteID, string? tenantId,
        ConfigInterfaceVariable variable, string correlacion, CancellationToken ct = default);

    // ── Reconciliación (primitiva de correlación origen/destino) ──────────────

    /// <summary>Copia reconciliaciones a una interfaz nueva e inactiva y devuelve la equivalencia de IDs.</summary>
    Task<Dictionary<int, int>> CopiarReconciliacionesAsync(int origenID, int destinoID, CancellationToken ct = default);

    /// <summary>Lee la reconciliación activa (Config_Reconciliaciones) de una interfaz. Null si no hay.</summary>
    Task<ReconciliacionConfig?> GetReconciliacionActivaAsync(int interfaceID, CancellationToken ct = default);

    /// <summary>Lee una reconciliación por su Id explícito (Config_Reconciliaciones). Null si no existe.</summary>
    Task<ReconciliacionConfig?> GetReconciliacionPorIdAsync(int reconciliacionID, CancellationToken ct = default);

    /// <summary>Lee la matriz de acciones (Config_ReconciliacionAcciones) de una reconciliación.</summary>
    Task<List<ReconciliacionAccion>> GetReconciliacionAccionesAsync(int reconciliacionID, CancellationToken ct = default);

    /// <summary>Lee los pares de campos de comparación (Config_ReconciliacionCampos) de una reconciliación.</summary>
    Task<List<ReconciliacionCampo>> GetReconciliacionCamposAsync(int reconciliacionID, CancellationToken ct = default);

    /// <summary>
    /// Persiste el ledger de reconciliación por entidad (una fila por entidad izquierda
    /// clasificada + C4 del destino). Escritura observacional: si falla, ReconcileTransform
    /// loguea y continúa (no invalida el paso ni la clasificación).
    /// </summary>
    Task RegistrarReconciliacionDetalleAsync(
        long loteID, int interfaceID, int reconciliacionID,
        IReadOnlyList<ReconciliacionDetalle> filas, CancellationToken ct = default);

    /// <summary>
    /// Lee el ledger por entidad de un lote para el drill-down del Monitor
    /// (Log_ReconciliacionDetalle). Vacío si el lote no corrió un paso Reconcile.
    /// </summary>
    Task<List<ReconciliacionDetalle>> GetReconciliacionDetalleAsync(
        long loteID, CancellationToken ct = default);

    /// <summary>
    /// Lee las filas de staging del lote resolviendo cada NombreCampoDestino a su valor,
    /// por endpoint. Devuelve una fila por registro de staging con un diccionario
    /// (NombreCampo -> valor). Usado por el transform de consolidación.
    /// </summary>
    Task<List<StagingRow>> GetStagingLoteAsync(long loteID, CancellationToken ct = default);

    /// <summary>Configuración de estructuras (IF_ESTRUCTURAS) por tenant: endpoints de rol.</summary>
    Task<IReadOnlyList<EstructuraEndpointConfig>> GetEstructurasEndpointsAsync(string tenantId, CancellationToken ct = default);
    /// <summary>Configuración de estructuras (IF_ESTRUCTURAS) por tenant: dominios y campos de origen.</summary>
    Task<IReadOnlyList<EstructuraDominioConfig>> GetEstructurasDominiosAsync(string tenantId, CancellationToken ct = default);
    /// <summary>Configuración de estructuras (IF_ESTRUCTURAS) por tenant: motivos de alta y modificación.</summary>
    Task<IReadOnlyList<EstructuraOperacionConfig>> GetEstructurasOperacionesAsync(string tenantId, CancellationToken ct = default);

    /// <summary>
    /// Valores DISTINCT no vacíos de un campo mapeado (NombreCampoDestino) en el
    /// último lote de staging del endpoint indicado, ordenados alfabéticamente.
    /// Acepta filtros opcionales sobre otros campos mapeados, cada uno como
    /// (Campo, Operador, Valor) con operadores: = != ~= (contiene) > >= < <= in
    /// (para 'in', Valor es una lista separada por comas).
    /// Usado por el placeholder {{collect:...}} de BodyTemplate/URL.
    /// Si se informa <paramref name="loteActual" />, la lectura se acota a ESE lote (el de la
    /// corrida en curso) en vez del último lote con datos: así un endpoint origen que devolvió
    /// 0 filas en esta corrida no recicla valores de un lote anterior (colect obsoleto).
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Si el nombre de campo (o de filtro) no existe en los mappings activos del endpoint.
    /// </exception>
    Task<List<string>> GetStagingFieldValuesAsync(
        int endpointID, string nombreCampo,
        IReadOnlyList<(string Campo, string Op, string Valor)>? filtros = null,
        CancellationToken ct = default, long? loteActual = null);

    /// <summary>
    /// Id devuelto por la ULTIMA alta (OUTBOUND exitoso) del empleado de un legajo, usada como
    /// fallback de <c>{{collect:...@alta:&lt;ep&gt;}}</c> cuando el snapshot aun no contiene al
    /// empleado recien creado en la misma corrida. Busca el payload mas reciente enviado
    /// (Estado='ENVIADO') hacia <paramref name="endpointIDDestino"/> cuyo campo de cuerpo
    /// <paramref name="campoLegajo"/> (ruta JSON '$.&lt;campoLegajo&gt;') coincida con
    /// <paramref name="valorLegajo"/>, y devuelve su <c>RespuestaDestino</c> (el id llano que
    /// Visma responde en el alta). Null si no hay alta previa para ese legajo.
    /// </summary>
    Task<string?> ObtenerIdDesdeAltaAsync(
        int endpointIDDestino, string campoLegajo, string valorLegajo,
        CancellationToken ct = default);

    // ── Checkpoint incremental (watermark tipado por interfaz+endpoint) ─────

    /// <summary>
    /// Watermark canónico del descubrimiento incremental para (interfaz, endpoint), en la
    /// representación del tipo declarado (datetime 'yyyy-MM-dd HH:mm:ss' UTC, number invariante,
    /// text crudo). Null si no hay fila (cold-start → el motor NO aplica filtro, trae todo).
    /// </summary>
    Task<string?> GetCheckpointAsync(
        int interfaceID, int endpointID, CancellationToken ct = default);

    /// <summary>
    /// Inserta o actualiza el watermark canónico de (interfaz, endpoint). Solo se invoca cuando el
    /// lote cerró COMPLETADO y trajo filas: un fallo o 0 filas no avanza el watermark.
    /// </summary>
    Task UpsertCheckpointAsync(
        int interfaceID, int endpointID, string valorCanonico,
        long? loteID = null, CancellationToken ct = default);

    /// <summary>
    /// MAX observado del campo-checkpoint dentro del staging de un lote, normalizado a su forma
    /// canónica según <paramref name="tipo"/>. Lee la columna de staging indicada
    /// (<paramref name="columnaStaging"/>, patrón ValueNNN) para las filas de ese lote+endpoint y
    /// devuelve null si no hay filas parseables (no avanza el watermark).
    /// </summary>
    Task<string?> GetMaxCheckpointAsync(
        long loteID, int endpointID, string columnaStaging, string tipo,
        CancellationToken ct = default);

    // ── Staging (insert dinámico) ─────────────────────────────────────────────

    /// <summary>
    /// Inserta los registros del JSON de respuesta en la tabla staging del endpoint.
    /// Usa Config_FieldMappings para mapear JSON paths a columnas Value001..Value{StagingSchema.MaxColumnas}.
    /// Retorna el desglose de auditoría (recibidos/nuevos/modificados/sin-cambios/insertados).
    /// </summary>
    Task<StagingResult> InsertStagingAsync(
        int endpointID,
        long loteID,
        string jsonArray,
        string? tenantId = null,
        bool modoIncremental = false,
        CancellationToken ct = default);

    /// <summary>
    /// Upsert del catálogo persistente (<c>Staging_Catalogo</c>): versión única por
    /// (endpoint, tenant), sin LoteID. Delta por <c>EsClaveNegocio</c> + hash de contenido:
    /// clave ausente → INSERT (Origen=AUTO); clave presente con hash distinto → UPDATE sólo si
    /// la fila es AUTO (una fila MANUAL no se pisa: se cuenta como conflicto); hash igual → toca
    /// FechaUltima/UltimoLoteID. Toda fila AUTO tocada queda marcada con <paramref name="loteID"/>
    /// para que <see cref="RetirarCatalogoAusentesAsync"/> no la retire. No retira por sí solo.
    /// </summary>
    Task<StagingResult> UpsertCatalogoAsync(
        int endpointID,
        string? tenantId,
        string jsonArray,
        long loteID,
        CancellationToken ct = default);

    /// <summary>
    /// Baja lógica (<c>EsVigente=0</c>) de las filas AUTO de un (endpoint, tenant) del catálogo que
    /// la captura completa NO tocó (UltimoLoteID distinto de <paramref name="loteID"/>). Nunca hace
    /// hard-delete y jamás retira filas MANUAL. Se llama una sola vez por corrida de catálogo
    /// completada (no por página). Devuelve la cantidad de filas retiradas.
    /// </summary>
    Task<int> RetirarCatalogoAusentesAsync(
        int endpointID,
        string? tenantId,
        long loteID,
        CancellationToken ct = default);

    /// <summary>
    /// Carga manual de filas de catálogo (Origen='MANUAL') contra Staging_Catalogo. Cada fila es un
    /// diccionario NombreCampoDestino → valor (NO JSON de API); los Config_FieldMappings del endpoint
    /// definen las columnas (ColumnaStaging) y la clave de negocio (EsClaveNegocio). El override MANUAL
    /// gana: inserta si la clave no existe y pisa (valores + Origen='MANUAL') si existe, sea AUTO o MANUAL.
    /// Para endpoints virtuales (<c>SinApi</c>) o correcciones de un catálogo capturado. Devuelve el
    /// desglose de filas nuevas/modificadas/sin cambios.
    /// </summary>
    Task<StagingResult> CargarCatalogoManualAsync(
        int endpointID,
        string? tenantId,
        IReadOnlyList<IReadOnlyDictionary<string, string?>> filas,
        string? modificadoPor,
        CancellationToken ct = default);

    /// <summary>
    /// Acción EXPLÍCITA "Recargar/Limpiar catálogo": limpia todas las filas del catálogo de un
    /// (endpoint, tenant) —baja lógica (<c>EsVigente=0</c>) por defecto, o borrado físico con
    /// <paramref name="hardDelete"/>. A diferencia del refresh automático, esta orden humana también
    /// afecta filas MANUAL. Staging_Catalogo no participa de <see cref="PurgarHistoricoAsync"/>; su único
    /// vaciado es esta acción. Devuelve la cantidad de filas afectadas.
    /// </summary>
    Task<int> LimpiarCatalogoAsync(
        int endpointID,
        string? tenantId,
        bool hardDelete = false,
        CancellationToken ct = default);

    /// <summary>
    /// Lee las filas del catálogo persistente (<c>Staging_Catalogo</c>) de un (endpoint, tenant) para la UI:
    /// valores traducidos a nombre de campo (vía <c>Config_FieldMappings</c>) + provenance (<c>Origen</c>),
    /// <c>EsVigente</c>, clave de negocio y auditoría. Con <paramref name="soloVigentes"/> excluye las bajas
    /// lógicas. Alimenta el visor de catálogo y el picker asistido del crosswalk (valor destino válido).
    /// </summary>
    Task<List<CatalogoFila>> GetCatalogoAsync(
        int endpointID,
        string? tenantId,
        bool soloVigentes = true,
        CancellationToken ct = default);

    // ── Crosswalk de traducción de códigos (token xlate:) ─────────────────────

    /// <summary>
    /// Diccionario configurable de dominios de traducción (<c>Config_CatalogoDominios</c>). La UI lo
    /// usa para el selector de dominio y el motor para resolver el <c>Codigo</c> del token
    /// <c>xlate:&lt;codigo&gt;:&lt;campoLogico&gt;</c>. Agregar un dominio es una fila, no código.
    /// </summary>
    Task<List<ConfigCatalogoDominio>> GetCatalogoDominiosAsync(CancellationToken ct = default);

    /// <summary>
    /// Alta/edición de un dominio de traducción. Inserta si el <c>Codigo</c> no existe y lo actualiza
    /// (Nombre/Descripcion) si ya existe. Devuelve el <c>DominioID</c> resultante.
    /// </summary>
    Task<int> SaveCatalogoDominioAsync(ConfigCatalogoDominio dominio, CancellationToken ct = default);

    /// <summary>
    /// Filas del crosswalk (<c>Config_CodigoEquivalencias</c>). Con <paramref name="tenantId"/> no nulo
    /// filtra por tenant destino ('' incluido); nulo = todos los tenants. Con <paramref name="dominioID"/>
    /// filtra por dominio. <paramref name="soloVigentes"/> excluye las bajas lógicas (<c>EsVigente=0</c>).
    /// El motor (CrosswalkResolver) y la UI lo consumen; orden por dominio/campo/código.
    /// </summary>
    Task<List<ConfigCodigoEquivalencia>> GetCodigoEquivalenciasAsync(
        string? tenantId = null,
        int? dominioID = null,
        bool soloVigentes = true,
        CancellationToken ct = default);

    /// <summary>
    /// Upsert de una fila del crosswalk por su clave de resolución (<c>TenantId</c>, <c>DominioID</c>,
    /// <c>CampoLogico</c>, <c>CodigoOrigen</c>): inserta si no existe y actualiza <c>ValorDestino</c>,
    /// <c>EndpointIDDestino</c>, <c>Origen</c>, <c>EsVigente</c> y auditoría si existe. El override MANUAL
    /// gana por defecto (quien edita desde la UI fija <c>Origen='MANUAL'</c>). Devuelve el <c>EquivalenciaID</c>.
    /// </summary>
    Task<int> SaveCodigoEquivalenciaAsync(ConfigCodigoEquivalencia equivalencia, CancellationToken ct = default);

    /// <summary>
    /// Baja lógica (<c>EsVigente=0</c>) o reposición (<c>=1</c>) de una fila del crosswalk. Nunca borra
    /// físicamente: una equivalencia retirada puede reactivarse. Devuelve la cantidad de filas afectadas.
    /// </summary>
    Task<int> SetCodigoEquivalenciaVigenciaAsync(
        int equivalenciaID, bool vigente, string? modificadoPor = null, CancellationToken ct = default);

    /// <summary>
    /// Encuentro MANUAL↔AUTO del crosswalk (<b>flip</b>), por fila y matcheado por la clave de resolución
    /// (<c>TenantId</c>,<c>DominioID</c>,<c>CampoLogico</c>,<c>CodigoOrigen</c>). Cada fila de
    /// <paramref name="propuestasAuto"/> es un valor AUTO (derivado del catálogo/seed) que se reconcilia
    /// contra lo existente: sin fila → INSERT AUTO; fila AUTO → refresh (última derivación gana); fila
    /// MANUAL en <b>acuerdo</b> (mismo <c>ValorDestino</c>) → se <b>promueve a AUTO/validada</b> (la
    /// auditoría lo refleja); fila MANUAL en <b>desacuerdo</b> → NO se pisa (override deliberado gana) y se
    /// flaggea como conflicto (warning + contador) para revisión. Espejo de <see cref="UpsertCatalogoAsync"/>.
    /// </summary>
    Task<CrosswalkFlipResult> ReconciliarCrosswalkAsync(
        IReadOnlyList<ConfigCodigoEquivalencia> propuestasAuto,
        string? modificadoPor = null,
        CancellationToken ct = default);

    // ── Outbound queue ────────────────────────────────────────────────────────

    Task EnqueueOutboundAsync(
        long loteID,
        int interfaceID,
        int endpointIDDestino,
        string payloadJson,
        string? pathVariables = null,
        CancellationToken ct = default);

    /// <summary>
    /// Cola outbound por ENDPOINT DESTINO (no por lote): retorna los payloads
    /// destinados al endpoint indicado que están 'PENDIENTE' o 'REINTENTO',
    /// en orden FIFO. Esto permite que un payload marcado 'REINTENTO' tras un
    /// fallo se reintente en la próxima corrida del paso OUTBOUND hacia ese
    /// mismo destino, aunque pertenezca a un lote anterior. Los 'ERROR'
    /// (dead-letter tras agotar intentos) y los de otros destinos se excluyen.
    /// </summary>
    Task<List<OutboundPayload>> GetPendingOutboundAsync(
        int endpointIDDestino,
        CancellationToken ct = default);

    Task UpdateOutboundEstadoAsync(
        long outboundID,
        string estado,
        int? httpStatus = null,
        string? respuesta = null,
        string? error = null,
        CancellationToken ct = default);

    /// <summary>
    /// URL_Base distintas con esquema file:// (destinos outbound de tipo archivo).
    /// Incluye endpoints inactivos: el worker de retención también debe purgar
    /// los directorios de un destino dado de baja para no dejar huérfanos.
    /// </summary>
    Task<List<string>> GetFileOutputDirsAsync(CancellationToken ct = default);

    // ── Log ───────────────────────────────────────────────────────────────────

    Task<long> InsertBatchLogAsync(LogBatch batch, CancellationToken ct = default);
    /// <summary>Estampa el modo de ejecución del lote ("SIMULACIÓN" en dry-run; NULL en firme).
    /// Se llama tras abrir el lote y consumir los parámetros de corrida.</summary>
    Task SetLoteModoEjecucionAsync(long loteID, string modo, CancellationToken ct = default);
    Task UpdateBatchLogAsync(LogBatch batch, CancellationToken ct = default);
    Task<long> InsertStepLogAsync(LogStep step, CancellationToken ct = default);
    Task UpdateStepLogAsync(LogStep step, CancellationToken ct = default);
    Task<long> InsertPaginaLogAsync(LogPagina pagina, CancellationToken ct = default);
    Task UpdatePaginaLogAsync(LogPagina pagina, CancellationToken ct = default);

    /// <summary>
    /// Barrido de lotes huérfanos (§9): cierra los lotes <c>EN_PROCESO</c> cuyo Engine murió a
    /// mitad, junto con sus steps (<c>INICIADO</c>) y páginas (<c>EN_PROCESO</c>). Un lote se toma
    /// por huérfano solo si la interfaz a la que pertenece NO está ahora bajo un lease vigente
    /// (<c>EjecutandoPor</c> con <c>LeaseHasta</c> en el futuro), de modo que en un despliegue con
    /// varias instancias del Engine nunca se interrumpe una corrida que otra instancia sí tiene en
    /// vuelo. Idempotente: si no hay huérfanos no toca nada.
    /// </summary>
    /// <param name="estado">Estado terminal a asignar (p. ej. <c>INTERRUMPIDO</c>).</param>
    /// <param name="mensaje">Texto que se guarda en el lote/steps/páginas como causa.</param>
    /// <returns>Cantidad de lotes cerrados por el barrido.</returns>
    Task<int> BarrerLotesHuerfanosAsync(
        string estado, string mensaje, CancellationToken ct = default);

    // ── Schema ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Inicializa la base de datos SQLite ejecutando el schema si las tablas
    /// no existen. Se llama en el startup del servicio.
    /// </summary>
    Task EnsureSchemaAsync(CancellationToken ct = default);

    // ── Lectura para UI (dashboard, logs, estadísticas) ────────────────────────

    /// <summary>Conteos globales para el dashboard (interfaces/endpoints/auths/tenants activos).</summary>
    Task<DashboardCounts> GetDashboardCountsAsync(CancellationToken ct = default);

    /// <summary>Todas las interfaces (activas e inactivas) con sus pasos.</summary>
    Task<List<ConfigInterface>> GetAllInterfacesAsync(CancellationToken ct = default);

    /// <summary>
    /// Diccionario de tipos de interfaz (Config_InterfaceTipos) con sus flags de capacidad.
    /// La UI lo usa para el selector/filtro; el motor lee los flags del tipo de la interfaz.
    /// </summary>
    Task<List<ConfigInterfaceTipo>> GetInterfaceTiposAsync(CancellationToken ct = default);

    /// <summary>Lista de lotes con filtros opcionales (estado, interfaceID), más recientes primero.</summary>
    Task<List<LogBatch>> GetBatchesAsync(
        string? estado = null, int? interfaceID = null, int limit = 100,
        bool excluirSyncTenants = false, CancellationToken ct = default);

    /// <summary>Un lote por ID (cabecera).</summary>
    Task<LogBatch?> GetBatchAsync(long loteID, CancellationToken ct = default);

    /// <summary>Steps de un lote.</summary>
    Task<List<LogStep>> GetBatchStepsAsync(long loteID, CancellationToken ct = default);

    /// <summary>Páginas de inbound de un lote.</summary>
    Task<List<LogPagina>> GetBatchPaginasAsync(long loteID, CancellationToken ct = default);

    /// <summary>
    /// Payloads del lote en Outbound_PayloadQueue con su estado de entrega.
    /// includePayload=false no trae el JSON (modo Cliente: solo trazas de entrega).
    /// </summary>
    Task<List<LotePayload>> GetLotePayloadsAsync(long loteID, bool includePayload = true, CancellationToken ct = default);

    /// <summary>
    /// La cola de salida (Outbound_PayloadQueue) vista por fuera de un lote: permite detectar
    /// cartas muertas (Estado='ERROR', que el dispatcher ya no reclama) y reintentos trabados,
    /// con interfaz y destino nombrados para poder operar sin ir lote por lote.
    /// Más recientes primero. Por defecto NO trae el JSON de cada payload (la vista global es de
    /// trazas de entrega; el contenido se ve en el detalle del lote). includePayload=true lo carga.
    /// </summary>
    Task<List<ColaPayload>> GetColaOutboundAsync(
        string? estado = null, int? endpointID = null, long? loteID = null, int limit = 200,
        bool includePayload = false, CancellationToken ct = default);

    /// <summary>
    /// Conteo de payloads por Estado sobre TODA la cola, sin filtros. Los estados salen de los
    /// datos, no del enum: la cola admite valores que el código no escribe (p. ej. CANCELADO
    /// aplicado a mano) y la UI no debe perderlos de vista.
    /// </summary>
    Task<Dictionary<string, int>> GetColaOutboundEstadosAsync(CancellationToken ct = default);

    /// <summary>Conteo de novedades (TipoNovedad -> cantidad) en staging para un lote.</summary>
    Task<Dictionary<string, int>> GetNovedadesLoteAsync(long loteID, CancellationToken ct = default);

    /// <summary>Estado de los tokens cacheados (sin exponer el valor del token).</summary>
    Task<List<TokenEstado>> GetEstadoTokensAsync(CancellationToken ct = default);

    /// <summary>Estadísticas de ejecución agregadas por interfaz.</summary>
    Task<List<EstadisticaInterfaz>> GetEstadisticasAsync(CancellationToken ct = default);

    /// <summary>
    /// Registros de staging de un lote para la UI: filas con campos traducidos a nombre,
    /// limitadas a 'limit', más el total real por si hay más. Agrupadas por endpoint.
    /// </summary>
    Task<StagingDetalleLote> GetStagingDetalleLoteAsync(
        long loteID, int limit = 100, CancellationToken ct = default);

    /// <summary>
    /// Historial de ejecuciones completadas con filtros opcionales.
    /// Retorna DTOs con propiedades computadas (DuracionFormato, EstadoClass, etc.)
    /// para usar en Monitor tab Historial.
    /// 
    /// Parámetros opcionales:
    /// - interfaceId: filtrar por InterfaceID (null = todas las interfaces)
    /// - estado: filtrar por Estado (ej: "COMPLETADO", "COMPLETADO_CON_ERRORES", null = todos)
    /// - fechaDesde: filtrar por FechaInicio >= (null = sin límite)
    /// - fechaHasta: filtrar por FechaInicio <= (null = sin límite)
    /// - limit: máximo de registros a retornar (default 50)
    /// 
    /// Retorna ordenado por FechaInicio DESC (más recientes primero).
    /// </summary>
    Task<List<ExecutionBatchDTO>> GetExecutionHistoryAsync(
        int? interfaceId = null, string? estado = null, DateTime? fechaDesde = null,
        DateTime? fechaHasta = null, int limit = 50, CancellationToken ct = default);

    /// <summary>
    /// Detalles de steps de un lote específico (para modal en Monitor).
    /// Retorna lista de steps con propiedades computadas (DuracionFormato, EstadoClass,
    /// EstadoBadgeClass, TieneError, FueExitoso) ordenada por PasoNumero ascendente.
    /// 
    /// Incluye información de HTTP status codes y detalle de errores para debugging.
    /// </summary>
    Task<List<ExecutionStepDTO>> GetExecutionStepsAsync(
        long loteID, CancellationToken ct = default);

    /// <summary>
    /// Obtiene extracto de logs del motor para un lote específico.
    /// Lee el archivo engine.log y retorna las líneas que contienen el LoteID,
    /// limitadas a las últimas N líneas especificadas.
    /// 
    /// Se usa en Diagnóstico para visualizar errores de inicialización de lote
    /// (batch-level errors, Paso 0 / INICIO_LOTE).
    /// 
    /// Retorna lista vacía si:
    /// - El archivo engine.log no existe
    /// - No hay líneas con el LoteID en el log
    /// </summary>
    Task<List<string>> GetMotorLogAsync(long loteID, int maxLines = 50, CancellationToken ct = default);

    /// <summary>
    /// Captura datos origen (Staging_GenericData) para diagnóstico de errores de Variable Pendiente.
    /// Extrae todos los campos del JSON de staging, normaliza con Config_FieldMappings, y marca
    /// campos faltantes (NULL o vacíos) para visualización en rojo en la UI.
    /// 
    /// Retorna null si no hay fila staging para ese legajo/endpoint, o SourceDataSnapshot completo
    /// con Campos, CamposFaltantes, y traducciones disponibles.
    /// </summary>
    Task<SourceDataSnapshot?> GetSourceDataSnapshotAsync(long loteID, string? legajo, int endpointID, CancellationToken ct = default);

    // ── CRUD Authentication (Bloque B) ─────────────────────────────────────────

    /// <summary>Todas las autenticaciones (activas e inactivas), con sus Params.</summary>
    Task<List<ConfigAuthentication>> GetAllAuthsAsync(CancellationToken ct = default);

    /// <summary>Una auth por ID incluyendo inactivas (para edición), con Params.</summary>
    Task<ConfigAuthentication?> GetAuthByIdAnyAsync(int authID, CancellationToken ct = default);

    /// <summary>
    /// Una auth por SistemaOrigen (incluye inactivas), devuelta como objeto COMPLETO,
    /// idéntico a <see cref="GetAuthByIdAnyAsync"/>: todos los campos directos, el valor real
    /// de EsActivo y los Params. Devuelve null si no existe. Usado por la inyección de secrets
    /// (patrón cargar-sobreescribir-guardar), donde cargar el objeto completo es lo que hace
    /// seguro re-guardar sin pisar EsActivo ni los campos directos (SaveAuthAsync los escribe
    /// sin COALESCE).
    /// </summary>
    Task<ConfigAuthentication?> GetAuthBySistemaOrigenAsync(string sistemaOrigen, CancellationToken ct = default);

    /// <summary>
    /// Inserta o actualiza una auth. Si authID=0 inserta y retorna el nuevo ID.
    /// Los campos sensibles (ApiKey, ApiSecret, Password) solo se actualizan si vienen
    /// con valor no-nulo (null = conservar el guardado). También upserta los Params.
    /// </summary>
    Task<int> SaveAuthAsync(ConfigAuthentication auth, CancellationToken ct = default);

    /// <summary>Baja lógica (EsActivo=0) de una auth.</summary>
    Task DeleteAuthAsync(int authID, CancellationToken ct = default);

    // ── CRUD Endpoints (Bloque B) ──────────────────────────────────────────────

    Task<List<ConfigEndpoint>> GetAllEndpointsAsync(CancellationToken ct = default);
    Task<ConfigEndpoint?> GetEndpointByIdAnyAsync(int endpointID, CancellationToken ct = default);
    /// <summary>Inserta (id=0) o actualiza endpoint + sus Headers y Params. Retorna el ID.</summary>
    Task<int> SaveEndpointAsync(ConfigEndpoint endpoint, CancellationToken ct = default);
    Task DeleteEndpointAsync(int endpointID, CancellationToken ct = default);

    /// <summary>
    /// EndpointIDs usados como inbound por al menos un paso SYNC_TENANTS. Un endpoint
    /// se considera "de sincronización de tenants" sii aparece en este conjunto; la
    /// clasificación es derivada del uso (no hay columna de tipo en Config_Endpoints).
    /// Solo lectura, usado por la página de Endpoints para particionar en dos secciones.
    /// </summary>
    Task<HashSet<int>> GetEndpointIdsSyncTenantsAsync(CancellationToken ct = default);

    // ── CRUD FieldMappings (Bloque B) ──────────────────────────────────────────

    /// <summary>Mappings de un endpoint (activos e inactivos) para edición.</summary>
    Task<List<ConfigFieldMapping>> GetFieldMappingsAnyAsync(int endpointID, CancellationToken ct = default);
    /// <summary>Reemplaza todos los field mappings de un endpoint con la lista dada (CRUD desde UI).</summary>
    Task SaveFieldMappingsAsync(int endpointID, List<ConfigFieldMapping> mappings, CancellationToken ct = default);

    // ── CRUD Interfaces + Steps (Bloque B) ─────────────────────────────────────

    Task<int> SaveInterfaceAsync(ConfigInterface iface, CancellationToken ct = default);
    Task DeleteInterfaceAsync(int interfaceID, CancellationToken ct = default);
    /// <summary>Reemplaza los steps de una interfaz con la lista dada.</summary>
    Task SaveInterfaceStepsAsync(int interfaceID, List<ConfigInterfaceStep> steps, CancellationToken ct = default);

    /// <summary>
    /// Pone la interfaz en cola de ejecución inmediata (ProximaEjecucion = NULL):
    /// el scheduler del Engine la toma en su próximo tick. Solo aplica si la
    /// interfaz existe y está activa; devuelve false en caso contrario (no encola).
    /// </summary>
    Task<bool> TriggerInterfaceAsync(int interfaceID, CancellationToken ct = default);

    /// <summary>
    /// Igual que <see cref="TriggerInterfaceAsync(int, CancellationToken)"/> pero adjunta
    /// parámetros de corrida a demanda ({{param:clave}}). Se serializan a JSON y se guardan
    /// en Config_Interfaces.ParametrosEjecucion (scratch efímero) para que el Engine los consuma
    /// al abrir el lote. Si <paramref name="parametros"/> es null/vacío, el scratch queda NULL.
    /// </summary>
    Task<bool> TriggerInterfaceAsync(int interfaceID, IReadOnlyDictionary<string, string>? parametros, CancellationToken ct = default);

    /// <summary>
    /// Lee y limpia (en una transacción) los parámetros de corrida pendientes de la interfaz.
    /// Devuelve el JSON crudo {"clave":"valor"} o null si no había. Lo invoca sólo la instancia
    /// dueña del claim, al abrir el lote.
    /// </summary>
    Task<string?> ConsumeParametrosEjecucionAsync(int interfaceID, CancellationToken ct = default);

    /// <summary>
    /// Claves {{param:clave}} distintas referenciadas por las plantillas (URL/body del endpoint
    /// y override de body del paso) de los pasos activos de la interfaz. Orden alfabético. Vacío
    /// si la interfaz no declara parámetros. Lo usa la Web para armar el formulario del disparo.
    /// </summary>
    Task<IReadOnlyList<string>> GetParametrosInterfazAsync(int interfaceID, CancellationToken ct = default);

    // ── CRUD TransformMappings (Bloque B) ──────────────────────────────────────

    Task SaveTransformMappingsAsync(int interfaceID, List<TransformMapping> mappings, CancellationToken ct = default);

    Task<long> IniciarDespachoAsync(OutboundDespacho despacho, CancellationToken ct = default);
    Task FinalizarDespachoAsync(long despachoID, string resultado, string? estadoCola = null,
        int? httpStatus = null, string? respuesta = null, string? detalle = null, CancellationToken ct = default);
    Task<bool> BloquearOutboundAsync(long outboundID, string motivo, CancellationToken ct = default);
    Task<List<OutboundDespacho>> GetDespachosLoteAsync(long loteID, CancellationToken ct = default);

    // ── Mantenimiento / purga histórica ──

    /// <summary>
    /// Previsualiza (sin modificar nada) qué se eliminaría al purgar el histórico con una
    /// retención de <paramref name="dias"/> días: la fecha de corte y los conteos por tabla
    /// de los lotes vencidos (FechaInicio &lt;= corte) y sus hijos en cascada.
    /// </summary>
    Task<PurgaPreview> GetPurgaPreviewAsync(int dias, CancellationToken ct = default);

    /// <summary>
    /// Elimina el histórico vencido (lotes con FechaInicio &lt;= corte y sus hijos en cascada)
    /// dentro de una transacción. Si <paramref name="vacuum"/> es true (default), ejecuta VACUUM
    /// tras el commit para recuperar espacio; el worker de retención lo pasa en false para
    /// evitar el coste/lock de reescribir el .db mientras el Engine escribe.
    /// </summary>
    Task<PurgaResultado> PurgarHistoricoAsync(int dias, bool vacuum = true, CancellationToken ct = default);

    // ── Métricas y Observabilidad (Fase 1: Captura Integral) ──────────────────

    /// <summary>
    /// Obtiene lista de errores de diagnóstico por lote.
    /// </summary>
    Task<List<LogErrorDiagnostico>> GetErroresDiagnosticoAsync(
        int loteID, CancellationToken ct = default);
    
    /// <summary>
    /// Obtiene todos los errores de diagnóstico registrados.
    /// </summary>
    Task<List<LogErrorDiagnostico>> GetTodosLosErroresDiagnosticoAsync(CancellationToken ct = default);

    /// <summary>
    /// Obtiene métricas inbound (HTTP calls) para un lote.
    /// </summary>
    Task<LogInboundMetrics?> GetMetricasInboundAsync(
        int loteID, CancellationToken ct = default);

    /// <summary>
    /// Obtiene métricas outbound (payloads despachados) para un lote.
    /// </summary>
    Task<LogOutboundMetrics?> GetMetricasOutboundAsync(
        int loteID, CancellationToken ct = default);

    /// <summary>
    /// Obtiene resumen de reconciliación (códigos C1-C7) para un lote.
    /// </summary>
    Task<List<LogReconciliacionResumen>> GetReconciliacionResumenAsync(
        int loteID, CancellationToken ct = default);

    /// <summary>
    /// Obtiene parámetros consumidos en un lote.
    /// </summary>
    Task<List<LogParametrosConsumidos>> GetParametrosConsumidosAsync(
        int loteID, CancellationToken ct = default);

    /// <summary>
    /// Obtiene checkpoints aplicados en un lote.
    /// </summary>
    Task<List<LogCheckpointAplicado>> GetCheckpointsAplicadosAsync(
        int loteID, CancellationToken ct = default);

    /// <summary>
    /// Obtiene detalles de rechazos de validación para un lote.
    /// </summary>
    Task<List<LogRechazoDetalle>> GetRechazosDetalleAsync(
        int loteID, CancellationToken ct = default);

    /// <summary>
    /// Inserta métricas agregadas de inbound (HTTP calls).
    /// </summary>
    Task InsertInboundMetricsAsync(LogInboundMetrics metricas, CancellationToken ct = default);

    /// <summary>
    /// Inserta métricas agregadas de outbound (payloads despachados).
    /// </summary>
    Task InsertOutboundMetricsAsync(LogOutboundMetrics metricas, CancellationToken ct = default);

    /// <summary>
    /// Inserta resumen agregado de códigos de reconciliación (C1-C7).
    /// </summary>
    Task InsertReconciliacionResumenAsync(LogReconciliacionResumen resumen, CancellationToken ct = default);

    /// <summary>
    /// Inserta parámetros dinámicos consumidos en el lote.
    /// </summary>
    Task InsertParametrosConsumidosAsync(List<LogParametrosConsumidos> parametros, CancellationToken ct = default);

    /// <summary>
    /// Inserta el valor de un checkpoint (watermark) aplicado.
    /// </summary>
    Task InsertCheckpointAplicadoAsync(LogCheckpointAplicado checkpoint, CancellationToken ct = default);

    /// <summary>
    /// Inserta detalles granulares de rechazos de validación.
    /// </summary>
    Task InsertRechazoDetalleAsync(List<LogRechazoDetalle> rechazos, CancellationToken ct = default);

    /// <summary>
    /// Inserta error con contexto integral (tabla central de diagnóstico).
    /// Devuelve el ErrorDiagnosticoID asignado.
    /// </summary>
    Task<int> InsertErrorDiagnosticoAsync(LogErrorDiagnostico error, CancellationToken ct = default);

    /// <summary>
    /// Actualiza la RutaAtajo de un error ya insertado.
    /// </summary>
    Task UpdateErrorRutaAtaljoAsync(long errorDiagnosticoID, string? rutaAtajo, CancellationToken ct = default);

    // ── Resolución de Errores (Fase 2.1) ─────────────────────────────────────

    /// <summary>
    /// Marca un error como resuelto con auditor, notas y duración.
    /// </summary>
    Task<bool> UpdateErrorResueltoAsync(
        long errorDiagnosticoID, 
        string auditor, 
        string? notas, 
        CancellationToken ct = default);

    /// <summary>
    /// Obtiene errores no resueltos (FechaResolucion IS NULL).
    /// </summary>
    Task<List<LogErrorDiagnostico>> GetErroresNoResueltosAsync(CancellationToken ct = default);

    /// <summary>
    /// Obtiene errores resueltos (FechaResolucion IS NOT NULL).
    /// </summary>
    Task<List<LogErrorDiagnostico>> GetErroresResueltosAsync(CancellationToken ct = default);

    /// <summary>
    /// Calcula duración promedia entre FechaError y FechaResolucion para errores resueltos.
    /// </summary>
    Task<double?> GetDuracionPromediaAsync(CancellationToken ct = default);

    /// <summary>
    /// Inserta cambios en la configuración del sistema (auditoría).
    /// </summary>
    Task InsertAuditoriaConfiguracionAsync(
        string tablaAfectada, string operacionTipo, string registroID,
        string? camposAnterior, string? camposNuevo, string? motivo = null,
        CancellationToken ct = default);
}

// ── Modelos de lectura para UI ───────────────────────────────────────────────

public class DashboardCounts
{
    public int InterfacesActivas { get; set; }
    public int EndpointsActivos  { get; set; }
    public int AuthsActivas       { get; set; }
    public int TenantsActivos     { get; set; }
    public int LotesHoy           { get; set; }
    /// <summary>Payloads en 'ERROR' (carta muerta): el dispatcher no los reclama más.</summary>
    public int ColaEnError        { get; set; }
    /// <summary>Payloads en 'REINTENTO' esperando una próxima corrida hacia su destino.</summary>
    public int ColaReintento      { get; set; }
}

/// <summary>Fila para la página de Tenants: un tenant con su sistema (Auth) y estado.</summary>
public class TenantRow
{
    public int      TenantID            { get; set; }
    public int      AuthID              { get; set; }
    public string   SistemaOrigen       { get; set; } = string.Empty;
    public string   TenantCode          { get; set; } = string.Empty;
    public string?  NombreTenant        { get; set; }
    public bool     EsActivo            { get; set; }
    public DateTime? FechaSincronizacion { get; set; }
}

/// <summary>
/// Fila de la alerta proactiva del dashboard: un tenant inaccesible (EsActivo=0) que todavía
/// está referenciado por un paso de una interfaz activa (combinación que fallará en ejecución).
/// </summary>
public class TenantEnRiesgo
{
    public string  SistemaOrigen   { get; set; } = "";
    public string  TenantCode      { get; set; } = "";
    public string? NombreTenant    { get; set; }
    public string  NombreInterface { get; set; } = "";
}

/// <summary>
/// Salud de tenants de un Auth para el panel "Estado de conexiones" del dashboard.
/// Una fila por AuthID que tenga al menos un tenant. InactivosEnUso = tenants inactivos
/// (EsActivo=0) de este Auth cuyo TenantCode está referenciado por un paso de una interfaz
/// activa (mismo criterio que GetTenantsInaccesiblesEnUsoAsync).
/// </summary>
public class TenantHealthAuth
{
    public int AuthID           { get; set; }
    public int TotalTenants     { get; set; }
    public int TenantsActivos   { get; set; }
    public int TenantsInactivos { get; set; }
    public int InactivosEnUso   { get; set; }
}

public class TokenEstado
{
    public int      AuthID        { get; set; }
    public string   SistemaOrigen { get; set; } = string.Empty;
    public string   TipoAuth      { get; set; } = string.Empty;
    public bool     TieneToken    { get; set; }
    public DateTime? FechaExpiracion { get; set; }
    /// <summary>VIGENTE | POR_VENCER | VENCIDO | SIN_TOKEN</summary>
    public string   Estado        { get; set; } = "SIN_TOKEN";
}

public class EstadisticaInterfaz
{
    public int      InterfaceID     { get; set; }
    public string   NombreInterface { get; set; } = string.Empty;
    public int      TotalLotes      { get; set; }
    public int      LotesCompletados { get; set; }
    public int      LotesConError   { get; set; }
    public int      LotesFallidos   { get; set; }
    public long     TotalRegistros  { get; set; }
    public double   DuracionPromedioSeg { get; set; }
    public DateTime? UltimaEjecucion { get; set; }
}

/// <summary>Detalle de registros de staging de un lote, agrupado por endpoint, para la UI.</summary>
public class StagingDetalleLote
{
    public int TotalFilas { get; set; }
    public List<StagingGrupoEndpoint> Grupos { get; set; } = new();
}

public class StagingGrupoEndpoint
{
    public int    EndpointID     { get; set; }
    public string NombreEndpoint { get; set; } = string.Empty;
    public int    TotalEndpoint  { get; set; }
    /// <summary>Nombres de campo (columnas) a mostrar, en orden.</summary>
    public List<string> Columnas  { get; set; } = new();
    public List<StagingRow> Filas  { get; set; } = new();
}

// ── Modelos de log (internos al repositorio) ─────────────────────────────────

/// <summary>
/// Desglose de auditoría de una inserción en staging.
/// Recibidos  = registros que trajo la API en esta llamada.
/// Nuevos     = no existían en Staging_RecordState (solo incremental).
/// Modificados= existían pero cambió el hash de contenido (solo incremental).
/// SinCambios = existían con mismo hash → ignorados (solo incremental).
/// Insertados = filas efectivamente escritas en Staging_GenericData (Nuevos+Modificados;
///              en modo NO incremental = Recibidos).
/// </summary>
public readonly record struct StagingResult(
    int Recibidos, int Nuevos, int Modificados, int SinCambios, int Insertados)
{
    public static StagingResult Vacio => new(0, 0, 0, 0, 0);

    /// <summary>Suma dos resultados (para acumular por página/lote).</summary>
    public StagingResult Sumar(StagingResult o) => new(
        Recibidos + o.Recibidos, Nuevos + o.Nuevos, Modificados + o.Modificados,
        SinCambios + o.SinCambios, Insertados + o.Insertados);
}

/// <summary>
/// Resultado del flip MANUAL↔AUTO del crosswalk (<see cref="IRepository.ReconciliarCrosswalkAsync"/>).
/// <c>Insertados</c>=filas AUTO nuevas; <c>Promovidos</c>=MANUAL en acuerdo promovidas a AUTO/validada;
/// <c>Modificados</c>=filas AUTO refrescadas (valor distinto); <c>SinCambios</c>=ya coincidían;
/// <c>Conflictos</c>=MANUAL en desacuerdo, no pisadas (override gana), flaggeadas para revisión.
/// </summary>
public readonly record struct CrosswalkFlipResult(
    int Insertados, int Promovidos, int Modificados, int SinCambios, int Conflictos)
{
    public static CrosswalkFlipResult Vacio => new(0, 0, 0, 0, 0);
}

public class LogBatch
{
    public long    LoteID                  { get; set; }
    public int?    InterfaceID             { get; set; }
    public int?    EndpointID              { get; set; }
    public string  SistemaOrigen           { get; set; } = string.Empty;
    public string  NombreInterface         { get; set; } = string.Empty;
    public string  Estado                  { get; set; } = "EN_PROCESO";
    public DateTime FechaInicio            { get; set; } = DateTime.UtcNow;
    public DateTime? FechaFin              { get; set; }
    public int?    TiempoTotal_Ms          { get; set; }
    public int     TotalRegistrosProcesados { get; set; } = 0;
    public int     RegistrosRecibidos      { get; set; } = 0;
    public int     RegistrosNuevos         { get; set; } = 0;
    public int     RegistrosModificados    { get; set; } = 0;
    public int     RegistrosSinCambios     { get; set; } = 0;
    public int     RegistrosError          { get; set; } = 0;
    public string? HostEjecucion           { get; set; } = Environment.MachineName;
    public string? UsuarioEjecucion        { get; set; }
    public string? MensajeErrorGeneral     { get; set; }
    /// <summary>Modo de ejecución del lote: "SIMULACIÓN" en dry-run (no se envían payloads);
    /// NULL en corridas programadas y manuales "en firme". Único rastro persistente de la
    /// simulación cuando el transform no produce payloads.</summary>
    public string? ModoEjecucion           { get; set; }

    /// <summary>Resumen derivado de trazas del lote; nunca de los contadores de staging.</summary>
    public ResultadoLote Resultado { get; set; } = new();

    public bool TieneIncidenciasResultado =>
        Estado is "FALLIDO" or "CON_ERRORES" or "INTERRUMPIDO" or "OMITIDO" ||
        RegistrosError > 0 || Resultado.Pendientes > 0 || Resultado.Errores > 0 ||
        Resultado.Cuarentena > 0 || Resultado.Omitidas > 0 ||
        Resultado.Bloqueados > 0 || Resultado.BloqueosValidacion > 0 || Resultado.ErroresHeredados > 0 ||
        (ModoEjecucion == "SIMULACIÓN" && Resultado.Enviados > 0);

    public bool EntregaCompleta => Estado == "COMPLETADO" && !TieneIncidenciasResultado &&
        Resultado.TotalPayloads > 0 && Resultado.Enviados == Resultado.TotalPayloads;

    /// <summary>Verdadero cuando el titular ya anuncia "Sin diferencias en N comparación(es)",
    /// para que el detalle complementario no repita el mismo conteo.</summary>
    public bool TitularSinDiferencias =>
        Resultado.TotalPayloads == 0 && Estado == "COMPLETADO" && !TieneIncidenciasResultado &&
        Resultado.SinDiferencias > 0 && Resultado.AltasPreparadas == 0 &&
        Resultado.ModificacionesPreparadas == 0;

    /// <summary>Detalle del resultado sin duplicar lo que ya dice el titular.</summary>
    public string DetalleResultado =>
        TitularSinDiferencias ? Resultado.DetalleComplementario : Resultado.Detalle;

    public string ResumenResultado
    {
        get
        {
            var prefijo = Estado == "EN_PROCESO" ? "En curso · " : "";
            if (ModoEjecucion == "SIMULACIÓN") prefijo += "Simulación · ";
            if (Resultado.TotalPayloads > 0)
                return prefijo + $"{Resultado.Enviados}/{Resultado.TotalPayloads} envíos confirmados";
            if (TitularSinDiferencias)
                return prefijo + $"Sin diferencias en {Resultado.SinDiferencias} comparación(es)";
            return prefijo + "Sin envíos confirmados";
        }
    }
}

/// <summary>
/// Estado actual de las entregas y acciones preparadas de un lote. Un payload puede
/// contener varias entidades; ENVIADO confirma transporte, no filas actualizadas.
/// Las comparaciones cuentan evaluaciones, no personas únicas entre reconciliaciones.
/// </summary>
public class ResultadoLote
{
    public long LoteID { get; set; }
    public int TotalPayloads { get; set; }
    public int Enviados { get; set; }
    public int Simulados { get; set; }
    public int Errores { get; set; }
    public int Bloqueados { get; set; }
    public int BloqueosValidacion { get; set; }
    public int DependenciasOmitidas { get; set; }
    public int ErroresHeredados { get; set; }
    public int PayloadsHeredadosConError { get; set; }
    public int ErroresPropiosDespacho { get; set; }
    public bool DespachosReconstruidos { get; set; }
    public int Pendientes { get; set; }
    public string DetalleHeredados => ErroresHeredados == 0 ? "" :
        $"{ErroresHeredados} incidencia(s) durante esta ejecución sobre payloads de lotes anteriores, {PayloadsHeredadosConError} payload(s)" +
        (DespachosReconstruidos ? " · reconstruido del log (alcance parcial)" : "");
    public int Comparaciones { get; set; }
    public int AltasPreparadas { get; set; }
    public int ModificacionesPreparadas { get; set; }
    public int SinDiferencias { get; set; }
    public int Cuarentena { get; set; }
    public int Omitidas { get; set; }
    public int Descartadas { get; set; }

    public string Detalle => DetalleDe(incluirSinDiferencias: true);

    /// <summary>Detalle sin el fragmento "N comparación(es) sin diferencias", para vistas
    /// donde el titular ya anuncia ese conteo y repetirlo no aporta.</summary>
    public string DetalleComplementario => DetalleDe(incluirSinDiferencias: false);

    private string DetalleDe(bool incluirSinDiferencias)
    {
        var partes = new List<string>();
        if (Simulados > 0) partes.Add($"{Simulados} simulado(s), no enviados");
        if (Pendientes > 0) partes.Add($"{Pendientes} pendiente(s)/en reintento");
        if (Errores > 0) partes.Add($"{Errores} envío(s) con error");
        if (Bloqueados > 0) partes.Add($"{Bloqueados} payload(s) bloqueado(s), sin reintento");
        if (BloqueosValidacion > 0) partes.Add($"{BloqueosValidacion} entidad(es) bloqueada(s) por validación");
        if (DependenciasOmitidas > 0) partes.Add($"{DependenciasOmitidas} paso(s) omitido(s) por dependencia");
        if (AltasPreparadas > 0) partes.Add($"{AltasPreparadas} alta(s) preparada(s)");
        if (ModificacionesPreparadas > 0) partes.Add($"{ModificacionesPreparadas} modificación(es) preparada(s)");
        if (incluirSinDiferencias && SinDiferencias > 0) partes.Add($"{SinDiferencias} comparación(es) sin diferencias");
        if (Cuarentena > 0) partes.Add($"{Cuarentena} en cuarentena");
        if (Omitidas > 0) partes.Add($"{Omitidas} acción(es) no preparada(s)");
        if (Descartadas > 0) partes.Add($"{Descartadas} descartada(s) por filtro");
        if (TotalPayloads == 0 && Comparaciones == 0)
            partes.Add("Sin trazas de entrega o comparación; staging no acredita cambios en destino");
        return string.Join(" · ", partes);
    }
}

public class LogStep
{
    public long    StepID             { get; set; }
    public long    LoteID             { get; set; }
    public int     PasoNumero         { get; set; }
    public string  NombrePaso         { get; set; } = string.Empty;
    public string  EstadoPaso         { get; set; } = "INICIADO";
    public DateTime FechaInicio       { get; set; } = DateTime.UtcNow;
    public DateTime? FechaFin         { get; set; }
    public int?    Duracion_Ms        { get; set; }
    public int     RegistrosAfectados { get; set; } = 0;
    public int     RegistrosRecibidos   { get; set; } = 0;
    public int     RegistrosNuevos      { get; set; } = 0;
    public int     RegistrosModificados { get; set; } = 0;
    public int     RegistrosSinCambios  { get; set; } = 0;
    /// <summary>Embudo del paso (transform/salida): entrada/salida/descartados. Null = no aplica.</summary>
    public int?    RegistrosEntrada     { get; set; }
    public int?    RegistrosSalida      { get; set; }
    public int?    RegistrosDescartados { get; set; }
    public int?    BloqueosValidacion { get; set; }
    public int?    HTTP_StatusCode    { get; set; }
    public string? ContextoPayload    { get; set; }
    public string? DetalleError       { get; set; }
}

/// <summary>
/// Estado de un payload del lote en Outbound_PayloadQueue.
/// Alimenta los drill-down del pipeline: transform (PayloadJSON producido)
/// y salida (entrega: estado, respuesta, errores).
/// </summary>
public class LotePayload
{
    public long      OutboundID         { get; set; }
    public int       EndpointID_Destino { get; set; }
    public string    Estado             { get; set; } = string.Empty;
    public int       Intentos           { get; set; }
    public int?      HTTP_StatusCode    { get; set; }
    public string?   RespuestaDestino   { get; set; }
    public string?   DetalleError       { get; set; }
    public DateTime? FechaEnvio         { get; set; }
    public string? MotivoBloqueo        { get; set; }
    public DateTime? FechaBloqueo       { get; set; }
    /// <summary>Vacío si la consulta se hizo con includePayload=false (modo Cliente).</summary>
    public string    PayloadJSON        { get; set; } = string.Empty;
}

/// <summary>
/// Fila de la cola de salida vista globalmente (pantalla /cola). Hereda la traza de entrega
/// de <see cref="LotePayload"/> y le suma el contexto necesario para operar: de qué lote y
/// interfaz viene, a qué destino fue, y cuándo se encoló.
/// </summary>
public class ColaPayload : LotePayload
{
    public long      LoteID           { get; set; }
    public int       InterfaceID      { get; set; }
    /// <summary>Nombre de la interfaz de origen; vacío si la interfaz fue borrada.</summary>
    public string    NombreInterface  { get; set; } = string.Empty;
    /// <summary>Nombre del endpoint destino; vacío si el endpoint fue borrado.</summary>
    public string    NombreDestino    { get; set; } = string.Empty;
    public string    SistemaOrigen    { get; set; } = string.Empty;
    public DateTime? FechaCreacion    { get; set; }
}

public class LogPagina
{
    public long    PaginacionID    { get; set; }
    public long    LoteID          { get; set; }
    public int     EndpointID      { get; set; }
    public int     NumeroPagina    { get; set; }
    public int?    TotalPaginas    { get; set; }
    public int?    TotalRegistros  { get; set; }
    public int     RegistrosPagina { get; set; } = 0;
    public int     RegistrosRecibidos   { get; set; } = 0;
    public int     RegistrosNuevos      { get; set; } = 0;
    public int     RegistrosModificados { get; set; } = 0;
    public int     RegistrosSinCambios  { get; set; } = 0;
    public string  Estado          { get; set; } = "EN_PROCESO";
    public int?    HTTP_StatusCode { get; set; }
    public string? DetalleError    { get; set; }
    public DateTime? FechaInicio   { get; set; }
    public DateTime? FechaFin      { get; set; }
    public int?    Duracion_Ms     { get; set; }
}

/// <summary>
/// Fila del ledger de reconciliación por entidad (Log_ReconciliacionDetalle). El Motor
/// clasifica cada entidad izquierda con la matriz C1..C7 y enruta según
/// Config_ReconciliacionAcciones; esta fila guarda el resultado con su motivo legible
/// para que el Monitor lo muestre drills-down del paso transform.
/// Codigo: C1/C2/C3/C4/C5/C6/C7 o FILTRO (entidad descartada por el Filtro del paso).
/// Accion: ENQUEUE / SKIP / NOTOUCH / CUARENTENA / OMITIDA / NO-TOCAR / DESCARTADO.
/// </summary>
public class ReconciliacionDetalle
{
    public long   DetalleID          { get; set; }
    public long   LoteID             { get; set; }
    public int    InterfaceID        { get; set; }
    public int    ReconciliacionID   { get; set; }
    /// <summary>Clave de negocio cruda del lado izquierdo (p. ej. nationalId sin normalizar).</summary>
    public string? ClaveNegocio      { get; set; }
    /// <summary>Clave ya normalizada según Normalizacion_Izquierda/Derecha.</summary>
    public string? ClaveNormalizada  { get; set; }
    public string  Codigo            { get; set; } = string.Empty;
    public string  Accion             { get; set; } = string.Empty;
    public int?    EndpointID_Destino { get; set; }
    /// <summary>Motivo legible (p. ej. "difiere en: dateOfBirth", "existe, sin cambios").</summary>
    public string? Motivo             { get; set; }
    public DateTime FechaCreacion     { get; set; } = DateTime.UtcNow;
}

/// <summary>Resultado observado al despachar, independiente del estado actual de la cola.</summary>
public class OutboundDespacho
{
    public long DespachoID { get; set; }
    public long LoteID_Ejecucion { get; set; }
    public long? StepID { get; set; }
    public long OutboundID { get; set; }
    public long LoteID_Origen { get; set; }
    public int EndpointID_Destino { get; set; }
    public DateTime? FechaInicio { get; set; }
    public DateTime? FechaFin { get; set; }
    public string Resultado { get; set; } = "INICIADO";
    public int? HTTP_StatusCode { get; set; }
    public string? Detalle { get; set; }
    public bool Reconstruido { get; set; }
    public bool EsHeredado => LoteID_Origen != LoteID_Ejecucion;
    public bool EsIncidencia => Resultado is "FALLO" or "APLAZADO" or "INICIADO";
}

public class OutboundPayload
{
    public long   OutboundID        { get; set; }
    public long   LoteID            { get; set; }
    public int    InterfaceID       { get; set; }
    public int    EndpointID_Destino { get; set; }
    public string PayloadJSON       { get; set; } = string.Empty;
    public string Estado            { get; set; } = "PENDIENTE";
    public int    Intentos          { get; set; } = 0;
    /// <summary>Variables de ruta por payload (JSON {"clave":"valor"}) que el dispatcher
    /// interpola como {clave} en la URL de destino. Null = ruta estática (retrocompatible).</summary>
    public string? PathVariables    { get; set; }
}

/// <summary>Fila de Config_TransformMappings: un campo del JSON de salida del transform.</summary>
public class TransformMapping
{
    public int    TransformMappingID   { get; set; }
    public int    InterfaceID          { get; set; }
    public string CampoDestino         { get; set; } = string.Empty;
    public int    EndpointIDOrigen     { get; set; }
    public string NombreCampoOrigen    { get; set; } = string.Empty;
    public bool   EsClaveConsolidacion { get; set; }
    public bool   EsObligatorio        { get; set; }
    public bool ExigirEquivalencia { get; set; }
    public string TratamientoVacio { get; set; } = "LEGACY";

    public void ValidarPoliticas()
    {
        if (TratamientoVacio is not ("LEGACY" or "OMITIR" or "NULL" or "BLOQUEAR"))
            throw new InvalidOperationException($"Mapping '{CampoDestino}': tratamiento de vacío inválido.");
        if (ExigirEquivalencia)
        {
            var partes = (Transformacion?.Trim() ?? "").Split(':');
            if (partes.Length != 3 || !partes[0].Equals("xlate", StringComparison.OrdinalIgnoreCase)
                || partes.Skip(1).Any(string.IsNullOrWhiteSpace))
                throw new InvalidOperationException($"Mapping '{CampoDestino}': exigir equivalencia requiere xlate:dominio:campo.");
        }
    }

    public string? RutaDestino         { get; set; }
    public int    Orden                { get; set; }
    /// <summary>Valor literal del campo de salida. Si viene no-nulo, la fila es una constante
    /// (no lee de un campo de origen). P.ej. idType="5", active="true".</summary>
    public string? ValorConstante      { get; set; }
    /// <summary>Token de transformación del valor origen:
    /// 'sfdate_mdyyyy_iso' | 'trim' | 'upper' | 'digits' | 'digits_dash' | null.</summary>
    public string? Transformacion      { get; set; }
    /// <summary>Reconciliación a la que pertenece este mapeo (payload de esa entidad).
    /// Null = compartido por toda la interfaz (retrocompatible con interfaces de una
    /// sola reconciliación). Permite que una interface con varias reconciliaciones defina
    /// un cuerpo de salida distinto por entidad.</summary>
    public int?    ReconciliacionID    { get; set; }
    /// <summary>Endpoint de destino al que pertenece este mapeo. Null = aplica a cualquier
    /// destino (retrocompatible). Permite que la ALTA (p. ej. basic-employees, que usa
    /// documents[].number/idType) y la MODIFICACIÓN (employee-mediator, que usa
    /// documents[].documentIdentifier/idDocumentType) del mismo dominio compartan
    /// reconciliación pero emitan cuerpos distintos según el EndpointID_Destino de la acción.</summary>
    public int?    EndpointID_Destino   { get; set; }
}

/// <summary>
/// Cabecera de una reconciliación (Config_Reconciliaciones): define cómo correlacionar
/// un conjunto IZQUIERDA (origen candidato) contra un conjunto DERECHA (estado actual
/// del destino) mediante un EntityKey normalizado y tenant-scoped.
/// </summary>
public class ReconciliacionConfig
{
    public int    ReconciliacionID          { get; set; }
    public int    InterfaceID               { get; set; }
    public string Nombre                    { get; set; } = string.Empty;
    public int    EndpointID_Derecha        { get; set; }
    /// <summary>CSV de EndpointID que alimentan el conjunto IZQUIERDA de ESTA reconciliación
    /// (p. ej. '8,10,4'). Null/vacío = toda fila que no sea el endpoint derecho
    /// (comportamiento histórico, retrocompatible). Necesario cuando una interface alberga
    /// varias reconciliaciones y cada entidad tiene sus propios endpoints de origen.</summary>
    public string? EndpointsIzquierda        { get; set; }
    public string CampoClave_Izquierda      { get; set; } = string.Empty;
    public string? Normalizacion_Izquierda  { get; set; }
    public string? CampoPreferencia_Izquierda { get; set; }
    public string? ValorPreferencia_Izquierda  { get; set; }
    public string CampoClave_Derecha        { get; set; } = string.Empty;
    public string? Normalizacion_Derecha    { get; set; }
    public string PoliticaNullClave         { get; set; } = "CUARENTENA";
    public bool   EsActivo                  { get; set; } = true;

    /// <summary>Endpoints IZQUIERDA declarados en <see cref="EndpointsIzquierda"/> como
    /// conjunto. Vacío = sin acotar (el transform usa 'todo menos la derecha').</summary>
    public HashSet<int> IzquierdaEndpoints()
    {
        var set = new HashSet<int>();
        if (string.IsNullOrWhiteSpace(EndpointsIzquierda)) return set;
        foreach (var parte in EndpointsIzquierda.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (int.TryParse(parte, out var id)) set.Add(id);
        return set;
    }

    /// <summary>Campo(s) que forman el EntityKey IZQUIERDA. Separados por ';' para claves
    /// compuestas (ej. 'firstName;lastName'). Uno solo = comportamiento histórico.</summary>
    public List<string> CamposClaveIzquierda() =>
        (CampoClave_Izquierda ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

    /// <summary>Análogo a <see cref="CamposClaveIzquierda"/> para el snapshot DERECHO.</summary>
    public List<string> CamposClaveDerecha() =>
        (CampoClave_Derecha ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
}

/// <summary>Acción de la matriz (Config_ReconciliacionAcciones) para un código de clasificación.</summary>
public class ReconciliacionAccion
{
    public int    AccionID          { get; set; }
    public int    ReconciliacionID  { get; set; }
    public string Codigo            { get; set; } = string.Empty;   // 'C1'..'C7'
    public string Accion            { get; set; } = string.Empty;   // 'ENQUEUE'|'SKIP'|'CUARENTENA'|'NOTOUCH'
    public int?   EndpointID_Destino { get; set; }
    public bool   EsActivo          { get; set; } = true;
}

/// <summary>Par de campos a comparar para distinguir C2 (sin cambio) de C3 (modificado).</summary>
public class ReconciliacionCampo
{
    public int    CampoID          { get; set; }
    public int    ReconciliacionID { get; set; }
    public string CampoIzquierda   { get; set; } = string.Empty;
    public string CampoDerecha     { get; set; } = string.Empty;
    public string? Normalizacion   { get; set; }
    public bool   EsActivo         { get; set; } = true;
}

/// <summary>
/// Una fila de staging resuelta: a qué endpoint/tenant pertenece y los valores
/// de sus campos por NombreCampoDestino. Usado para consolidar en el transform.
/// </summary>
public class StagingRow
{
    public long   StagingID   { get; set; }
    public int    EndpointID  { get; set; }
    public string? TenantId   { get; set; }
    public string? TipoNovedad { get; set; }
    /// <summary>NombreCampoDestino -> valor.</summary>
    public Dictionary<string, string?> Campos { get; set; } = new();
}

/// <summary>
/// Fila del catálogo persistente (<c>Staging_Catalogo</c>) para la UI: versión única por
/// (endpoint, tenant, clave de negocio), con provenance AUTO/MANUAL, vigencia y auditoría.
/// Los valores de las columnas <c>Value0xx</c> se traducen a <see cref="Campos"/> (nombre de campo → valor)
/// vía <c>Config_FieldMappings</c>, igual que <see cref="StagingRow"/>.
/// </summary>
public class CatalogoFila
{
    public int      CatalogoID    { get; set; }
    public int      EndpointID    { get; set; }
    public string   TenantId      { get; set; } = string.Empty;
    public string   ClaveNegocio  { get; set; } = string.Empty;
    public string   Origen        { get; set; } = "AUTO";
    public bool     EsVigente     { get; set; } = true;
    public int?     UltimoLoteID  { get; set; }
    public DateTime? FechaPrimera { get; set; }
    public DateTime? FechaUltima  { get; set; }
    public string?  ModificadoPor { get; set; }
    /// <summary>NombreCampoDestino -> valor.</summary>
    public Dictionary<string, string?> Campos { get; set; } = new();
}

/// <summary>
/// Previsualización de la purga histórica: qué se eliminaría con una retención de
/// <see cref="Dias"/> días, sin modificar la base. Los conteos corresponden a los lotes
/// vencidos (FechaInicio &lt;= <see cref="FechaCorte"/>) y a sus hijos en cascada.
/// </summary>
public class PurgaPreview
{
    /// <summary>Días de retención solicitados (lotes más antiguos que esto se eliminan).</summary>
    public int    Dias                 { get; set; }
    /// <summary>Fecha de corte calculada (datetime('now','-N days')); lotes con FechaInicio &lt;= esta se purgan.</summary>
    public string FechaCorte           { get; set; } = string.Empty;
    /// <summary>Cantidad de lotes (Log_ExecutionBatches) que se eliminarían.</summary>
    public int    LotesAEliminar       { get; set; }
    /// <summary>Filas de Staging_GenericData de los lotes vencidos.</summary>
    public long   StagingGenericData   { get; set; }
    /// <summary>Filas de Log_ExecutionSteps de los lotes vencidos.</summary>
    public long   LogExecutionSteps    { get; set; }
    /// <summary>Filas de Log_PaginacionInbound de los lotes vencidos.</summary>
    public long   LogPaginacionInbound { get; set; }
    /// <summary>Filas de Log_ReconciliacionDetalle (ledger por entidad) de los lotes vencidos.</summary>
    public long   LogReconciliacionDetalle { get; set; }
    public long   LogOutboundDespachos { get; set; }
    /// <summary>Filas de Outbound_PayloadQueue (solo Estado='ENVIADO') de los lotes vencidos.</summary>
    public long   OutboundEnviado      { get; set; }
    /// <summary>True si no hay lotes vencidos que eliminar.</summary>
    public bool   SinDatos => LotesAEliminar == 0;
}

/// <summary>
/// Resultado de ejecutar la purga histórica: qué se eliminó por tabla, la fecha de corte y
/// el tamaño del archivo .db tras el VACUUM.
/// </summary>
public class PurgaResultado
{
    /// <summary>True si la purga se ejecutó (false si fue rechazada por el guard de días).</summary>
    public bool   Ejecutada            { get; set; }
    /// <summary>Mensaje descriptivo del resultado (éxito, advertencia de VACUUM o rechazo).</summary>
    public string Mensaje              { get; set; } = string.Empty;
    /// <summary>Días de retención aplicados.</summary>
    public int    Dias                 { get; set; }
    /// <summary>Fecha de corte calculada; lotes con FechaInicio &lt;= esta se purgaron.</summary>
    public string FechaCorte           { get; set; } = string.Empty;
    /// <summary>Lotes (Log_ExecutionBatches) eliminados.</summary>
    public int    LotesEliminados      { get; set; }
    /// <summary>Filas de Staging_GenericData eliminadas.</summary>
    public long   StagingGenericData   { get; set; }
    /// <summary>Filas de Log_ExecutionSteps eliminadas.</summary>
    public long   LogExecutionSteps    { get; set; }
    /// <summary>Filas de Log_PaginacionInbound eliminadas.</summary>
    public long   LogPaginacionInbound { get; set; }
    /// <summary>Filas de Log_ReconciliacionDetalle (ledger por entidad) eliminadas.</summary>
    public long   LogReconciliacionDetalle { get; set; }
    public long   LogOutboundDespachos { get; set; }
    /// <summary>Filas de Outbound_PayloadQueue (Estado='ENVIADO') eliminadas.</summary>
    public long   OutboundEnviado      { get; set; }
    /// <summary>Tamaño del archivo .db tras el VACUUM (PRAGMA page_count * page_size); 0 si el VACUUM falló.</summary>
    public long   TamanoDbBytes        { get; set; }
}
