using Dapper;
using Microsoft.Data.Sqlite;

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
}
