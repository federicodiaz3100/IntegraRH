using Microsoft.Data.Sqlite;
using IntegraRH.Data.Repositories;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Verifica la semántica de la cola outbound tras el fix del hallazgo #1 del informe
/// (payloads en REINTENTO huérfanos que jamás se reenviaban):
/// - GetPendingOutboundAsync es una cola POR ENDPOINT DESTINO: retorna 'PENDIENTE' y
///   'REINTENTO' de ese destino en orden FIFO (OutboundID ASC), y excluye los
///   dead-letter ('ERROR') y los payloads de otros destinos.
/// - UpdateOutboundEstadoAsync incrementa Intentos en cada actualización y fija
///   FechaEnvio solo cuando el estado pasa a 'ENVIADO'.
/// </summary>
public sealed class OutboundQueueTests
{
    private static string PlainConnString(string dbPath) =>
        new SqliteConnectionStringBuilder
        {
            DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString();

    private static (long outboundID, object intentos, object fechaEnvio) ReadFila(string cs, long outboundID)
    {
        using var conn = new SqliteConnection(cs);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "SELECT OutboundID, Intentos, FechaEnvio FROM Outbound_PayloadQueue WHERE OutboundID = $id;";
        cmd.Parameters.AddWithValue("$id", outboundID);
        using var reader = cmd.ExecuteReader();
        reader.Read();
        return (reader.GetInt64(0), reader.GetValue(1), reader.GetValue(2));
    }

    [Fact]
    public async Task ColaPorDestino_IncluyePendienteYReintento_ExcluyeErrorYOtrosDestinos()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = PlainConnString(dbPath);

            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                // Destino 102: PENDIENTE de un lote anterior (el caso huérfano original),
                // REINTENTO de otro lote y un dead-letter ERROR que no debe volver a salir.
                TestDb.InsertOutbound(conn, loteID: 1, "PENDIENTE", interfaceID: 101, endpointIDDestino: 102,
                    payloadJson: "{\"orden\":1}");
                TestDb.InsertOutbound(conn, loteID: 2, "REINTENTO", interfaceID: 101, endpointIDDestino: 102,
                    intentos: 1, payloadJson: "{\"orden\":2}");
                TestDb.InsertOutbound(conn, loteID: 3, "ERROR", interfaceID: 101, endpointIDDestino: 102,
                    intentos: 3);
                // Destino 103: PENDIENTE que NO debe aparecer al consultar el destino 102.
                TestDb.InsertOutbound(conn, loteID: 4, "PENDIENTE", interfaceID: 101, endpointIDDestino: 103);
                // REINTENTO tardío hacia 102: verifica el orden FIFO por OutboundID.
                TestDb.InsertOutbound(conn, loteID: 5, "REINTENTO", interfaceID: 101, endpointIDDestino: 102,
                    intentos: 2, payloadJson: "{\"orden\":3}");
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            var pendientes = await repo.GetPendingOutboundAsync(102);

            Assert.Equal(3, pendientes.Count);
            Assert.All(pendientes, p => Assert.Equal(102, p.EndpointID_Destino));

            // FIFO por OutboundID: lotes 1, 2 y 5; ERROR (lote 3) y destino 103 (lote 4) fuera.
            Assert.Equal(new long[] { 1, 2, 5 }, pendientes.Select(p => p.LoteID).ToArray());
            Assert.Equal(new[] { "PENDIENTE", "REINTENTO", "REINTENTO" },
                pendientes.Select(p => p.Estado).ToArray());
            Assert.Equal(new[] { 0, 1, 2 }, pendientes.Select(p => p.Intentos).ToArray());
            // El payload viaja íntegro (mapeo de PayloadJSON correcto).
            Assert.Equal("{\"orden\":1}", pendientes[0].PayloadJSON);
            Assert.Equal("{\"orden\":2}", pendientes[1].PayloadJSON);
            Assert.Equal("{\"orden\":3}", pendientes[2].PayloadJSON);
        }
        finally
        {
            TestDb.CleanupDb(dbPath);
        }
    }

    [Fact]
    public async Task ColaPorDestino_DestinoSinPendientes_RetornaListaVacia()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = PlainConnString(dbPath);

            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                // Solo un dead-letter y uno ya enviado hacia 102: nada despachable.
                TestDb.InsertOutbound(conn, loteID: 1, "ERROR", interfaceID: 101, endpointIDDestino: 102);
                TestDb.InsertOutbound(conn, loteID: 2, "ENVIADO", interfaceID: 101, endpointIDDestino: 102);
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            var pendientes = await repo.GetPendingOutboundAsync(102);

            Assert.Empty(pendientes);
        }
        finally
        {
            TestDb.CleanupDb(dbPath);
        }
    }

    [Fact]
    public async Task UpdateEstado_IncrementaIntentos_YFijaFechaEnvioSoloAlEnviar()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = PlainConnString(dbPath);

            long outboundID;
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                TestDb.InsertOutbound(conn, loteID: 1, "PENDIENTE", interfaceID: 101, endpointIDDestino: 102);
                outboundID = TestDb.LastInsertRowId(conn);
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);

            // Fallo 1 → REINTENTO: cuenta un intento, sin FechaEnvio.
            await repo.UpdateOutboundEstadoAsync(outboundID, "REINTENTO", 500, respuesta: null, error: "boom");
            var fila = ReadFila(cs, outboundID);
            Assert.Equal(1, Convert.ToInt64(fila.intentos));
            Assert.Equal(DBNull.Value, fila.fechaEnvio);

            // Fallo 2 → REINTENTO: segundo intento acumulado.
            await repo.UpdateOutboundEstadoAsync(outboundID, "REINTENTO", 500, respuesta: null, error: "boom");
            fila = ReadFila(cs, outboundID);
            Assert.Equal(2, Convert.ToInt64(fila.intentos));
            Assert.Equal(DBNull.Value, fila.fechaEnvio);

            // Éxito → ENVIADO: tercer intento y FechaEnvio registrada.
            await repo.UpdateOutboundEstadoAsync(outboundID, "ENVIADO", 200, respuesta: "ok", error: null);
            fila = ReadFila(cs, outboundID);
            Assert.Equal(3, Convert.ToInt64(fila.intentos));
            Assert.NotEqual(DBNull.Value, fila.fechaEnvio);
        }
        finally
        {
            TestDb.CleanupDb(dbPath);
        }
    }
}
