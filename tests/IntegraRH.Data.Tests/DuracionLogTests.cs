using Microsoft.Data.Sqlite;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;
using IntegraRH.Data.Repositories;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Regresión del cálculo de duración en el log de ejecución.
///
/// SQLite resuelve <c>'now'</c> con resolución de UN segundo. Como <c>FechaInicio</c> lo escribe
/// .NET con milisegundos, restar <c>julianday('now') - julianday(FechaInicio)</c> daba duraciones
/// NEGATIVAS en los pasos instantáneos (se veía "-8 ms" en el Monitor). Hoy la hora de cierre viaja
/// en el objeto (<c>@FechaFin</c>) y el resultado se acota con <c>MAX(0, …)</c>.
/// </summary>
public class DuracionLogTests
{
    private const string Esquema = """
CREATE TABLE Config_Interfaces (InterfaceID INTEGER PRIMARY KEY, NombreInterface TEXT NOT NULL,
                                EjecutandoPor TEXT NULL, LeaseHasta TEXT NULL);
CREATE TABLE Log_ExecutionBatches (LoteID INTEGER PRIMARY KEY AUTOINCREMENT, InterfaceID INTEGER NULL,
    EndpointID INTEGER NULL, SistemaOrigen TEXT NULL, NombreInterface TEXT NULL, Estado TEXT NOT NULL,
    FechaInicio TEXT NOT NULL, FechaFin TEXT NULL, TiempoTotal_Ms INTEGER NULL,
    TotalRegistrosProcesados INTEGER NULL, RegistrosRecibidos INTEGER NULL, RegistrosNuevos INTEGER NULL,
    RegistrosModificados INTEGER NULL, RegistrosSinCambios INTEGER NULL, RegistrosError INTEGER NULL,
    UsuarioEjecucion TEXT NULL, MensajeErrorGeneral TEXT NULL, HostEjecucion TEXT NULL);
CREATE TABLE Log_ExecutionSteps (StepID INTEGER PRIMARY KEY AUTOINCREMENT, LoteID INTEGER NOT NULL,
    PasoNumero INTEGER NOT NULL, NombrePaso TEXT NOT NULL, EstadoPaso TEXT NOT NULL DEFAULT 'INICIADO',
    FechaInicio TEXT NOT NULL DEFAULT (datetime('now')), FechaFin TEXT NULL, Duracion_Ms INTEGER NULL,
    RegistrosAfectados INTEGER NULL, HTTP_StatusCode INTEGER NULL, ContextoPayload TEXT NULL,
    DetalleError TEXT NULL, RegistrosRecibidos INTEGER NULL, RegistrosNuevos INTEGER NULL,
    RegistrosModificados INTEGER NULL, RegistrosSinCambios INTEGER NULL,
    RegistrosEntrada INTEGER NULL, RegistrosSalida INTEGER NULL, RegistrosDescartados INTEGER NULL, BloqueosValidacion INTEGER NULL);
CREATE TABLE Log_PaginacionInbound (PaginacionID INTEGER PRIMARY KEY AUTOINCREMENT, LoteID INTEGER NOT NULL,
    EndpointID INTEGER NOT NULL, NumeroPagina INTEGER NOT NULL, TotalPaginas INTEGER NULL,
    TotalRegistros INTEGER NULL, Estado TEXT NOT NULL, RegistrosPagina INTEGER NULL,
    RegistrosRecibidos INTEGER NULL, RegistrosNuevos INTEGER NULL, RegistrosModificados INTEGER NULL,
    RegistrosSinCambios INTEGER NULL, HTTP_StatusCode INTEGER NULL, DetalleError TEXT NULL,
    FechaInicio TEXT NULL, FechaFin TEXT NULL, Duracion_Ms INTEGER NULL);
""";

