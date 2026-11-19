using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using IntegraRH.Data.Repositories;
using IntegraRH.Engine;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Verifica la capa de datos de la purga histórica (FEAT-001): GetPurgaPreviewAsync no modifica
/// la base y PurgarHistoricoAsync borra en cascada solo los lotes vencidos (FechaInicio &lt;= corte)
/// y sus hijos, respetando Staging_RecordState y el Outbound no-ENVIADO.
/// </summary>
public sealed class PurgaHistoricaTests
{
    private static string PlainConnString(string dbPath) =>
        new SqliteConnectionStringBuilder
        {
            DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString();

    private static long Count(string cs, string sql)
    {
        using var conn = new SqliteConnection(cs);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private const string FechaVieja = "datetime('now','-400 days')";
    private const string FechaReciente = "datetime('now','-1 days')";

    /// <summary>
    /// Siembra un lote viejo (vencido) y uno reciente, cada uno con hijos en todas las tablas de
    /// cascada, más dos filas de Staging_RecordState (que la purga nunca debe tocar). Devuelve
    /// (loteViejo, loteReciente).
    /// </summary>
    private static (long viejo, long reciente) Seed(string cs)
    {
        using var conn = new SqliteConnection(cs);
        conn.Open();

        // FechaInicio con una expresión SQL: insertamos y luego actualizamos a la fecha deseada.
        long viejo = TestDb.InsertBatch(conn, "2000-01-01 00:00:00");
        TestDb.Exec(conn, $"UPDATE Log_ExecutionBatches SET FechaInicio = {FechaVieja} WHERE LoteID = $l;",
            ("$l", viejo));
        long reciente = TestDb.InsertBatch(conn, "2000-01-01 00:00:00");
        TestDb.Exec(conn, $"UPDATE Log_ExecutionBatches SET FechaInicio = {FechaReciente} WHERE LoteID = $l;",
            ("$l", reciente));

        foreach (var lote in new[] { viejo, reciente })
        {
            TestDb.InsertStaging(conn, lote);
            TestDb.InsertStaging(conn, lote);
            TestDb.InsertStep(conn, lote);
            TestDb.InsertPagina(conn, lote);
            TestDb.InsertReconcileDetalle(conn, lote);
            TestDb.InsertOutbound(conn, lote, "ENVIADO");
            TestDb.InsertOutbound(conn, lote, "PENDIENTE");
        }

        // Staging_RecordState: independiente de los lotes, nunca se purga.
        TestDb.InsertRecordState(conn, 1, "k1");
        TestDb.InsertRecordState(conn, 1, "k2");

        return (viejo, reciente);
    }

    [Fact]
    public async Task Preview_DevuelveConteosCorrectos_YNoModificaLaBase()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = PlainConnString(dbPath);
            Seed(cs);
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);

            long batchesAntes  = Count(cs, "SELECT COUNT(*) FROM Log_ExecutionBatches;");
            long stagingAntes  = Count(cs, "SELECT COUNT(*) FROM Staging_GenericData;");
            long outboundAntes = Count(cs, "SELECT COUNT(*) FROM Outbound_PayloadQueue;");

            var preview = await repo.GetPurgaPreviewAsync(30);

            // Solo el lote viejo (y sus hijos) está vencido.
            Assert.Equal(1, preview.LotesAEliminar);
            Assert.Equal(2, preview.StagingGenericData);
            Assert.Equal(1, preview.LogExecutionSteps);
            Assert.Equal(1, preview.LogPaginacionInbound);
            Assert.Equal(1, preview.LogReconciliacionDetalle);
            Assert.Equal(1, preview.OutboundEnviado); // solo ENVIADO del lote viejo
            Assert.Equal(30, preview.Dias);
            Assert.False(string.IsNullOrWhiteSpace(preview.FechaCorte));
            Assert.False(preview.SinDatos);

            // La base no cambió.
            Assert.Equal(batchesAntes,  Count(cs, "SELECT COUNT(*) FROM Log_ExecutionBatches;"));
            Assert.Equal(stagingAntes,  Count(cs, "SELECT COUNT(*) FROM Staging_GenericData;"));
            Assert.Equal(outboundAntes, Count(cs, "SELECT COUNT(*) FROM Outbound_PayloadQueue;"));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Ejecucion_BorraSoloLotesViejosYSusHijos_ConservaRecientesYRecordState()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = PlainConnString(dbPath);
            var (viejo, reciente) = Seed(cs);
            long recordStateAntes = Count(cs, "SELECT COUNT(*) FROM Staging_RecordState;");
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);

            var resultado = await repo.PurgarHistoricoAsync(30);

            Assert.True(resultado.Ejecutada);

