using Microsoft.Data.Sqlite;
using IntegraRH.Data.Repositories;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Tests del claim/lease del scheduler (§10.6 del documento técnico):
/// - <see cref="SqliteRepository.ReclamarInterfacePendienteAsync"/> reserva una sola interfaz por
///   llamada: reclamos concurrentes salen disjuntos y una interfaz nunca se solapa consigo misma.
/// - Un lease VENCIDO se puede reclamar (un Engine que muere a mitad no deja la interfaz bloqueada).
/// - <see cref="SqliteRepository.RenovarLeaseAsync"/> solo extiende para el dueño.
/// - <see cref="SqliteRepository.ActualizarProximaEjecucionAsync"/> limpia el claim, así la
///   liberación no depende de un camino separado que se pueda perder.
/// - La ventana horaria y EsActivo siguen aplicando sobre el claim, igual que sobre la consulta vieja.
///
/// Las aserciones de tiempo se hacen contra el reloj de SQLite (datetime('now')), no contra el de
/// .NET: es el mismo reloj que usa el SQL del claim, así el test no depende de la hora del host.
/// </summary>
public sealed class SchedulerClaimTests
{
    private static string PlainConnString(string dbPath) =>
        new SqliteConnectionStringBuilder
        {
            DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString();

    /// <summary>
    /// Inserta una interfaz y devuelve su InterfaceID. <paramref name="proximaEjecucion"/> es
    /// texto SQL literal (p. ej. "datetime('now','-1 hour')") o null = "ejecutar ya". Se interpola
    /// porque un parámetro bindeado trataría la expresión como cadena y ProximaEjecucion dejaría
    /// de ser una fecha válida para el comparador del claim.
    /// </summary>
    private static int InsertInterface(
        SqliteConnection conn, string nombre, string? proximaEjecucion = null,
        string? horaInicio = null, string? horaFin = null, bool activa = true,
        int intervaloMinutos = 5)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            @"INSERT INTO Config_Interfaces
                (NombreInterface, TipoUnidadTiempo, IntervaloTiempo,
                 HoraInicio, HoraFinPermitida, ProximaEjecucion, EsActivo)
              VALUES ($n, 'MINUTOS', $i, $hi, $hf, " + (proximaEjecucion ?? "NULL") + @", $a);
              SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$n", nombre);
        cmd.Parameters.AddWithValue("$i", intervaloMinutos);
        cmd.Parameters.AddWithValue("$hi", (object?)horaInicio ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$hf", (object?)horaFin ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$a", activa ? 1 : 0);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    /// <summary>Lee el claim tal como lo ve SQLite: dueño y si el lease sigue vigente.</summary>
    private static (string? ejecutandoPor, bool leaseVigente) ReadClaim(string cs, int interfaceID)
    {
        using var conn = new SqliteConnection(cs);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            @"SELECT EjecutandoPor, CASE WHEN LeaseHasta IS NOT NULL
                                          AND LeaseHasta >= datetime('now') THEN 1 ELSE 0 END
              FROM Config_Interfaces WHERE InterfaceID = $id;";
        cmd.Parameters.AddWithValue("$id", interfaceID);
        using var r = cmd.ExecuteReader();
        r.Read();
        var dueno = r.IsDBNull(0) ? null : r.GetString(0);
        return (dueno, r.GetInt32(1) == 1);
    }

    private static void VencerLease(string cs, int interfaceID)
    {
        using var conn = new SqliteConnection(cs);
        conn.Open();
        TestDb.Exec(conn,
            "UPDATE Config_Interfaces SET LeaseHasta = datetime('now','-30 seconds') WHERE InterfaceID=$id;",
            ("$id", interfaceID));
    }

    [Fact]
    public async Task ReclamosConcurrentes_SobreElMismoConjunto_SalenDisjuntos()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = PlainConnString(dbPath);
            int[] ids;
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                ids = new[]
                {
                    InsertInterface(conn, "iface-1", "datetime('now','-5 hour')"),
                    InsertInterface(conn, "iface-2", "datetime('now','-4 hour')"),
                    InsertInterface(conn, "iface-3", "datetime('now','-3 hour')"),
                    InsertInterface(conn, "iface-4", "datetime('now','-2 hour')"),
                };
            }
            SqliteConnection.ClearAllPools();

            // Cuatro reclamos simultáneos (los que habrían hecho cuatro ticks en paralelo).
            var repo = new SqliteRepository(cs);
            var tareas = Enumerable.Range(0, 4)
                .Select(i => repo.ReclamarInterfacePendienteAsync($"host:{i}", leaseSegundos: 300))
                .ToArray();
            var tomados = await Task.WhenAll(tareas);

            // Nadie repite y nadie se queda afuera: la reserva es exclusiva.
            Assert.All(tomados, id => Assert.NotNull(id));
            Assert.Equal(ids.OrderBy(x => x), tomados.Select(x => x!.Value).OrderBy(x => x));

