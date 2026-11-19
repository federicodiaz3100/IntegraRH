using Microsoft.Data.Sqlite;
using IntegraRH.Data.Repositories;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Tests del barrido de lotes huérfanos (§9), <see cref="SqliteRepository.BarrerLotesHuerfanosAsync"/>:
/// un lote que quedó <c>EN_PROCESO</c> porque el Engine murió a mitad se cierra en un estado
/// terminal junto con sus steps (<c>INICIADO</c>) y páginas (<c>EN_PROCESO</c>), PERO solo si su
/// interfaz no está bajo un lease vigente. Así, con varias instancias del Engine, el barrido nunca
/// interrumpe una corrida que otra instancia sí tiene en vuelo.
///
/// Los tiempos se comparan contra el reloj de SQLite (datetime('now')), el mismo que usa el SQL del
/// barrido, para que el test no dependa de la hora del host.
/// </summary>
public sealed class LotesHuerfanosTests
{
    private static string PlainConnString(string dbPath) =>
        new SqliteConnectionStringBuilder
        {
            DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString();

    private static int InsertInterface(SqliteConnection conn, string nombre)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            @"INSERT INTO Config_Interfaces (NombreInterface, ProximaEjecucion)
              VALUES ($n, datetime('now','-1 hour'));
              SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$n", nombre);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    /// <summary>Abre un lote EN_PROCESO para la interfaz; devuelve su LoteID.</summary>
    private static long InsertLoteEnProceso(SqliteConnection conn, int interfaceID)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            @"INSERT INTO Log_ExecutionBatches (InterfaceID, SistemaOrigen, NombreInterface, Estado)
              VALUES ($i, 'SYS', 'iface', 'EN_PROCESO');
              SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$i", interfaceID);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private static void SetClaim(SqliteConnection conn, int interfaceID, string? dueño, string leaseHastaSql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "UPDATE Config_Interfaces SET EjecutandoPor = $d, LeaseHasta = " + leaseHastaSql +
            " WHERE InterfaceID = $i;";
        cmd.Parameters.AddWithValue("$d", (object?)dueño ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$i", interfaceID);
        cmd.ExecuteNonQuery();
    }

    private static object? Scalar(string cs, string sql)
    {
        using var conn = new SqliteConnection(cs);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        var v = cmd.ExecuteScalar();
        return v is DBNull ? null : v;
    }

    [Fact]
    public async Task Barrido_CierraLoteHuerfanoConSusStepsYPaginas()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = PlainConnString(dbPath);
            long lote;
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                var id = InsertInterface(conn, "libre"); // sin claim → huerfano
                lote = InsertLoteEnProceso(conn, id);
                TestDb.InsertStep(conn, lote);
                TestDb.InsertPagina(conn, lote);
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            var cerrados = await repo.BarrerLotesHuerfanosAsync("INTERRUMPIDO", "muerte a mitad");

            Assert.Equal(1, cerrados);
            Assert.Equal("INTERRUMPIDO", Scalar(cs,
                $"SELECT Estado FROM Log_ExecutionBatches WHERE LoteID={lote}"));
            Assert.Equal("muerte a mitad", Scalar(cs,
                $"SELECT MensajeErrorGeneral FROM Log_ExecutionBatches WHERE LoteID={lote}"));
            Assert.NotNull(Scalar(cs,
                $"SELECT FechaFin FROM Log_ExecutionBatches WHERE LoteID={lote}"));
            // Step y página abiertos del mismo lote también se cierran.
            Assert.Equal("INTERRUMPIDO", Scalar(cs,
                $"SELECT EstadoPaso FROM Log_ExecutionSteps WHERE LoteID={lote}"));
            Assert.Equal("INTERRUMPIDO", Scalar(cs,
                $"SELECT Estado FROM Log_PaginacionInbound WHERE LoteID={lote}"));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Barrido_NoTocaLoteConLeaseVigente()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = PlainConnString(dbPath);
            long lote;
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                var id = InsertInterface(conn, "ocupada");
                // Otra instancia (o esta) tiene la corrida en vuelo: lease en el futuro.
                SetClaim(conn, id, "host-vivo:1", "datetime('now','+300 seconds')");
                lote = InsertLoteEnProceso(conn, id);
                TestDb.InsertStep(conn, lote);
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            var cerrados = await repo.BarrerLotesHuerfanosAsync("INTERRUMPIDO", "muerte a mitad");

            Assert.Equal(0, cerrados);
            Assert.Equal("EN_PROCESO", Scalar(cs,
                $"SELECT Estado FROM Log_ExecutionBatches WHERE LoteID={lote}"));
            Assert.Equal("INICIADO", Scalar(cs,
                $"SELECT EstadoPaso FROM Log_ExecutionSteps WHERE LoteID={lote}"));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Barrido_CierraLoteCuyoLeaseVencio()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = PlainConnString(dbPath);
            long lote;
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                var id = InsertInterface(conn, "abandonada");
                // Dueño registrado pero lease ya vencido: murió a mitad, ya nadie renueva.
                SetClaim(conn, id, "host-muerto:2", "datetime('now','-30 seconds')");
                lote = InsertLoteEnProceso(conn, id);
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            var cerrados = await repo.BarrerLotesHuerfanosAsync("INTERRUMPIDO", "muerte a mitad");

            Assert.Equal(1, cerrados);
            Assert.Equal("INTERRUMPIDO", Scalar(cs,
                $"SELECT Estado FROM Log_ExecutionBatches WHERE LoteID={lote}"));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Barrido_Idempotente_NoReProcesaLotesCerrados()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                var libre = InsertInterface(conn, "libre-1");
                InsertLoteEnProceso(conn, libre);
                // Un lote ya cerrado no debe volver a contarse.
                var id2 = InsertInterface(conn, "ok");
                var loteOk = InsertLoteEnProceso(conn, id2);
                TestDb.Exec(conn,
                    "UPDATE Log_ExecutionBatches SET Estado='COMPLETADO' WHERE LoteID=$l;",
                    ("$l", loteOk));
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            Assert.Equal(1, await repo.BarrerLotesHuerfanosAsync("INTERRUMPIDO", "muerte a mitad"));
            // Segunda pasada: ya no queda ningún EN_PROCESO huérfano.
            Assert.Equal(0, await repo.BarrerLotesHuerfanosAsync("INTERRUMPIDO", "muerte a mitad"));
            // El COMPLETADO sigue intacto, no lo pisó el barrido.
            Assert.Equal("COMPLETADO", Scalar(cs,
                $"SELECT Estado FROM Log_ExecutionBatches WHERE Estado='COMPLETADO'"));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }
}
