using System.Text;
using Dapper;
using Microsoft.Data.Sqlite;
using IntegraRH.Core.Exceptions;
using IntegraRH.Core.Models;

namespace IntegraRH.Data.Repositories;

public partial class SqliteRepository
{
    /// <summary>
    /// Esquema del módulo de incidencias (diseño sección 4). Cada sentencia es idempotente
    /// (CREATE ... IF NOT EXISTS, INSERT OR IGNORE), así que se puede aplicar en cada arranque.
    /// </summary>
    private static readonly string[] IncidenciasSentencias = new[]
    {
        """
        CREATE TABLE IF NOT EXISTS Config_IncidenciaMotivos (
            Codigo              TEXT    NOT NULL PRIMARY KEY,
            Descripcion         TEXT    NOT NULL,
            PermiteEquivalencia INTEGER NOT NULL DEFAULT 0,
            EsActivo            INTEGER NOT NULL DEFAULT 1
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS Config_IncidenciaTiposResolucion (
            Codigo           TEXT    NOT NULL PRIMARY KEY,
            Descripcion      TEXT    NOT NULL,
            EstadoResultante TEXT    NOT NULL CHECK (EstadoResultante IN ('ABIERTA','RESUELTA','DESCARTADA')),
            EsManual         INTEGER NOT NULL DEFAULT 0,
            RequiereNota     INTEGER NOT NULL DEFAULT 0,
            DisparaReproceso INTEGER NOT NULL DEFAULT 0,
            EsActivo         INTEGER NOT NULL DEFAULT 1
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS Config_IncidenciaMotivoTiposResolucion (
            MotivoCodigo TEXT    NOT NULL REFERENCES Config_IncidenciaMotivos(Codigo),
            TipoCodigo   TEXT    NOT NULL REFERENCES Config_IncidenciaTiposResolucion(Codigo),
            EsActivo     INTEGER NOT NULL DEFAULT 1,
            PRIMARY KEY (MotivoCodigo, TipoCodigo)
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS Config_IncidenciaInterfaces (
            InterfaceID             INTEGER NOT NULL PRIMARY KEY REFERENCES Config_Interfaces(InterfaceID),
            ParametroLegajo         TEXT    NULL,
            CampoLegajo             TEXT    NULL,
            ReprocesoHabilitado     INTEGER NOT NULL DEFAULT 0,
            ReprocesoRealHabilitado INTEGER NOT NULL DEFAULT 0
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS Log_Incidencias (
            IncidenciaID          INTEGER PRIMARY KEY AUTOINCREMENT,
            ClaveIdempotencia     TEXT    NOT NULL,
            InterfaceID           INTEGER NOT NULL REFERENCES Config_Interfaces(InterfaceID),
            TenantId              TEXT    NOT NULL DEFAULT '',
            Legajo                TEXT    NOT NULL DEFAULT '',
            Dominio               TEXT    NOT NULL,
            DominioID             INTEGER NULL,
            CampoDestino          TEXT    NULL,
            CampoLogico           TEXT    NULL,
            ValorCrudo            TEXT    NOT NULL DEFAULT '',
            MotivoCodigo          TEXT    NOT NULL REFERENCES Config_IncidenciaMotivos(Codigo),
            Detalle               TEXT    NULL,
            Origen                TEXT    NOT NULL CHECK (Origen IN ('INBOUND','TRANSFORM','OUTBOUND')),
            LoteID_Origen         INTEGER NOT NULL,
            LoteID_Ultimo         INTEGER NOT NULL,
            PasoOrden             INTEGER NOT NULL,
            PasoNombre            TEXT    NOT NULL,
            ModoEjecucion         TEXT    NOT NULL CHECK (ModoEjecucion IN ('SIMULACIÓN','REAL')),
            ReconciliacionID      INTEGER NULL,
            EndpointID_Destino    INTEGER NULL,
            CausaDetalle          TEXT    NULL,
            CausaPasoOrden        INTEGER NULL,
            Estado                TEXT    NOT NULL DEFAULT 'ABIERTA' CHECK (Estado IN ('ABIERTA','RESUELTA','DESCARTADA')),
            TipoResolucion        TEXT    NULL REFERENCES Config_IncidenciaTiposResolucion(Codigo),
            NotaResolucion        TEXT    NULL,
            ResueltoPor           TEXT    NULL,
            Ocurrencias           INTEGER NOT NULL DEFAULT 1,
            ReprocesoPendiente    INTEGER NOT NULL DEFAULT 0,
            FechaCreacion         TEXT    NOT NULL DEFAULT (datetime('now')),
            FechaUltimaOcurrencia TEXT    NOT NULL DEFAULT (datetime('now')),
            FechaResolucion       TEXT    NULL
        );
        """,
        "CREATE UNIQUE INDEX IF NOT EXISTS UX_Incidencias_Abierta ON Log_Incidencias(ClaveIdempotencia) WHERE Estado='ABIERTA';",
        "CREATE INDEX IF NOT EXISTS IX_Incidencias_Listado ON Log_Incidencias(InterfaceID, MotivoCodigo, Estado);",
        "CREATE INDEX IF NOT EXISTS IX_Incidencias_Legajo ON Log_Incidencias(InterfaceID, Legajo, ModoEjecucion);",
        """
        CREATE TABLE IF NOT EXISTS Log_IncidenciaEventos (
            EventoID     INTEGER PRIMARY KEY AUTOINCREMENT,
            IncidenciaID INTEGER NOT NULL REFERENCES Log_Incidencias(IncidenciaID),
            Evento       TEXT    NOT NULL CHECK (Evento IN ('REGISTRADA','REOCURRENCIA','EQUIVALENCIA_CREADA',
                             'REPROCESO_SOLICITADO','REPROCESO_SIGUE_ABIERTA','REPROCESO_CERRADA',
                             'REPROCESO_CANCELADO','RESUELTA','DESCARTADA')),
            LoteID       INTEGER NULL,
            Detalle      TEXT    NULL,
            Usuario      TEXT    NULL,
            Fecha        TEXT    NOT NULL DEFAULT (datetime('now'))
        );
        """,
        // Seeds: motivos (diseño 3.2). PermiteEquivalencia=1 sólo para SIN_EQUIVALENCIA.
        "INSERT OR IGNORE INTO Config_IncidenciaMotivos (Codigo, Descripcion, PermiteEquivalencia) VALUES ('COLECCION_VACIA', 'La colección de origen no tiene valores para la consulta', 0);",
        "INSERT OR IGNORE INTO Config_IncidenciaMotivos (Codigo, Descripcion, PermiteEquivalencia) VALUES ('SIN_EQUIVALENCIA', 'Valor sin equivalencia activa', 1);",
        "INSERT OR IGNORE INTO Config_IncidenciaMotivos (Codigo, Descripcion, PermiteEquivalencia) VALUES ('PICKLIST_SIN_VALOR', 'Picklist sin valor en el origen', 0);",
        "INSERT OR IGNORE INTO Config_IncidenciaMotivos (Codigo, Descripcion, PermiteEquivalencia) VALUES ('SIN_DATO_ORIGEN', 'Sin dato de origen', 0);",
        "INSERT OR IGNORE INTO Config_IncidenciaMotivos (Codigo, Descripcion, PermiteEquivalencia) VALUES ('VALOR_ORIGEN_VACIO', 'Valor de origen vacío', 0);",
        "INSERT OR IGNORE INTO Config_IncidenciaMotivos (Codigo, Descripcion, PermiteEquivalencia) VALUES ('OBLIGATORIO_VACIO', 'Campo obligatorio vacío', 0);",
        "INSERT OR IGNORE INTO Config_IncidenciaMotivos (Codigo, Descripcion, PermiteEquivalencia) VALUES ('FECHA_VACIA', 'Fecha vacía', 0);",
        "INSERT OR IGNORE INTO Config_IncidenciaMotivos (Codigo, Descripcion, PermiteEquivalencia) VALUES ('VALOR_INVALIDO', 'Valor no válido para el destino', 0);",
        "INSERT OR IGNORE INTO Config_IncidenciaMotivos (Codigo, Descripcion, PermiteEquivalencia) VALUES ('DATO_PENDIENTE', 'Dato pendiente de una variable o de otra interfaz', 0);",
        "INSERT OR IGNORE INTO Config_IncidenciaMotivos (Codigo, Descripcion, PermiteEquivalencia) VALUES ('VARIABLE_AMBIGUA', 'Variable con más de un valor posible', 0);",
        "INSERT OR IGNORE INTO Config_IncidenciaMotivos (Codigo, Descripcion, PermiteEquivalencia) VALUES ('CUARENTENA', 'Entidad en cuarentena', 0);",
        "INSERT OR IGNORE INTO Config_IncidenciaMotivos (Codigo, Descripcion, PermiteEquivalencia) VALUES ('RECONCILIACION_AMBIGUA', 'Reconciliación ambigua', 0);",
        "INSERT OR IGNORE INTO Config_IncidenciaMotivos (Codigo, Descripcion, PermiteEquivalencia) VALUES ('BLOQUEO_CLASIFICACION', 'Clasificación con bloqueo', 0);",
        "INSERT OR IGNORE INTO Config_IncidenciaMotivos (Codigo, Descripcion, PermiteEquivalencia) VALUES ('SIN_ACCION_CONFIGURADA', 'Sin acción configurada para la clase', 0);",
        "INSERT OR IGNORE INTO Config_IncidenciaMotivos (Codigo, Descripcion, PermiteEquivalencia) VALUES ('DESTINO_RECHAZADO', 'El destino rechazó el envío', 0);",
        // Seeds: tipos de resolución (diseño 3.4).
        "INSERT OR IGNORE INTO Config_IncidenciaTiposResolucion (Codigo, Descripcion, EstadoResultante, EsManual, RequiereNota, DisparaReproceso) VALUES ('REPROCESADA', 'Cierre automático por reproceso del legajo', 'RESUELTA', 0, 0, 0);",
        "INSERT OR IGNORE INTO Config_IncidenciaTiposResolucion (Codigo, Descripcion, EstadoResultante, EsManual, RequiereNota, DisparaReproceso) VALUES ('RESUELTA_MANUAL', 'Corregido fuera del sistema', 'RESUELTA', 1, 0, 1);",
        "INSERT OR IGNORE INTO Config_IncidenciaTiposResolucion (Codigo, Descripcion, EstadoResultante, EsManual, RequiereNota, DisparaReproceso) VALUES ('DESCARTADA_MANUAL', 'Descartada con motivo', 'DESCARTADA', 1, 1, 0);",
        // Seeds: matriz motivo -> tipo manual (diseño 3.4). Crear equivalencia no es un tipo; sale de PermiteEquivalencia.
        "INSERT OR IGNORE INTO Config_IncidenciaMotivoTiposResolucion (MotivoCodigo, TipoCodigo) SELECT Codigo, 'RESUELTA_MANUAL' FROM Config_IncidenciaMotivos;",
        "INSERT OR IGNORE INTO Config_IncidenciaMotivoTiposResolucion (MotivoCodigo, TipoCodigo) SELECT Codigo, 'DESCARTADA_MANUAL' FROM Config_IncidenciaMotivos;",
    };

