using Microsoft.Data.Sqlite;
using IntegraRH.Data.Repositories;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Cubre la lectura de la cola de salida para la pantalla /cola (visibilidad de cartas muertas):
/// - GetColaOutboundAsync filtra por estado, por destino y por lote, devuelve los más recientes
///   primero y nombra interfaz y destino (una carta muerta sin nombre no es operable).
/// - El JSON solo se trae si se pide (includePayload), para no cargar datos personales ni blobs
///   en una vista que muestra trazas de entrega.
/// - GetColaOutboundEstadosAsync cuenta TODA la cola y no se limita a los estados que el código
///   escribe: un CANCELADO aplicado a mano sigue existiendo y hay que verlo.
/// </summary>
public sealed class ColaOutboundTests
{
    private static string PlainConnString(string dbPath) =>
        new SqliteConnectionStringBuilder
        {
            DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString();

    /// <summary>
    /// Cola con 5 payloads: interfaz 1 / destino 1 en tres estados, un CANCELADO, y un huérfano
    /// (interfaz 999 y destino 999, que no existen) para ejercitar el fallback de los nombres.
    /// </summary>
    private static void Seed(string cs)
    {
        using var conn = new SqliteConnection(cs);
        conn.Open();
        TestDb.InsertOutbound(conn, loteID: 10, "ENVIADO",   interfaceID: 1, endpointIDDestino: 1, intentos: 1);
        TestDb.InsertOutbound(conn, loteID: 11, "REINTENTO", interfaceID: 1, endpointIDDestino: 1, intentos: 1);
        TestDb.InsertOutbound(conn, loteID: 11, "ERROR",     interfaceID: 2, endpointIDDestino: 2, intentos: 3);
        TestDb.InsertOutbound(conn, loteID: 12, "CANCELADO", interfaceID: 2, endpointIDDestino: 2, intentos: 1);
        // Referencias colgadas: la consulta usa LEFT JOIN y COALESCE, así que la fila debe salir
        // con nombres vacíos en vez de desaparecer de la pantalla.
        TestDb.InsertOutbound(conn, loteID: 13, "ERROR",     interfaceID: 999, endpointIDDestino: 999, intentos: 3);
    }

    [Fact]
    public async Task GetColaOutbound_SinFiltro_DevuelveRecientePrimeroYNombraInterfazYDestino()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, interfaces: 2, endpoints: 2);
            var cs = PlainConnString(dbPath);
            Seed(cs);
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            var filas = await repo.GetColaOutboundAsync();

            Assert.Equal(5, filas.Count);
            // Orden: OutboundID DESC (los 5 inserts son consecutivos 1..5).
            Assert.Equal(new long[] { 5, 4, 3, 2, 1 }, filas.Select(f => f.OutboundID));

            var enviada = filas.Single(f => f.Estado == "ENVIADO");
            Assert.Equal("iface-1", enviada.NombreInterface);
            Assert.Equal("ep-1",    enviada.NombreDestino);
            Assert.Equal("SYS",     enviada.SistemaOrigen);
            Assert.Equal(10,        enviada.LoteID);

            // Fila con interfaz/destino inexistentes: no se pierde, llega con nombre vacío.
            var huerfana = filas.Single(f => f.InterfaceID == 999);
            Assert.Equal("", huerfana.NombreInterface);
            Assert.Equal("", huerfana.NombreDestino);

            // Vista global por defecto sin JSON (trazas de entrega nada más).
            Assert.All(filas, f => Assert.Equal("", f.PayloadJSON));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task GetColaOutbound_FiltraPorEstadoDestinoYLote()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, interfaces: 2, endpoints: 2);
            var cs = PlainConnString(dbPath);
            Seed(cs);
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);

            // ERROR son dos filas: la del destino 2 y la huérfana del 999.
            var errores = await repo.GetColaOutboundAsync(estado: "ERROR");
            Assert.Equal(2, errores.Count);
            Assert.All(errores, e => Assert.Equal(3, e.Intentos));

            var destino2 = await repo.GetColaOutboundAsync(endpointID: 2);
            Assert.Equal(new[] { "CANCELADO", "ERROR" }, destino2.Select(f => f.Estado));

            var lote11 = await repo.GetColaOutboundAsync(loteID: 11);
            Assert.Equal(new[] { "ERROR", "REINTENTO" }, lote11.Select(f => f.Estado));

            // Estado y destino combinados: el ERROR del destino 1 no existe → vacío.
            Assert.Empty(await repo.GetColaOutboundAsync(estado: "ERROR", endpointID: 1));

            // Cadena vacía o espacios equivalen a "sin filtro de estado".
            Assert.Equal(5, (await repo.GetColaOutboundAsync(estado: "  ")).Count);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task GetColaOutbound_IncludePayload_TraeElJsonQueSeEncolo()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, interfaces: 1, endpoints: 1);
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                TestDb.InsertOutbound(conn, loteID: 7, "ERROR", interfaceID: 1, endpointIDDestino: 1,
                    intentos: 3, payloadJson: "{\"fileNumber\":\"103305\"}");
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            var fila = Assert.Single(await repo.GetColaOutboundAsync(includePayload: true));
            Assert.Equal("{\"fileNumber\":\"103305\"}", fila.PayloadJSON);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task GetColaOutboundEstados_AgrupaTodaLaColaIncluyendoEstadosNoEscritosPorElCodigo()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, interfaces: 2, endpoints: 2);
            var cs = PlainConnString(dbPath);
            Seed(cs);
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            var estados = await repo.GetColaOutboundEstadosAsync();

            Assert.Equal(2, estados["ERROR"]);
            Assert.Equal(1, estados["REINTENTO"]);
            Assert.Equal(1, estados["ENVIADO"]);
            // CANCELADO no lo escribe el dispatcher, pero existe en la cola y debe contarse.
            Assert.Equal(1, estados["CANCELADO"]);
            Assert.Equal(5, estados.Values.Sum());
            Assert.False(estados.ContainsKey("PENDIENTE")); // no hay pendientes sembrados
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task GetColaOutbound_ColaVacia_NoFallanLasConsultas()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, interfaces: 1, endpoints: 1);
            var cs = PlainConnString(dbPath);
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            Assert.Empty(await repo.GetColaOutboundAsync());
            Assert.Empty(await repo.GetColaOutboundEstadosAsync());
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task GetDashboardCounts_IncluyeCartasMuertasYReintentosDeLaCola()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, interfaces: 2, endpoints: 2);
            var cs = PlainConnString(dbPath);
            Seed(cs);
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            var counts = await repo.GetDashboardCountsAsync();

            Assert.Equal(2, counts.ColaEnError);
            Assert.Equal(1, counts.ColaReintento);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }
}
