using Microsoft.Data.Sqlite;
using IntegraRH.Core;
using IntegraRH.Data.Repositories;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Tests del checkpoint genérico: normalización tipada (CheckpointValue), repositorio (watermark
/// canónico + MAX sobre staging), y formato del filtro OData resultante.
/// </summary>
public sealed class CheckpointDeltaTests
{
    private static string PlainConnString(string dbPath) =>
        new SqliteConnectionStringBuilder
        {
            DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString();

    // ── CheckpointValue: normalización ──────────────────────────────────────

    [Theory]
    [InlineData("/Date(1601968193000+0000)/", "2020-10-06 07:09:53")]
    [InlineData("/Date(1793299832000+0000)/", "2026-10-29 18:50:32")]
    [InlineData("/Date(1442289263000+0000)/", "2015-09-15 03:54:23")]
    public void NormalizarACanonico_Datetime_EnvelopeOData(string crudo, string esperado)
    {
        var canon = CheckpointValue.NormalizarACanonico("datetime", crudo);
        Assert.Equal(esperado, canon);
    }

    [Theory]
    [InlineData("2026-11-03T16:32:12", "2026-11-03 16:32:12")]
    [InlineData("2026-11-03 16:32:12", "2026-11-03 16:32:12")]
    public void NormalizarACanonico_Datetime_ISO(string crudo, string esperado)
    {
        var canon = CheckpointValue.NormalizarACanonico("datetime", crudo);
        Assert.Equal(esperado, canon);
    }

    [Fact]
    public void NormalizarACanonico_Number()
    {
        Assert.Equal("12345", CheckpointValue.NormalizarACanonico("number", "12345"));
        Assert.Equal("42.0", CheckpointValue.NormalizarACanonico("number", "42.0"));
        Assert.Null(CheckpointValue.NormalizarACanonico("number", "abc"));
    }

    [Fact]
    public void NormalizarACanonico_Text()
    {
        Assert.Equal("ABC", CheckpointValue.NormalizarACanonico("text", "ABC"));
        Assert.Null(CheckpointValue.NormalizarACanonico("text", ""));
    }

    // ── CheckpointValue: MAX ────────────────────────────────────────────────

    [Fact]
    public void Max_Datetime_EnvelopeOData_ComparaCronologico_NoLexicografico()
    {
        // 1442289263000 < 1601968193000 < 1793299832000 (ms) → max = /Date(1793...)/
        var crudos = new string?[]
        {
            "/Date(1601968193000+0000)/",
            "/Date(1442289263000+0000)/",
            "/Date(1793299832000+0000)/",
        };
        var max = CheckpointValue.Max("datetime", crudos);
        Assert.Equal("2026-10-29 18:50:32", max);
    }

    [Fact]
    public void Max_Number_ComparaNumerico_NoLexicografico()
    {
        // lexicografico: "9" > "100"; numerico: 100 > 9.
        var crudos = new string?[] { "9", "100", "42" };
        var max = CheckpointValue.Max("number", crudos);
        Assert.Equal("100", max);
    }

    [Fact]
    public void Max_SinFilasParseables_DevuelveNull()
    {
        var crudos = new string?[] { null, "", "abc" };
        Assert.Null(CheckpointValue.Max("datetime", crudos));
    }

    // ── CheckpointValue: formatear literal y filtro ─────────────────────────

    [Theory]
    [InlineData("datetime", "2026-11-03 16:32:12", "datetime'2026-11-03T16:32:12'")]
    [InlineData("number", "100", "100")]
    [InlineData("text", "O'Brien", "'O''Brien'")]
    public void FormatearLiteral_PorTipo(string tipo, string canonico, string esperado)
    {
        Assert.Equal(esperado, CheckpointValue.FormatearLiteral(tipo, canonico));
    }

    [Fact]
    public void FormatearFiltro_Datetime_Ge()
    {
        var expr = CheckpointValue.FormatearFiltro(
            "lastModifiedDateTime", "ge", "datetime", "2026-11-03 16:32:12");
        Assert.Equal(
            "lastModifiedDateTime ge datetime'2026-11-03T16:32:12'", expr);
    }

    [Fact]
    public void FormatearFiltro_Number_Gt()
    {
        var expr = CheckpointValue.FormatearFiltro(
            "invoiceId", "gt", "number", "5000");
        Assert.Equal("invoiceId gt 5000", expr);
    }

    // ── Repositorio: watermark (round-trip string canónico) ────────────────

    [Fact]
    public async Task GetCheckpoint_SinFila_DevuelveNull()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var repo = new SqliteRepository(PlainConnString(dbPath));

            var cp = await repo.GetCheckpointAsync(1, 1);

            Assert.Null(cp);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Upsert_LuegoGet_RoundtripDatetime()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var repo = new SqliteRepository(PlainConnString(dbPath));

            await repo.UpsertCheckpointAsync(9, 22, "2026-11-03 14:25:43", loteID: 653);

            SqliteConnection.ClearAllPools();
            var leido = await repo.GetCheckpointAsync(9, 22);

            Assert.Equal("2026-11-03 14:25:43", leido);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Upsert_LuegoGet_RoundtripNumber()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var repo = new SqliteRepository(PlainConnString(dbPath));

            await repo.UpsertCheckpointAsync(9, 22, "42");

            SqliteConnection.ClearAllPools();
            Assert.Equal("42", await repo.GetCheckpointAsync(9, 22));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Upsert_DosVeces_SobrescribeSinDuplicar()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = PlainConnString(dbPath);
            var repo = new SqliteRepository(cs);

            await repo.UpsertCheckpointAsync(9, 22, "2026-11-03 10:00:00");
            await repo.UpsertCheckpointAsync(9, 22, "2026-11-03 18:30:00");

            SqliteConnection.ClearAllPools();
            Assert.Equal("2026-11-03 18:30:00", await repo.GetCheckpointAsync(9, 22));

            using var conn = new SqliteConnection(cs);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM Config_InterfaceCheckpoint WHERE InterfaceID=9 AND EndpointID=22;";
            Assert.Equal(1L, Convert.ToInt64(cmd.ExecuteScalar()));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Upsert_AclaraPorInterfaz_ElOtroNoSePisa()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var repo = new SqliteRepository(PlainConnString(dbPath));

            await repo.UpsertCheckpointAsync(9, 22, "2026-11-03 12:00:00");
            await repo.UpsertCheckpointAsync(10, 22, "2026-10-01 08:00:00");

            SqliteConnection.ClearAllPools();
            Assert.Equal("2026-11-03 12:00:00", await repo.GetCheckpointAsync(9, 22));
            Assert.Equal("2026-10-01 08:00:00", await repo.GetCheckpointAsync(10, 22));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    // ── GetMaxCheckpointAsync (MAX desde staging) ───────────────────────────

    [Fact]
    public async Task GetMaxCheckpoint_EnvelopesOData_DevuelveMaxCronologico()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            var cs = PlainConnString(dbPath);
            TestDb.CreatePlain(dbPath);

            // Crear un endpoint y lote reales.
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                TestDb.Exec(conn,
                    "INSERT INTO Config_Endpoints (SistemaOrigen,NombreEndpoint,URL_Base,RutaEndpoint) VALUES ('S','ep','http://x','/y');");
                var loteId = TestDb.InsertBatch(conn, "2026-11-03 10:00:00");
                // Insertar filas con envelopes en Value002.
                TestDb.Exec(conn,
                    @"INSERT INTO Staging_GenericData (EndpointID,LoteID,Value001,Value002)
                      VALUES (1,$l,'p1','/Date(1601968193000+0000)/'),
                             (1,$l,'p2','/Date(1442289263000+0000)/'),
                             (1,$l,'p3','/Date(1793299832000+0000)/');",
                    ("$l", loteId));
            }

            SqliteConnection.ClearAllPools();
            var repo = new SqliteRepository(cs);

            var max = await repo.GetMaxCheckpointAsync(
                TestDbLastLoteId(cs), 1, "Value002", "datetime");

            Assert.Equal("2026-10-29 18:50:32", max);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task GetMaxCheckpoint_SinFilas_DevuelveNull()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                TestDb.Exec(conn,
                    "INSERT INTO Config_Endpoints (SistemaOrigen,NombreEndpoint,URL_Base,RutaEndpoint) VALUES ('S','ep','http://x','/y');");
                var loteId = TestDb.InsertBatch(conn, "2026-11-03 10:00:00");
                // No insertar filas de staging.
            }

            SqliteConnection.ClearAllPools();
            var repo = new SqliteRepository(cs);

            var max = await repo.GetMaxCheckpointAsync(
                TestDbLastLoteId(cs), 1, "Value002", "datetime");

            Assert.Null(max);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task GetMaxCheckpoint_ColumnaInvalida_LanzaArgumentException()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var repo = new SqliteRepository(PlainConnString(dbPath));

            await Assert.ThrowsAsync<ArgumentException>(
                () => repo.GetMaxCheckpointAsync(1, 1, "DropTable;--", "datetime"));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    private static long TestDbLastLoteId(string cs)
    {
        using var conn = new SqliteConnection(cs);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT MAX(LoteID) FROM Log_ExecutionBatches;";
        return Convert.ToInt64(cmd.ExecuteScalar());
    }
}