    /// <summary>Crea las tablas, índices y seeds del módulo de incidencias. Idempotente.</summary>
    private static async Task MigrarIncidenciasAsync(SqliteConnection conn, CancellationToken ct)
    {
        using var tx = conn.BeginTransaction();
        foreach (var sql in IncidenciasSentencias)
            await conn.ExecuteAsync(new CommandDefinition(sql, transaction: tx, cancellationToken: ct));
        tx.Commit();
    }

    // =========================================================================
    // INCIDENCIAS: registro idempotente y consultas (diseño 3.3 y 6)
    // =========================================================================

    /// <summary>Máximo de filas del listado de incidencias (diseño 3.10).</summary>
    public const int LimiteListadoIncidencias = 500;

    /// <summary>Código de error primario de SQLite para violación de restricción (UNIQUE, CHECK, FK).</summary>
    private const int SqliteConstraint = 19;

    private sealed class IdLoteFila
    {
        public long IncidenciaID { get; set; }
        public long LoteID_Ultimo { get; set; }
    }

    public async Task<(long IncidenciaID, bool Creada)> RegistrarIncidenciaAsync(IncidenciaRegistro registro, CancellationToken ct = default)
    {
        try
        {
            return await RegistrarIncidenciaTransaccionAsync(registro, ct);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == SqliteConstraint)
        {
            // Otro escritor insertó la misma clave ABIERTA entre el SELECT y el INSERT: el índice
            // parcial UX_Incidencias_Abierta lo rechazó. Un reintento encuentra la fila y cae en reocurrencia.
            return await RegistrarIncidenciaTransaccionAsync(registro, ct);
        }
    }

