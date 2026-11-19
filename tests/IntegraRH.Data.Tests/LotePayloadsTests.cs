using Microsoft.Data.Sqlite;
using IntegraRH.Data.Repositories;
using IntegraRH.Core.Interfaces;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// GetLotePayloadsAsync: trazas de entrega del lote para el drill-down del pipeline.
/// - solo los payloads del lote pedido, en orden OutboundID;
/// - includePayload=false no trae el JSON (modo Cliente) pero mantiene el estado;
/// - los campos de entrega (Estado/HTTP/Respuesta/FechaEnvio) se leen tras
///   UpdateOutboundEstadoAsync.
/// </summary>
public sealed class LotePayloadsTests
{
    private static string Cs(string dbPath) =>
        new SqliteConnectionStringBuilder
        {
            DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString();

    [Fact]
    public async Task TraeSoloElLote_EnOrdenYConPayload()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = Cs(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                TestDb.InsertOutbound(conn, loteID: 77, "PENDIENTE", endpointIDDestino: 5, payloadJson: "{\"b\":2}");
                TestDb.InsertOutbound(conn, loteID: 77, "ENVIADO",   endpointIDDestino: 5, payloadJson: "{\"a\":1}");
                TestDb.InsertOutbound(conn, loteID: 88, "PENDIENTE", endpointIDDestino: 5); // otro lote
            }

            var repo = new SqliteRepository(cs);
            var rows = await repo.GetLotePayloadsAsync(77);

            Assert.Equal(2, rows.Count);                       // excluye el lote 88
            Assert.Equal(rows[0].OutboundID + 1, rows[1].OutboundID); // orden FIFO
            Assert.All(rows, r => Assert.NotEmpty(r.PayloadJSON));
            Assert.Equal("PENDIENTE", rows[0].Estado);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task SinIncludePayload_TraceSinContenido()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = Cs(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                TestDb.InsertOutbound(conn, loteID: 77, "ENVIADO", endpointIDDestino: 5, payloadJson: "{\"secreto\":1}");
            }

            var repo = new SqliteRepository(cs);
            var rows = await repo.GetLotePayloadsAsync(77, includePayload: false);

            Assert.Single(rows);
            Assert.Equal("", rows[0].PayloadJSON);             // contenido no viaja (modo Cliente)
            Assert.Equal("ENVIADO", rows[0].Estado);           // la traza de entrega sí
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Theory]
    [InlineData("SIMULACIÓN", "SIMULADO", 0, false)]
    [InlineData(null, "ENVIADO", 1, true)]
    public async Task Resumen_SeparaStagingPreparacionYEntrega(
        string? modo, string estadoPayload, int enviados, bool entregaCompleta)
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = Cs(dbPath);
            long lote;
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                lote = TestDb.InsertBatch(conn, "2026-11-12 12:00:00");
                TestDb.Exec(conn, @"UPDATE Log_ExecutionBatches
                    SET Estado='COMPLETADO', TotalRegistrosProcesados=24, ModoEjecucion=$modo
                    WHERE LoteID=$id", ("$modo", (object?)modo ?? DBNull.Value), ("$id", lote));
                TestDb.InsertOutbound(conn, lote, estadoPayload);
                TestDb.InsertReconcileDetalle(conn, lote, codigo: "C6");
                for (int i = 0; i < 4; i++)
                    TestDb.InsertReconcileDetalle(conn, lote, codigo: "C2", accion: "SKIP");
                TestDb.InsertReconcileDetalle(conn, lote, codigo: "C4", accion: "NO-TOCAR");
                TestDb.InsertReconcileDetalle(conn, lote, codigo: "FILTRO", accion: "DESCARTADO");
                // Otra corrida del mismo destino no debe contaminar este resumen.
                var otro = TestDb.InsertBatch(conn, "2026-11-12 12:01:00");
                TestDb.InsertOutbound(conn, otro, "ENVIADO");
                TestDb.InsertReconcileDetalle(conn, otro, codigo: "C3");
            }
            var repo = new SqliteRepository(cs);
            var b = Assert.IsType<LogBatch>(await repo.GetBatchAsync(lote));
            Assert.Equal(24, b.TotalRegistrosProcesados);
            Assert.Equal(1, b.Resultado.TotalPayloads);
            Assert.Equal(enviados, b.Resultado.Enviados);
            Assert.Equal(1 - enviados, b.Resultado.Simulados);
            Assert.Equal(1, b.Resultado.AltasPreparadas);
            Assert.Equal(0, b.Resultado.ModificacionesPreparadas);
            Assert.Equal(4, b.Resultado.SinDiferencias);
            Assert.Equal(1, b.Resultado.Descartadas);
            Assert.Equal(entregaCompleta, b.EntregaCompleta);
            Assert.False(b.TieneIncidenciasResultado);
            Assert.Contains($"{enviados}/1 envíos confirmados", b.ResumenResultado);
            Assert.DoesNotContain("24", b.ResumenResultado);
            Assert.Contains("1 alta(s) preparada(s)", b.Resultado.Detalle);
            if (modo is not null)
            {
                Assert.StartsWith("Simulación", b.ResumenResultado);
                Assert.Contains("no enviados", b.Resultado.Detalle);
            }
            var listado = (await repo.GetBatchesAsync()).Single(x => x.LoteID == lote);
            Assert.Equal(b.ResumenResultado, listado.ResumenResultado);
            Assert.Equal(b.Resultado.Detalle, listado.Resultado.Detalle);
            Assert.Single(await repo.GetBatchesAsync(limit: 1));
            Assert.Empty(await repo.GetBatchesAsync(estado: "INEXISTENTE"));
            Assert.Null(await repo.GetBatchAsync(9999));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Resumen_EntregaParcialNoSePresentaComoExitoCompleto()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = Cs(dbPath);
            long lote;
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                lote = TestDb.InsertBatch(conn, "2026-11-12 12:00:00");
                TestDb.Exec(conn, "UPDATE Log_ExecutionBatches SET Estado='COMPLETADO'");
                foreach (var estado in new[] { "ENVIADO", "SIMULADO", "PENDIENTE", "REINTENTO", "ERROR" })
                    TestDb.InsertOutbound(conn, lote, estado);
                TestDb.InsertReconcileDetalle(conn, lote, codigo: "C3", accion: "ENQUEUE");
                TestDb.InsertReconcileDetalle(conn, lote, codigo: "C3", accion: "OMITIDA");
                TestDb.InsertReconcileDetalle(conn, lote, codigo: "C6", accion: "SKIP");
                TestDb.InsertReconcileDetalle(conn, lote, codigo: "C7", accion: "CUARENTENA");
            }
            var b = Assert.IsType<LogBatch>(await new SqliteRepository(cs).GetBatchAsync(lote));
            Assert.Equal("1/5 envíos confirmados", b.ResumenResultado);
            Assert.Equal(2, b.Resultado.Pendientes);
            Assert.Equal(1, b.Resultado.Errores);
            Assert.Equal(1, b.Resultado.Simulados);
            Assert.Equal(0, b.Resultado.AltasPreparadas);
            Assert.Equal(1, b.Resultado.ModificacionesPreparadas);
            Assert.Equal(2, b.Resultado.Omitidas);
            Assert.Equal(1, b.Resultado.Cuarentena);
            Assert.False(b.EntregaCompleta);
            Assert.True(b.TieneIncidenciasResultado);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("SIMULACIÓN")]
    public async Task Resumen_SinPayloadsNoDeduceExitoDesdeStaging(string? modo)
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = Cs(dbPath);
            long lote;
            using var conn = new SqliteConnection(cs);
            conn.Open();
            lote = TestDb.InsertBatch(conn, "2026-11-12 12:00:00");
            TestDb.Exec(conn, @"UPDATE Log_ExecutionBatches SET Estado='COMPLETADO',
                TotalRegistrosProcesados=24, RegistrosSinCambios=24, ModoEjecucion=$modo",
                ("$modo", (object?)modo ?? DBNull.Value));
            var repo = new SqliteRepository(cs);
            var b = Assert.IsType<LogBatch>(await repo.GetBatchAsync(lote));
            Assert.Contains("Sin envíos confirmados", b.ResumenResultado);
            Assert.Contains("Sin trazas", b.Resultado.Detalle);
            Assert.False(b.EntregaCompleta);

            TestDb.InsertReconcileDetalle(conn, lote, codigo: "C2", accion: "SKIP");
            TestDb.InsertReconcileDetalle(conn, lote, codigo: "C4", accion: "NO-TOCAR");
            b = Assert.IsType<LogBatch>(await repo.GetBatchAsync(lote));
            Assert.Contains("Sin diferencias en 1 comparación(es)", b.ResumenResultado);
            Assert.Equal(1, b.Resultado.SinDiferencias);
            Assert.False(b.EntregaCompleta);

            // Una diferencia omitida impide presentar el lote entero como sin diferencias.
            TestDb.InsertReconcileDetalle(conn, lote, codigo: "C3", accion: "OMITIDA");
            b = Assert.IsType<LogBatch>(await repo.GetBatchAsync(lote));
            Assert.Contains("Sin envíos confirmados", b.ResumenResultado);
            Assert.True(b.TieneIncidenciasResultado);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Theory]
    [InlineData("FALLIDO")]
    [InlineData("CON_ERRORES")]
    [InlineData("INTERRUMPIDO")]
    [InlineData("OMITIDO")]
    [InlineData("EN_PROCESO")]
    public void Resumen_NoDeclaraEntregaCompletaSiLaEjecucionNoCompleto(string estado)
    {
        var b = new LogBatch { Estado = estado, Resultado = new ResultadoLote { TotalPayloads = 1, Enviados = 1 } };
        Assert.False(b.EntregaCompleta);
        Assert.Contains("1/1 envíos confirmados", b.ResumenResultado);
        if (estado == "EN_PROCESO") Assert.StartsWith("En curso", b.ResumenResultado);
        else Assert.True(b.TieneIncidenciasResultado);
    }

    [Fact]
    public void DetalleResultado_NoRepiteElConteoSinDiferenciasDelTitular()
    {
        // Escenario del Dashboard: simulación completada sin payloads, 3 comparaciones
        // sin diferencias y 1 descartada por filtro.
        var b = new LogBatch
        {
            Estado = "COMPLETADO",
            ModoEjecucion = "SIMULACIÓN",
            Resultado = new ResultadoLote { SinDiferencias = 3, Descartadas = 1, Comparaciones = 4 }
        };

        Assert.Equal("Simulación · Sin diferencias en 3 comparación(es)", b.ResumenResultado);
        Assert.True(b.TitularSinDiferencias);

        // El detalle íntegro conserva el conteo (lo afirman otros tests y el log técnico).
        Assert.Equal("3 comparación(es) sin diferencias · 1 descartada(s) por filtro", b.Resultado.Detalle);

        // El detalle que pinta el Dashboard omite lo que ya anuncia el titular.
        Assert.Equal("1 descartada(s) por filtro", b.DetalleResultado);
        Assert.Equal(b.Resultado.DetalleComplementario, b.DetalleResultado);
        Assert.DoesNotContain("sin diferencias", b.DetalleResultado);
    }

    [Fact]
    public void DetalleResultado_ConservaDetalleCompleto_CuandoElTitularNoAnunciaSinDiferencias()
    {
        // Con envíos confirmados el titular no habla de diferencias: el detalle va íntegro.
        var b = new LogBatch
        {
            Estado = "COMPLETADO",
            Resultado = new ResultadoLote { TotalPayloads = 2, Enviados = 2, SinDiferencias = 1 }
        };

        Assert.False(b.TitularSinDiferencias);
        Assert.Equal(b.Resultado.Detalle, b.DetalleResultado);
        Assert.Contains("1 comparación(es) sin diferencias", b.DetalleResultado);
    }

    [Fact]
    public async Task CamposDeEntrega_SeLeenTrasActualizarEstado()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = Cs(dbPath);
            long outboundID;
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                TestDb.InsertOutbound(conn, loteID: 77, "PENDIENTE", endpointIDDestino: 5);
                outboundID = TestDb.LastInsertRowId(conn);
            }

            var repo = new SqliteRepository(cs);
            await repo.UpdateOutboundEstadoAsync(outboundID, "ENVIADO", 200, "archivo: C:/tmp/x.json", null);

            var fila = Assert.Single(await repo.GetLotePayloadsAsync(77));
            Assert.Equal("ENVIADO", fila.Estado);
            Assert.Equal(200, fila.HTTP_StatusCode);
            Assert.Equal("archivo: C:/tmp/x.json", fila.RespuestaDestino);
            Assert.NotNull(fila.FechaEnvio);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }
}