            // Y con las cuatro ocupadas, la quinta corrida no encuentra nada.
            Assert.Null(await repo.ReclamarInterfacePendienteAsync("host:9", leaseSegundos: 300));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task ReclamarDosVeces_LaMismaInterfaz_NoSeSolapaConsigoMisma()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = PlainConnString(dbPath);
            int id;
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                id = InsertInterface(conn, "iface-unica", "datetime('now','-1 hour')");
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            Assert.Equal(id, await repo.ReclamarInterfacePendienteAsync("inst-A", leaseSegundos: 300));

            // Segunda corrida (otra instancia del mismo proceso u otro Engine): afuera.
            Assert.Null(await repo.ReclamarInterfacePendienteAsync("inst-B", leaseSegundos: 300));

            var claim = ReadClaim(cs, id);
            Assert.Equal("inst-A", claim.ejecutandoPor);
            Assert.True(claim.leaseVigente);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task LeaseVencido_OtraInstanciaTomaLaInterfaz()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = PlainConnString(dbPath);
            int id;
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                id = InsertInterface(conn, "iface-huerfana", "datetime('now','-1 hour')");
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            Assert.Equal(id, await repo.ReclamarInterfacePendienteAsync("inst-A", leaseSegundos: 300));
            Assert.Null(await repo.ReclamarInterfacePendienteAsync("inst-B", leaseSegundos: 300));

            // inst-A muere sin liberar: vencido el lease, la interfaz vuelve a estar disponible.
            VencerLease(cs, id);
            Assert.Equal(id, await repo.ReclamarInterfacePendienteAsync("inst-B", leaseSegundos: 300));
            Assert.Equal("inst-B", ReadClaim(cs, id).ejecutandoPor);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task RenovarLease_LoExtiendeSoloElDueno()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = PlainConnString(dbPath);
            int id;
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                id = InsertInterface(conn, "iface-lenta", "datetime('now','-1 hour')");
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            await repo.ReclamarInterfacePendienteAsync("inst-A", leaseSegundos: 300);