    private async Task<(long IncidenciaID, bool Creada)> RegistrarIncidenciaTransaccionAsync(IncidenciaRegistro registro, CancellationToken ct)
    {
        var r = registro with
        {
            TenantId = registro.TenantId?.Trim() ?? string.Empty,
            Legajo = registro.Legajo?.Trim() ?? string.Empty,
            CampoDestino = registro.CampoDestino ?? string.Empty,
            ValorCrudo = registro.ValorCrudo ?? string.Empty
        };

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        using var tx = conn.BeginTransaction();

        var motivoActivo = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM Config_IncidenciaMotivos WHERE Codigo = @MotivoCodigo AND EsActivo = 1",
            new { r.MotivoCodigo }, tx, cancellationToken: ct));
        if (motivoActivo == 0)
            throw new IncidenciaConfiguracionException(
                $"Motivo de incidencia inexistente o inactivo: {r.MotivoCodigo}.");

        var existente = await conn.QueryFirstOrDefaultAsync<IdLoteFila>(new CommandDefinition(
            "SELECT IncidenciaID, LoteID_Ultimo FROM Log_Incidencias WHERE ClaveIdempotencia = @ClaveIdempotencia AND Estado = 'ABIERTA'",
            new { r.ClaveIdempotencia }, tx, cancellationToken: ct));

        if (existente is not null)
        {
            if (existente.LoteID_Ultimo != r.LoteID)
            {
                await conn.ExecuteAsync(new CommandDefinition(
                    @"UPDATE Log_Incidencias
                         SET Ocurrencias = Ocurrencias + 1,
                             LoteID_Ultimo = @LoteID,
                             FechaUltimaOcurrencia = datetime('now')
                       WHERE IncidenciaID = @IncidenciaID",
                    new { r.LoteID, IncidenciaID = existente.IncidenciaID }, tx, cancellationToken: ct));
                await InsertarEventoIncidenciaAsync(conn, tx, existente.IncidenciaID, "REOCURRENCIA", r.LoteID, null, null, ct);
            }
            tx.Commit();
            return (existente.IncidenciaID, false);
        }

        await conn.ExecuteAsync(new CommandDefinition(
            @"INSERT INTO Log_Incidencias (
                  ClaveIdempotencia, InterfaceID, TenantId, Legajo, Dominio, DominioID, CampoDestino, CampoLogico,
                  ValorCrudo, MotivoCodigo, Detalle, Origen, LoteID_Origen, LoteID_Ultimo, PasoOrden, PasoNombre,
                  ModoEjecucion, ReconciliacionID, EndpointID_Destino, CausaDetalle, CausaPasoOrden)
              VALUES (
                  @ClaveIdempotencia, @InterfaceID, @TenantId, @Legajo, @Dominio, @DominioID, @CampoDestino, @CampoLogico,
                  @ValorCrudo, @MotivoCodigo, @Detalle, @Origen, @LoteID, @LoteID, @PasoOrden, @PasoNombre,
                  @ModoEjecucion, @ReconciliacionID, @EndpointID_Destino, @CausaDetalle, @CausaPasoOrden)",
            r, tx, cancellationToken: ct));

        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            "SELECT last_insert_rowid()", transaction: tx, cancellationToken: ct));

        await InsertarEventoIncidenciaAsync(conn, tx, id, "REGISTRADA", r.LoteID, null, null, ct);
        tx.Commit();
        return (id, true);
    }

    private static Task InsertarEventoIncidenciaAsync(
        SqliteConnection conn, SqliteTransaction? tx, long incidenciaID, string evento,
        long? loteID, string? detalle, string? usuario, CancellationToken ct) =>
        conn.ExecuteAsync(new CommandDefinition(
            @"INSERT INTO Log_IncidenciaEventos (IncidenciaID, Evento, LoteID, Detalle, Usuario)
              VALUES (@IncidenciaID, @Evento, @LoteID, @Detalle, @Usuario)",
            new { IncidenciaID = incidenciaID, Evento = evento, LoteID = loteID, Detalle = detalle, Usuario = usuario },
            tx, cancellationToken: ct));

    public async Task<IReadOnlyList<IncidenciaMotivo>> GetIncidenciaMotivosAsync(CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        var filas = await conn.QueryAsync<IncidenciaMotivo>(new CommandDefinition(
            "SELECT Codigo, Descripcion, PermiteEquivalencia, EsActivo FROM Config_IncidenciaMotivos ORDER BY Codigo",
            cancellationToken: ct));
        return filas.ToList();
    }

    public async Task<IReadOnlyList<IncidenciaTipoResolucion>> GetIncidenciaTiposResolucionAsync(CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        var filas = await conn.QueryAsync<IncidenciaTipoResolucion>(new CommandDefinition(
            @"SELECT Codigo, Descripcion, EstadoResultante, EsManual, RequiereNota, DisparaReproceso, EsActivo
                FROM Config_IncidenciaTiposResolucion ORDER BY Codigo",
            cancellationToken: ct));
        return filas.ToList();
    }

    public async Task<IReadOnlyList<string>> GetAccionesPermitidasAsync(string motivoCodigo, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        var filas = await conn.QueryAsync<string>(new CommandDefinition(
            @"SELECT m.TipoCodigo
                FROM Config_IncidenciaMotivoTiposResolucion m
                JOIN Config_IncidenciaTiposResolucion t ON t.Codigo = m.TipoCodigo
               WHERE m.MotivoCodigo = @MotivoCodigo AND m.EsActivo = 1 AND t.EsActivo = 1
               ORDER BY m.TipoCodigo",
            new { MotivoCodigo = motivoCodigo }, cancellationToken: ct));
        return filas.ToList();
    }

    public async Task<IncidenciaInterfaceConfig?> GetIncidenciaInterfaceConfigAsync(int interfaceID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        return await conn.QueryFirstOrDefaultAsync<IncidenciaInterfaceConfig>(new CommandDefinition(
            @"SELECT InterfaceID, ParametroLegajo, CampoLegajo, ReprocesoHabilitado, ReprocesoRealHabilitado
                FROM Config_IncidenciaInterfaces WHERE InterfaceID = @InterfaceID",
            new { InterfaceID = interfaceID }, cancellationToken: ct));
    }

    public async Task<IReadOnlyList<Incidencia>> GetIncidenciasAsync(IncidenciaFiltro filtro, CancellationToken ct = default)
    {
        var sql = new StringBuilder("SELECT * FROM Log_Incidencias WHERE 1 = 1");
        var parametros = new DynamicParameters();

        if (filtro.InterfaceID is int interfaceID)
        {
            sql.Append(" AND InterfaceID = @InterfaceID");
            parametros.Add("InterfaceID", interfaceID);
        }
        if (!string.IsNullOrEmpty(filtro.TenantId))
        {
            sql.Append(" AND TenantId = @TenantId");
            parametros.Add("TenantId", filtro.TenantId);
        }
        if (!string.IsNullOrEmpty(filtro.MotivoCodigo))
        {
            sql.Append(" AND MotivoCodigo = @MotivoCodigo");
            parametros.Add("MotivoCodigo", filtro.MotivoCodigo);
        }
        if (!string.IsNullOrEmpty(filtro.Estado))
        {
            sql.Append(" AND Estado = @Estado");
            parametros.Add("Estado", filtro.Estado);
        }
        if (!string.IsNullOrEmpty(filtro.ModoEjecucion))
        {
            sql.Append(" AND ModoEjecucion = @ModoEjecucion");
            parametros.Add("ModoEjecucion", filtro.ModoEjecucion);
        }
        if (!string.IsNullOrEmpty(filtro.Legajo))
        {
            sql.Append(" AND Legajo LIKE @Legajo");
            parametros.Add("Legajo", "%" + filtro.Legajo + "%");
        }

        sql.Append(" ORDER BY MotivoCodigo, InterfaceID, FechaUltimaOcurrencia DESC, IncidenciaID DESC LIMIT @Limite");
        parametros.Add("Limite", LimiteListadoIncidencias);

        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        var filas = await conn.QueryAsync<Incidencia>(new CommandDefinition(sql.ToString(), parametros, cancellationToken: ct));
        return filas.ToList();
    }

    public async Task<Incidencia?> GetIncidenciaAsync(long incidenciaID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        return await conn.QueryFirstOrDefaultAsync<Incidencia>(new CommandDefinition(
            "SELECT * FROM Log_Incidencias WHERE IncidenciaID = @IncidenciaID",
            new { IncidenciaID = incidenciaID }, cancellationToken: ct));
    }

    public async Task<IReadOnlyList<Incidencia>> GetIncidenciasLegajoAsync(string tenantId, string legajo, string modoEjecucion, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        var filas = await conn.QueryAsync<Incidencia>(new CommandDefinition(
            @"SELECT * FROM Log_Incidencias
               WHERE TenantId = @TenantId AND Legajo = @Legajo AND ModoEjecucion = @ModoEjecucion
               ORDER BY InterfaceID, MotivoCodigo, IncidenciaID",
            new { TenantId = tenantId, Legajo = legajo, ModoEjecucion = modoEjecucion }, cancellationToken: ct));
        return filas.ToList();
    }

    public async Task<IReadOnlyList<IncidenciaEvento>> GetIncidenciaEventosAsync(long incidenciaID, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        var filas = await conn.QueryAsync<IncidenciaEvento>(new CommandDefinition(
            @"SELECT EventoID, IncidenciaID, Evento, LoteID, Detalle, Usuario, Fecha
                FROM Log_IncidenciaEventos WHERE IncidenciaID = @IncidenciaID ORDER BY EventoID",
            new { IncidenciaID = incidenciaID }, cancellationToken: ct));
        return filas.ToList();
    }

    public async Task RegistrarEventoIncidenciaAsync(long incidenciaID, string evento, string? detalle, string? usuario, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await InsertarEventoIncidenciaAsync(conn, null, incidenciaID, evento, null, detalle, usuario, ct);
    }

    public async Task<ResultadoAccion> ResolverIncidenciaAsync(long incidenciaID, string tipoResolucion, string? nota, string? usuario, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        using var tx = conn.BeginTransaction();

        var inc = await conn.QueryFirstOrDefaultAsync<Incidencia>(new CommandDefinition(
            "SELECT * FROM Log_Incidencias WHERE IncidenciaID = @IncidenciaID",
            new { IncidenciaID = incidenciaID }, tx, cancellationToken: ct));
        if (inc is null)
            return new ResultadoAccion(false, "La incidencia no existe.");
        if (inc.Estado != "ABIERTA")
            return new ResultadoAccion(false, "La incidencia ya no está abierta.");

        // El tipo debe estar en la matriz del motivo de esta fila, activo en ambas tablas.
        var tipo = await conn.QueryFirstOrDefaultAsync<IncidenciaTipoResolucion>(new CommandDefinition(
            @"SELECT t.Codigo, t.Descripcion, t.EstadoResultante, t.EsManual, t.RequiereNota, t.DisparaReproceso, t.EsActivo
                FROM Config_IncidenciaTiposResolucion t
                JOIN Config_IncidenciaMotivoTiposResolucion m ON m.TipoCodigo = t.Codigo
               WHERE m.MotivoCodigo = @MotivoCodigo AND t.Codigo = @Tipo AND m.EsActivo = 1 AND t.EsActivo = 1",
            new { MotivoCodigo = inc.MotivoCodigo, Tipo = tipoResolucion }, tx, cancellationToken: ct));
        if (tipo is null)
            throw new IncidenciaConfiguracionException(
                $"El tipo de resolución {tipoResolucion} no está permitido para el motivo {inc.MotivoCodigo}.");
        if (tipo.EstadoResultante != "RESUELTA" && tipo.EstadoResultante != "DESCARTADA")
            throw new IncidenciaConfiguracionException(
                $"El tipo de resolución {tipoResolucion} define un estado no resoluble: {tipo.EstadoResultante}.");

        if (tipo.RequiereNota && string.IsNullOrWhiteSpace(nota))
            return new ResultadoAccion(false, "Esta resolución requiere una nota.");

        var filas = await conn.ExecuteAsync(new CommandDefinition(
            @"UPDATE Log_Incidencias
                 SET Estado = @Estado, TipoResolucion = @Tipo, NotaResolucion = @Nota,
                     ResueltoPor = @Usuario, FechaResolucion = datetime('now')
               WHERE IncidenciaID = @IncidenciaID AND Estado = 'ABIERTA'",
            new
            {
                Estado = tipo.EstadoResultante,
                Tipo = tipo.Codigo,
                Nota = nota,
                Usuario = usuario,
                IncidenciaID = incidenciaID
            }, tx, cancellationToken: ct));
        if (filas != 1)
            return new ResultadoAccion(false, "La incidencia ya no está abierta.");

        await InsertarEventoIncidenciaAsync(conn, tx, incidenciaID, tipo.EstadoResultante, null, nota, usuario, ct);
        tx.Commit();
        return new ResultadoAccion(true, null);
    }

    public async Task<IReadOnlyList<string>> GetClavesCatalogoVigentesAsync(int endpointIDDestino, string tenantId, CancellationToken ct = default)
    {
        using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        var filas = await conn.QueryAsync<string>(new CommandDefinition(
            @"SELECT DISTINCT ClaveNegocio FROM Staging_Catalogo
               WHERE EndpointID = @EndpointID AND TenantId = @TenantId AND EsVigente = 1
               ORDER BY ClaveNegocio",
            new { EndpointID = endpointIDDestino, TenantId = tenantId }, cancellationToken: ct));
        return filas.ToList();
    }
}