            // El lote viejo y sus hijos desaparecen.
            Assert.Equal(0, Count(cs, $"SELECT COUNT(*) FROM Log_ExecutionBatches WHERE LoteID = {viejo};"));
            Assert.Equal(0, Count(cs, $"SELECT COUNT(*) FROM Staging_GenericData WHERE LoteID = {viejo};"));
            Assert.Equal(0, Count(cs, $"SELECT COUNT(*) FROM Log_ExecutionSteps WHERE LoteID = {viejo};"));
            Assert.Equal(0, Count(cs, $"SELECT COUNT(*) FROM Log_PaginacionInbound WHERE LoteID = {viejo};"));
            Assert.Equal(0, Count(cs, $"SELECT COUNT(*) FROM Log_ReconciliacionDetalle WHERE LoteID = {viejo};"));

            // El lote reciente y sus hijos permanecen.
            Assert.Equal(1, Count(cs, $"SELECT COUNT(*) FROM Log_ExecutionBatches WHERE LoteID = {reciente};"));
            Assert.Equal(2, Count(cs, $"SELECT COUNT(*) FROM Staging_GenericData WHERE LoteID = {reciente};"));
            Assert.Equal(1, Count(cs, $"SELECT COUNT(*) FROM Log_ExecutionSteps WHERE LoteID = {reciente};"));
            Assert.Equal(1, Count(cs, $"SELECT COUNT(*) FROM Log_PaginacionInbound WHERE LoteID = {reciente};"));
            Assert.Equal(1, Count(cs, $"SELECT COUNT(*) FROM Log_ReconciliacionDetalle WHERE LoteID = {reciente};"));

            // Staging_RecordState intacta.
            Assert.Equal(recordStateAntes, Count(cs, "SELECT COUNT(*) FROM Staging_RecordState;"));