            // Heartbeat del dueño: extiende.
            Assert.True(await repo.RenovarLeaseAsync(id, "inst-A", leaseSegundos: 3600));
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText =
                    @"SELECT LeaseHasta > datetime('now','+3000 seconds') FROM Config_Interfaces
                      WHERE InterfaceID = $id;";
                cmd.Parameters.AddWithValue("$id", id);
                Assert.Equal(1L, Convert.ToInt64(cmd.ExecuteScalar()));
            }

            // Otro instancia no puede estirar un lease que no es suyo (ni robar el dueño).
            Assert.False(await repo.RenovarLeaseAsync(id, "inst-B", leaseSegundos: 3600));
            Assert.Equal("inst-A", ReadClaim(cs, id).ejecutandoPor);

            // Interfaz sin claim: tampoco se renueva.
            Assert.False(await repo.RenovarLeaseAsync(9999, "inst-A", leaseSegundos: 3600));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task RenovarLease_TraspasoDeDueno_ElAntiguoDueñoDejaDeRefrescar()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = PlainConnString(dbPath);
            int id;
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                id = InsertInterface(conn, "iface-caducada", "datetime('now','-1 hour')");
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            await repo.ReclamarInterfacePendienteAsync("inst-A", leaseSegundos: 300);
            VencerLease(cs, id);
            await repo.ReclamarInterfacePendienteAsync("inst-B", leaseSegundos: 300);

            // inst-A sigue corriendo (no se enteró del traspaso): su heartbeat falla y debe
            // dejar de refrescar en lugar de pisar el lease nuevo.
            Assert.False(await repo.RenovarLeaseAsync(id, "inst-A", leaseSegundos: 300));
            Assert.Equal("inst-B", ReadClaim(cs, id).ejecutandoPor);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Reprogramar_LimpiaElClaim()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = PlainConnString(dbPath);
            int id;
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                id = InsertInterface(conn, "iface-ciclo", "datetime('now','-1 hour')",
                    intervaloMinutos: 5);
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            var reclamada = await repo.ReclamarInterfacePendienteAsync("inst-A", leaseSegundos: 300);
            Assert.Equal(id, reclamada);
            await repo.ActualizarProximaEjecucionAsync(id);

            var claim = ReadClaim(cs, id);
            Assert.Null(claim.ejecutandoPor);
            Assert.False(claim.leaseVigente);

            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText =
                    @"SELECT ProximaEjecucion > datetime('now','-1 minute'),
                             UltimaEjecucion IS NOT NULL
                      FROM Config_Interfaces WHERE InterfaceID = $id;";
                cmd.Parameters.AddWithValue("$id", id);
                using var r = cmd.ExecuteReader();
                r.Read();
                Assert.Equal(1L, Convert.ToInt64(r.GetValue(0)));  // reprogramada al futuro
                Assert.True(r.GetInt32(1) == 1);                    // marca la corrida terminada
            }

            // Libre de claim, pero todavía no le toca: el claim respeta la agenda, así que
            // reprogramar al futuro la deja fuera de disputa (no es el claim lo que la retiene).
            Assert.Null(await repo.ReclamarInterfacePendienteAsync("inst-B", leaseSegundos: 300));

            // Al vencer la agenda, otra instancia la toma sin esperar el lease de inst-A: la
            // liberación efectivamente ocurrió dentro del mismo UPDATE.
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                TestDb.Exec(conn,
                    @"UPDATE Config_Interfaces SET ProximaEjecucion = datetime('now','-1 minute')
                      WHERE InterfaceID = $id;",
                    ("$id", id));
            }
            SqliteConnection.ClearAllPools();

            Assert.Equal(id, await repo.ReclamarInterfacePendienteAsync("inst-B", leaseSegundos: 300));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task GetInterfacesPendientes_ExcluyeLaReclamada_YElDetalleMuestraElDueño()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = PlainConnString(dbPath);
            int ocupada, libre;
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                ocupada = InsertInterface(conn, "iface-ocupada", "datetime('now','-2 hour')");
                libre   = InsertInterface(conn, "iface-libre",    "datetime('now','-1 hour')");
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            await repo.ReclamarInterfacePendienteAsync("inst-A", leaseSegundos: 300);  // la más atrasada

            var pendientes = await repo.GetInterfacesPendientesAsync();
            Assert.DoesNotContain(ocupada, pendientes.Select(i => i.InterfaceID));
            Assert.Contains(libre, pendientes.Select(i => i.InterfaceID));

            // El detalle (Web/monitoreo) muestra quién la tiene, para que "no arranca" se vea.
            var detalle = await repo.GetInterfaceAsync(ocupada);
            Assert.NotNull(detalle);
            Assert.Equal("inst-A", detalle!.EjecutandoPor);
            Assert.NotNull(detalle.LeaseHasta);

            // Y la lista de todas también expone el claim.
            var todas = await repo.GetAllInterfacesAsync();
            Assert.Equal("inst-A", Assert.Single(todas, i => i.InterfaceID == ocupada).EjecutandoPor);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task ReclamarPorId_DisparoManualNoDuplicaCorrida()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = PlainConnString(dbPath);
            int id;
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                id = InsertInterface(conn, "iface-manual", proximaEjecucion: null);
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            Assert.True(await repo.ReclamarInterfaceAsync(id, "inst-A", leaseSegundos: 300));
            // El dueño tampoco puede tomarla dos veces mientras tiene el lease vigente.
            Assert.False(await repo.ReclamarInterfaceAsync(id, "inst-A", leaseSegundos: 300));
            Assert.False(await repo.ReclamarInterfaceAsync(id, "inst-B", leaseSegundos: 300));

            // Ejecución por id inexistente o inactiva: no reserva nada.
            Assert.False(await repo.ReclamarInterfaceAsync(9999, "inst-A", leaseSegundos: 300));

            VencerLease(cs, id);
            Assert.True(await repo.ReclamarInterfaceAsync(id, "inst-B", leaseSegundos: 300));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task NoSeReclama_LoFuturoLoInactivoOLoFueraDeVentana()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var cs = PlainConnString(dbPath);

            // Ventana horaria que garantiza no incluir la hora actual: [ahora+2h, ahora+3h].
            var ahora = DateTime.Now;
            var desde = ahora.AddHours(2).ToString("HH:mm:ss");
            var hasta = ahora.AddHours(3).ToString("HH:mm:ss");

            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                InsertInterface(conn, "iface-futura", "datetime('now','+1 hour')");
                InsertInterface(conn, "iface-inactiva", "datetime('now','-1 hour')", activa: false);
                InsertInterface(conn, "iface-fuera-ventana", "datetime('now','-1 hour')",
                    horaInicio: desde, horaFin: hasta);
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);
            Assert.Null(await repo.ReclamarInterfacePendienteAsync("inst-A", leaseSegundos: 300));
            Assert.Empty(await repo.GetInterfacesPendientesAsync());

            // La misma interfaz, con ventana que sí incluye el momento actual: reclammable.
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                TestDb.Exec(conn,
                    @"UPDATE Config_Interfaces
                      SET HoraInicio = NULL, HoraFinPermitida = NULL
                      WHERE NombreInterface = 'iface-fuera-ventana';");
            }
            SqliteConnection.ClearAllPools();

            var tomados = await repo.GetInterfacesPendientesAsync();
            Assert.Equal("iface-fuera-ventana", Assert.Single(tomados).NombreInterface);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }
}