    [Fact]
    public async Task Paso_Cerrado_Dentro_Del_Mismo_Segundo_No_Dura_Negativo()
    {
        // FechaInicio a .750 del segundo en curso y cierre inmediato: con la expresión antigua
        // (julianday('now'), truncada al segundo) la diferencia daba -750 ms.
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            Seed(dbPath);
            var repo = NewRepo(dbPath);

            var ahora = DateTime.UtcNow;
            var inicio = new DateTime(
                ahora.Year, ahora.Month, ahora.Day, ahora.Hour, ahora.Minute, ahora.Second,
                750, DateTimeKind.Utc);

            var stepID = await repo.InsertStepLogAsync(new LogStep
            {
                LoteID = 1, PasoNumero = 60, NombrePaso = "TRANSFORM_Reconcile",
                EstadoPaso = "INICIADO", FechaInicio = inicio,
                ContextoPayload = "Handler: Reconcile",
            });
            await repo.UpdateStepLogAsync(new LogStep
            {
                StepID = stepID, EstadoPaso = "EXITO", FechaInicio = inicio,
                FechaFin = DateTime.UtcNow, RegistrosAfectados = 1,
            });

            var fila = Leer(dbPath,
                "SELECT Duracion_Ms, FechaFin FROM Log_ExecutionSteps WHERE StepID=$id;", stepID);

            Assert.True(fila.duracion >= 0,
                $"la duración salió negativa ({fila.duracion} ms): se está truncando el reloj otra vez");
            Assert.True(fila.duracion < 1000,
                $"duración imposible para un cierre inmediato: {fila.duracion} ms");
            // FechaFin debe conservar los milisegundos (datetime('now') los pierde).
            Assert.Contains(".", fila.fechaFin!);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Paso_Y_Pagina_Cerrados_Por_El_Logger_Tienen_Duracion_No_Negativa()
    {
        // El camino real de producción: ExecutionLogger pone FechaInicio/FechaFin desde .NET y
        // deja el cálculo en SQL. Vale para lote, paso y página (las tres tablas de Log_*).
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            Seed(dbPath);
            var log = new ExecutionLogger(NewRepo(dbPath));

            var loteID = await log.IniciarLoteAsync(1, "IFACE", "SAP");
            var stepID = await log.IniciarPasoAsync(loteID, 10, "INBOUND_API");
            await log.FinalizarPasoAsync(stepID, "EXITO", registrosAfectados: 3);
            var pagID = await log.IniciarPaginaAsync(loteID, 10, 1);
            await log.FinalizarPaginaAsync(pagID, "COMPLETADO", registrosPagina: 3);
            await log.FinalizarLoteAsync(loteID, "EXITO", totalRegistros: 3);

            var paso = Leer(dbPath,
                "SELECT Duracion_Ms, FechaFin FROM Log_ExecutionSteps WHERE StepID=$id;", stepID);
            var pagina = Leer(dbPath,
                "SELECT Duracion_Ms, FechaFin FROM Log_PaginacionInbound WHERE PaginacionID=$id;", pagID);
            var lote = Leer(dbPath,
                "SELECT TiempoTotal_Ms, FechaFin FROM Log_ExecutionBatches WHERE LoteID=$id;", loteID);

            foreach (var (nombre, f) in new[] { ("paso", paso), ("página", pagina), ("lote", lote) })
            {
                Assert.True(f.duracion >= 0, $"{nombre}: duración negativa ({f.duracion} ms)");
                Assert.True(f.duracion < 60_000, $"{nombre}: duración absurda ({f.duracion} ms)");
                Assert.True(f.fechaFin?.Contains('.') == true,
                    $"{nombre}: FechaFin perdió los milisegundos ({f.fechaFin})");
            }
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Barrido_Huerfanos_Tambien_Escribe_Duracion_No_Negativa()
    {
        // El sweep usa objetos anónimos de parámetros: si no binden @FechaFin, el UPDATE revienta
        // o (peor) deja NULL la hora de cierre. Se fuerza un FechaInicio con fracción dentro del
        // segundo actual, que con la expresión vieja arrojaba negativo.
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            Seed(dbPath);
            var repo = NewRepo(dbPath);

            var ahora = DateTime.UtcNow;
            var texto = new DateTime(
                ahora.Year, ahora.Month, ahora.Day, ahora.Hour, ahora.Minute, ahora.Second,
                900, DateTimeKind.Utc).ToString("yyyy-MM-dd HH:mm:ss.fff");

            Exec(dbPath, """
                INSERT INTO Log_ExecutionBatches (LoteID, InterfaceID, Estado, FechaInicio)
                VALUES (1, 1, 'EN_PROCESO', $i);
                INSERT INTO Log_ExecutionSteps (LoteID, PasoNumero, NombrePaso, EstadoPaso, FechaInicio)
                VALUES (1, 60, 'TRANSFORM_Reconcile', 'INICIADO', $i);
                INSERT INTO Log_PaginacionInbound (LoteID, EndpointID, NumeroPagina, Estado, FechaInicio)
                VALUES (1, 10, 1, 'EN_PROCESO', $i);
                """, ("$i", texto));

            var cerrados = await repo.BarrerLotesHuerfanosAsync("INTERRUMPIDO", "crash");

            Assert.Equal(1, cerrados);
            foreach (var sql in new[]
            {
                "SELECT Duracion_Ms, FechaFin FROM Log_ExecutionSteps WHERE StepID=1;",
                "SELECT Duracion_Ms, FechaFin FROM Log_PaginacionInbound WHERE PaginacionID=1;",
                "SELECT TiempoTotal_Ms, FechaFin FROM Log_ExecutionBatches WHERE LoteID=1;",
            })
            {
                var fila = Leer(dbPath, sql);
                Assert.True(fila.duracion >= 0, $"duración negativa ({fila.duracion} ms) en el barrido");
                Assert.NotNull(fila.fechaFin);
            }
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    // ───────────────────────────────── helpers ─────────────────────────────────

    private static SqliteRepository NewRepo(string dbPath) =>
        new(new SqliteConnectionStringBuilder
        {
            DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString());

    private static SqliteConnection Open(string dbPath)
    {
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = dbPath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false,
        }.ToString());
        conn.Open();
        return conn;
    }

    private static void Seed(string dbPath)
    {
        using var conn = Open(dbPath);
        Exec(conn, Esquema);
        // Sin lease vigente: cualquier lote EN_PROCESO de esta interfaz es huérfano.
        Exec(conn, "INSERT INTO Config_Interfaces (InterfaceID, NombreInterface) VALUES (1,'IFACE');");
    }

    /// <summary>Lee (duracion, fechaFin) de la primera fila de la consulta.</summary>
    private static (int? duracion, string? fechaFin) Leer(string dbPath, string sql, long? id = null)
    {
        using var conn = Open(dbPath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        if (id is not null) cmd.Parameters.AddWithValue("$id", id.Value);
        using var rdr = cmd.ExecuteReader();
        Assert.True(rdr.Read(), $"sin filas: {sql}");
        return (
            rdr.IsDBNull(0) ? null : rdr.GetInt32(0),
            rdr.IsDBNull(1) ? null : rdr.GetString(1));
    }

    private static void Exec(SqliteConnection conn, string sql, params (string Name, object Value)[] ps)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        cmd.ExecuteNonQuery();
    }

    private static void Exec(string dbPath, string sql, params (string Name, object Value)[] ps)
    {
        using var conn = Open(dbPath);
        Exec(conn, sql, ps);
    }
}
