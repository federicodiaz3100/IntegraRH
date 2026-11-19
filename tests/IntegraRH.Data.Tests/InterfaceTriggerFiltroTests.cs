using Microsoft.Data.Sqlite;
using IntegraRH.Core.Models;
using IntegraRH.Data.Repositories;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Persistencia del filtro por paso (Config_InterfaceSteps.Filtro) y encolamiento
/// manual (TriggerInterfaceAsync): solo interfaces activas pasan a ejecución
/// inmediata (ProximaEjecucion NULL); las inactivas o inexistentes devuelven false.
/// </summary>
public sealed class InterfaceTriggerFiltroTests : IDisposable
{
    private readonly string _dbPath;
    private readonly string _cs;
    private readonly SqliteRepository _repo;

    public InterfaceTriggerFiltroTests()
    {
        _dbPath = TestDb.NewTempDbPath();
        TestDb.CreatePlain(_dbPath, interfaces: 1, endpoints: 1);
        _cs = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString();
        _repo = new SqliteRepository(_cs);
    }

    public void Dispose() => TestDb.CleanupDb(_dbPath);

    private void Ejecutar(string sql)
    {
        using var conn = new SqliteConnection(_cs);
        conn.Open();
        TestDb.Exec(conn, sql);
    }

    [Fact]
    public async Task SaveInterfaceSteps_PersisteaFiltro_LoRecupera()
    {
        var steps = new List<ConfigInterfaceStep>
        {
            new() { InterfaceID = 1, OrdenPaso = 1, TipoPasoRaw = "INBOUND_API",
                    EndpointID_Inbound = 1, ModoIncremental = true },
            new() { InterfaceID = 1, OrdenPaso = 2, TipoPasoRaw = "CONSOLIDATE_TRANSFORM",
                    TransformHandler = "StagingToJson", Filtro = "GroupDescription ~= Chofer; Type != Salida" },
        };
        await _repo.SaveInterfaceStepsAsync(1, steps);

        var leidos = (await _repo.GetAllInterfacesAsync())
            .First(i => i.InterfaceID == 1).Steps.OrderBy(s => s.OrdenPaso).ToList();

        Assert.Null(leidos[0].Filtro);                                        // paso sin filtro
        Assert.Equal("GroupDescription ~= Chofer; Type != Salida", leidos[1].Filtro); // round-trip exacto
    }