            // Outbound: ENVIADO del lote viejo se borró; PENDIENTE del lote viejo sobrevive.
            Assert.Equal(0, Count(cs, $"SELECT COUNT(*) FROM Outbound_PayloadQueue WHERE LoteID = {viejo} AND Estado = 'ENVIADO';"));
            Assert.Equal(1, Count(cs, $"SELECT COUNT(*) FROM Outbound_PayloadQueue WHERE LoteID = {viejo} AND Estado = 'PENDIENTE';"));
            // Outbound del lote reciente intacto (ambos estados).
            Assert.Equal(2, Count(cs, $"SELECT COUNT(*) FROM Outbound_PayloadQueue WHERE LoteID = {reciente};"));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Resultado_ReportaConteosRealesPorTabla()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = PlainConnString(dbPath);
            Seed(cs);
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);

            var resultado = await repo.PurgarHistoricoAsync(30);

            Assert.True(resultado.Ejecutada);
            Assert.Equal(30, resultado.Dias);
            Assert.False(string.IsNullOrWhiteSpace(resultado.FechaCorte));
            Assert.Equal(1, resultado.LotesEliminados);
            Assert.Equal(2, resultado.StagingGenericData);
            Assert.Equal(1, resultado.LogExecutionSteps);
            Assert.Equal(1, resultado.LogPaginacionInbound);
            Assert.Equal(1, resultado.LogReconciliacionDetalle);
            Assert.Equal(1, resultado.OutboundEnviado);
            Assert.True(resultado.TamanoDbBytes > 0);
            Assert.Equal("Purga completada.", resultado.Mensaje);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task PurgarHistorico_SinVacuum_BorraIgualYNoAdvierte()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = PlainConnString(dbPath);
            var (viejo, reciente) = Seed(cs);
            long recordStateAntes = Count(cs, "SELECT COUNT(*) FROM Staging_RecordState;");
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);

            // vacuum:false → mismo DELETE que la vía manual, pero sin compactar.
            var resultado = await repo.PurgarHistoricoAsync(30, vacuum: false);

            Assert.True(resultado.Ejecutada);
            Assert.Equal(30, resultado.Dias);
            Assert.Equal(1, resultado.LotesEliminados);
            Assert.Equal(2, resultado.StagingGenericData);
            Assert.Equal(1, resultado.LogExecutionSteps);
            Assert.Equal(1, resultado.LogPaginacionInbound);
            Assert.Equal(1, resultado.LogReconciliacionDetalle);
            Assert.Equal(1, resultado.OutboundEnviado);

            // El lote viejo y sus hijos desaparecen; lo reciente queda intacto.
            Assert.Equal(0, Count(cs, $"SELECT COUNT(*) FROM Log_ExecutionBatches WHERE LoteID = {viejo};"));
            Assert.Equal(1, Count(cs, $"SELECT COUNT(*) FROM Log_ExecutionBatches WHERE LoteID = {reciente};"));
            Assert.Equal(recordStateAntes, Count(cs, "SELECT COUNT(*) FROM Staging_RecordState;"));

            // Sin VACUUM: mensaje propio y nunca advertencia de fallo de VACUUM.
            Assert.Equal("Purga completada (sin VACUUM).", resultado.Mensaje);
            Assert.DoesNotContain("VACUUM falló", resultado.Mensaje);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Guard_DiasNegativos_NoEjecutaYLanzaEnPreview()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = PlainConnString(dbPath);
            Seed(cs);
            long batchesAntes = Count(cs, "SELECT COUNT(*) FROM Log_ExecutionBatches;");
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);

            const int dias = -5;
            var resultado = await repo.PurgarHistoricoAsync(dias);
            Assert.False(resultado.Ejecutada);
            Assert.Equal(dias, resultado.Dias);

            // La base no cambió.
            Assert.Equal(batchesAntes, Count(cs, "SELECT COUNT(*) FROM Log_ExecutionBatches;"));

            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => repo.GetPurgaPreviewAsync(dias));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task DiasCero_BorraTodoElHistorico_ConservaRecordStateYOutboundPendiente()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = PlainConnString(dbPath);
            var (viejo, reciente) = Seed(cs);
            long recordStateAntes = Count(cs, "SELECT COUNT(*) FROM Staging_RecordState;");
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);

            // dias=0 → corte = ahora → TODO el histórico queda por debajo del corte.
            var resultado = await repo.PurgarHistoricoAsync(0);

            Assert.True(resultado.Ejecutada);
            Assert.Equal(0, resultado.Dias);
            Assert.Equal(2, resultado.LotesEliminados);
            Assert.Equal(4, resultado.StagingGenericData);
            Assert.Equal(2, resultado.LogExecutionSteps);
            Assert.Equal(2, resultado.LogPaginacionInbound);
            Assert.Equal(2, resultado.OutboundEnviado);

            // Ambos lotes y todos sus hijos desaparecen.
            foreach (var lote in new[] { viejo, reciente })
            {
                Assert.Equal(0, Count(cs, $"SELECT COUNT(*) FROM Log_ExecutionBatches WHERE LoteID = {lote};"));
                Assert.Equal(0, Count(cs, $"SELECT COUNT(*) FROM Staging_GenericData WHERE LoteID = {lote};"));
                Assert.Equal(0, Count(cs, $"SELECT COUNT(*) FROM Log_ExecutionSteps WHERE LoteID = {lote};"));
                Assert.Equal(0, Count(cs, $"SELECT COUNT(*) FROM Log_PaginacionInbound WHERE LoteID = {lote};"));
                Assert.Equal(0, Count(cs, $"SELECT COUNT(*) FROM Outbound_PayloadQueue WHERE LoteID = {lote} AND Estado = 'ENVIADO';"));
            }

            // Outbound no-ENVIADO (PENDIENTE) sobrevive a la purga total.
            Assert.Equal(2, Count(cs, "SELECT COUNT(*) FROM Outbound_PayloadQueue WHERE Estado = 'PENDIENTE';"));

            // Staging_RecordState intacta.
            Assert.Equal(recordStateAntes, Count(cs, "SELECT COUNT(*) FROM Staging_RecordState;"));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Borde_SinLotesVencidos_PreviewSinDatos_YEjecucionBorraCeroConVacuum()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = PlainConnString(dbPath);

            // Solo un lote reciente (no vencido) con hijos.
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                long reciente = TestDb.InsertBatch(conn, "2000-01-01 00:00:00");
                TestDb.Exec(conn, $"UPDATE Log_ExecutionBatches SET FechaInicio = {FechaReciente} WHERE LoteID = $l;",
                    ("$l", reciente));
                TestDb.InsertStaging(conn, reciente);
                TestDb.InsertOutbound(conn, reciente, "ENVIADO");
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);

            var preview = await repo.GetPurgaPreviewAsync(30);
            Assert.True(preview.SinDatos);
            Assert.Equal(0, preview.LotesAEliminar);

            var resultado = await repo.PurgarHistoricoAsync(30);
            Assert.True(resultado.Ejecutada);
            Assert.Equal(0, resultado.LotesEliminados);
            Assert.Equal(0, resultado.StagingGenericData);
            Assert.Equal(0, resultado.OutboundEnviado);
            Assert.True(resultado.TamanoDbBytes > 0); // VACUUM corrió sin error sobre el archivo real
            Assert.Equal("Purga completada.", resultado.Mensaje);

            // Lo reciente sigue estando.
            Assert.Equal(1, Count(cs, "SELECT COUNT(*) FROM Log_ExecutionBatches;"));
            Assert.Equal(1, Count(cs, "SELECT COUNT(*) FROM Staging_GenericData;"));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public void Worker_RetencionBD_OptInDefaultCero_YRespetaConfig()
    {
        // Sin clave → default 0 (desactivado / opt-in).
        var vacia = new ConfigurationBuilder().Build();
        Assert.Equal(0, PurgaHistoricaWorker.DiasRetencion(vacia));

        // Con la clave fijada → la respeta.
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["IntegraRH:LotesDiasRetencion"] = "45" }).Build();
        Assert.Equal(45, PurgaHistoricaWorker.DiasRetencion(cfg));
    }
}