    [Fact]
    public async Task SaveInterfaceSteps_ConservaReconciliacionPorEntidad_YNullHistorico()
    {
        int?[] asociaciones = { 3, 4, 5, 6, null };
        var steps = asociaciones.Select((id, index) => new ConfigInterfaceStep
        {
            InterfaceID = 1, OrdenPaso = index + 1,
            TipoPasoRaw = "CONSOLIDATE_TRANSFORM", TransformHandler = "Reconcile",
            ReconciliacionID = id, Filtro = "personIdExternal={{param:empleado}}",
            TenantId = "tenant-prueba", EsActivo = index != 1
        }).ToList();

        await _repo.SaveInterfaceStepsAsync(1, steps);
        var leidos = (await _repo.GetAllInterfacesAsync()).Single(i => i.InterfaceID == 1).Steps;

        Assert.Equal(asociaciones, leidos.Select(s => s.ReconciliacionID).ToArray());
        Assert.All(leidos, s => Assert.Equal("personIdExternal={{param:empleado}}", s.Filtro));
        Assert.All(leidos, s => Assert.Equal("tenant-prueba", s.TenantId));
        Assert.False(leidos[1].EsActivo);

        // Un segundo guardado con pasos leídos no debe perder ninguna asociación.
        await _repo.SaveInterfaceStepsAsync(1, leidos);
        var releidos = (await _repo.GetAllInterfacesAsync()).Single(i => i.InterfaceID == 1).Steps;
        Assert.Equal(asociaciones, releidos.Select(s => s.ReconciliacionID).ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveInterfaceSteps_ToggleConservaTodasLasReconciliaciones(bool activo)
    {
        // Mismo recorrido que el toggle del detalle: leer, cambiar estado y guardar la lista.
        Ejecutar(@"INSERT INTO Config_InterfaceSteps
            (InterfaceID, OrdenPaso, TipoPaso, TransformHandler, ReconciliacionID, EsActivo)
            VALUES (1,1,'CONSOLIDATE_TRANSFORM','Reconcile',3,1),
                   (1,2,'CONSOLIDATE_TRANSFORM','Reconcile',4,1),
                   (1,3,'CONSOLIDATE_TRANSFORM','Reconcile',5,1),
                   (1,4,'CONSOLIDATE_TRANSFORM','Reconcile',6,1),
                   (1,5,'CONSOLIDATE_TRANSFORM','StagingToJson',NULL,1);");
        var steps = (await _repo.GetAllInterfacesAsync()).Single(i => i.InterfaceID == 1).Steps;
        steps[1].EsActivo = !activo;
        await _repo.SaveInterfaceStepsAsync(1, steps);
        steps = (await _repo.GetAllInterfacesAsync()).Single(i => i.InterfaceID == 1).Steps;
        steps[1].EsActivo = activo;
        await _repo.SaveInterfaceStepsAsync(1, steps);

        var leidos = (await _repo.GetAllInterfacesAsync()).Single(i => i.InterfaceID == 1).Steps;
        Assert.Equal(new int?[] { 3, 4, 5, 6, null }, leidos.Select(s => s.ReconciliacionID).ToArray());
        Assert.Equal(activo, leidos[1].EsActivo);
        Assert.All(leidos.Where((_, index) => index != 1), s => Assert.True(s.EsActivo));
    }

    [Fact]
    public async Task SaveInterfaceSteps_PermiteCambiarYQuitarReconciliacionExplicitamente()
    {
        Ejecutar(@"INSERT INTO Config_InterfaceSteps
            (InterfaceID, OrdenPaso, TipoPaso, TransformHandler, ReconciliacionID)
            VALUES (1,1,'CONSOLIDATE_TRANSFORM','Reconcile',3),
                   (1,2,'CONSOLIDATE_TRANSFORM','Reconcile',4);");
        var steps = (await _repo.GetAllInterfacesAsync()).Single(i => i.InterfaceID == 1).Steps;
        steps[0].ReconciliacionID = 6;
        steps[1].ReconciliacionID = null;

        await _repo.SaveInterfaceStepsAsync(1, steps);

        var leidos = (await _repo.GetAllInterfacesAsync()).Single(i => i.InterfaceID == 1).Steps;
        Assert.Equal(6, leidos[0].ReconciliacionID);
        Assert.Null(leidos[1].ReconciliacionID);
    }

    [Fact]
    public async Task TriggerInterfaceActiva_DejaProximaEjecucionEnNULL_YDevuelveTrue()
    {
        // Programada dentro de una hora: el trigger debe anular la espera
        Ejecutar("UPDATE Config_Interfaces SET EsActivo=1, ProximaEjecucion = datetime('now','+1 hour') " +
                 "WHERE InterfaceID=1");

        var ok = await _repo.TriggerInterfaceAsync(1);
        Assert.True(ok);

        using var conn = new SqliteConnection(_cs);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT ProximaEjecucion IS NULL FROM Config_Interfaces WHERE InterfaceID=1";
        Assert.Equal(1L, Convert.ToInt64(cmd.ExecuteScalar()));
    }

    [Fact]
    public async Task TriggerInterfaceInactiva_DevuelveFalse_NoEncola()
    {
        Ejecutar("UPDATE Config_Interfaces SET EsActivo=0, ProximaEjecucion = datetime('now','+1 hour') " +
                 "WHERE InterfaceID=1");

        Assert.False(await _repo.TriggerInterfaceAsync(1));

        using var conn = new SqliteConnection(_cs);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT ProximaEjecucion IS NULL FROM Config_Interfaces WHERE InterfaceID=1";
        Assert.Equal(0L, Convert.ToInt64(cmd.ExecuteScalar())); // sigue programada, no encolada
    }

    [Fact]
    public async Task TriggerInterfaceInexistente_DevuelveFalse()
    {
        Assert.False(await _repo.TriggerInterfaceAsync(9999));
    }

    // ── Parámetros de corrida a demanda ({{param:clave}}) ────────────────────

    private string? LeerScratch()
    {
        using var conn = new SqliteConnection(_cs);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT ParametrosEjecucion FROM Config_Interfaces WHERE InterfaceID=1";
        return cmd.ExecuteScalar() as string;
    }

    [Fact]
    public async Task TriggerConParametros_GuardaJSON_Y_ConsumeLosDevuelveYLosLimpia()
    {
        var p = new Dictionary<string, string> { ["empleado"] = "103310" };
        Assert.True(await _repo.TriggerInterfaceAsync(1, p));

        // scratch con el JSON y disparo en cola (ProximaEjecucion NULL)
        var json = LeerScratch();
        Assert.NotNull(json);
        Assert.Contains("empleado", json);
        Assert.Contains("103310", json);

        var consumido = await _repo.ConsumeParametrosEjecucionAsync(1);
        Assert.NotNull(consumido);
        var map = System.Text.Json.JsonSerializer
            .Deserialize<Dictionary<string, string>>(consumido!);
        Assert.Equal("103310", map!["empleado"]);

        // segunda lectura: ya limpio (efímero)
        Assert.Null(await _repo.ConsumeParametrosEjecucionAsync(1));
        Assert.Null(LeerScratch());
    }

    [Fact]
    public async Task TriggerSinParametros_NoHeredaScratchPrevio()
    {
        // deja un valor rancio y dispara sin parámetros → debe quedar NULL
        Ejecutar("UPDATE Config_Interfaces SET ParametrosEjecucion = '{\"k\":\"v\"}' WHERE InterfaceID=1");

        Assert.True(await _repo.TriggerInterfaceAsync(1));

        Assert.Null(LeerScratch());
        Assert.Null(await _repo.ConsumeParametrosEjecucionAsync(1));
    }

    [Fact]
    public async Task TriggerInactivaConParametros_DevuelveFalse_NoEscribe()
    {
        Ejecutar("UPDATE Config_Interfaces SET EsActivo=0 WHERE InterfaceID=1");

        var p = new Dictionary<string, string> { ["empleado"] = "103310" };
        Assert.False(await _repo.TriggerInterfaceAsync(1, p));
        Assert.Null(LeerScratch());
    }

    [Fact]
    public async Task GetParametrosInterfaz_DescubreClavesDistinct_IgnoraPasosInactivos()
    {
        // endpoint 1 referencia {{param:empleado}} en su URL; {{param:clave}} en el override de body del paso
        Ejecutar("UPDATE Config_Endpoints SET RutaEndpoint = '$filter=x eq ''{{param:empleado}}''' WHERE EndpointID=1");
        var steps = new List<ConfigInterfaceStep>
        {
            new() { InterfaceID = 1, OrdenPaso = 1, TipoPasoRaw = "INBOUND_API",
                    EndpointID_Inbound = 1, BodyTemplate = "\"k\":\"{{param:clave}}\"", EsActivo = true },
            // paso inactivo con otra clave: no debe aparecer
            new() { InterfaceID = 1, OrdenPaso = 2, TipoPasoRaw = "INBOUND_API",
                    EndpointID_Inbound = 1, BodyTemplate = "\"z\":\"{{param:noDebeSalir}}\"", EsActivo = false },
        };
        await _repo.SaveInterfaceStepsAsync(1, steps);

        var claves = await _repo.GetParametrosInterfazAsync(1);

        Assert.Equal(new[] { "clave", "empleado" }, claves);
        Assert.DoesNotContain("noDebeSalir", claves);
    }
}
