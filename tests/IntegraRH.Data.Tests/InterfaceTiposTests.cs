using Dapper;
using Microsoft.Data.Sqlite;
using IntegraRH.Core.Models;
using IntegraRH.Data.Repositories;
using IntegraRH.Data.Security;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Fase 1 — Clasificación de interfaces por tipo (<c>Config_InterfaceTipos</c> +
/// <c>Config_Interfaces.TipoInterfaceID</c>). Principio rector del diseño: el motor ramifica
/// sobre los FLAGS de capacidad (datos), nunca sobre el Codigo/Nombre del tipo. Estos tests
/// fijan: (1) la semilla canónica de los 5 tipos con sus flags; (2) el round-trip de
/// TipoInterfaceID al guardar/cargar una interfaz con el Tipo resuelto (los flags que lee el
/// motor); (3) que <see cref="SqliteRepository.GetAllInterfacesAsync"/> trae el id SIN JOIN
/// (la UI lo resuelve en memoria); y (4) la migración idempotente de
/// <see cref="SqliteRepository.EnsureSchemaAsync"/> sobre una base legacy (agrega la columna y
/// siembra el diccionario sin duplicar).
/// </summary>
public sealed class InterfaceTiposTests : IDisposable
{
    readonly string _path = TestDb.NewTempDbPath();
    readonly string _cs;
    readonly SqliteRepository _repo;

    public InterfaceTiposTests()
    {
        SqlCipherProvider.Init();
        _cs = new SqliteConnectionStringBuilder { DataSource = _path, Pooling = false }.ToString();
        _repo = new SqliteRepository(_cs);
    }

    SqliteConnection Open() { var c = new SqliteConnection(_cs); c.Open(); return c; }

    /// <summary>Aplica el schema canónico (incluye la semilla de Config_InterfaceTipos).</summary>
    void AplicarSchemaCanonico()
    {
        using var conn = Open();
        conn.Execute(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "schema_sqlite.sql")));
    }

    public void Dispose() => TestDb.CleanupDb(_path);

    [Fact]
    public async Task GetInterfaceTiposAsync_DevuelveLos5TiposSembrados_ConSusFlags()
    {
        AplicarSchemaCanonico();

        var tipos = await _repo.GetInterfaceTiposAsync();

        Assert.Equal(5, tipos.Count);
        ConfigInterfaceTipo PorCodigo(string c) => tipos.Single(t => t.Codigo == c);

        // PRODUCTIVA: escribe en destino y exige resguardo antes de una corrida REAL.
        var productiva = PorCodigo("PRODUCTIVA");
        Assert.True(productiva.RequiereResguardoReal);
        Assert.False(productiva.SoloLectura);
        Assert.False(productiva.EsSistema);
        Assert.False(productiva.ModoCatalogo);

        // SONDA: sólo lectura + sistema (fuera de KPIs productivos y del resguardo-real).
        var sonda = PorCodigo("SONDA");
        Assert.True(sonda.SoloLectura);
        Assert.True(sonda.EsSistema);
        Assert.False(sonda.RequiereResguardoReal);

        // CATALOGO: sólo lectura + modo catálogo, pero NO es sistema (captura productiva de referencia).
        var catalogo = PorCodigo("CATALOGO");
        Assert.True(catalogo.SoloLectura);
        Assert.True(catalogo.ModoCatalogo);
        Assert.False(catalogo.EsSistema);
        Assert.False(catalogo.RequiereResguardoReal);

        // TENANT y TEST: de sistema.
        Assert.True(PorCodigo("TENANT").EsSistema);
        Assert.True(PorCodigo("TEST").EsSistema);
    }

    [Fact]
    public async Task SaveInterface_RoundTripTipoInterfaceID_Y_ResuelveTipoConFlags()
    {
        AplicarSchemaCanonico();
        var catalogo = (await _repo.GetInterfaceTiposAsync()).Single(t => t.Codigo == "CATALOGO");

        var id = await _repo.SaveInterfaceAsync(new ConfigInterface
        {
            NombreInterface  = "CATALOGO RoundTrip",
            TipoUnidadTiempo = "HORAS",
            IntervaloTiempo  = 1,
            EsActivo         = true,
            TipoInterfaceID  = catalogo.TipoInterfaceID,
        });

        // GetInterfaceAsync (path del motor) resuelve el Tipo con sus flags de capacidad.
        var cargada = await _repo.GetInterfaceAsync(id);
        Assert.NotNull(cargada);
        Assert.Equal(catalogo.TipoInterfaceID, cargada!.TipoInterfaceID);
        Assert.NotNull(cargada.Tipo);
        Assert.Equal("CATALOGO", cargada.Tipo!.Codigo);
        Assert.True(cargada.Tipo.SoloLectura);
        Assert.True(cargada.Tipo.ModoCatalogo);
        Assert.False(cargada.Tipo.RequiereResguardoReal);
    }

    [Fact]
    public async Task GetAllInterfacesAsync_TraeTipoInterfaceID_SinJoin()
    {
        AplicarSchemaCanonico();
        var productiva = (await _repo.GetInterfaceTiposAsync()).Single(t => t.Codigo == "PRODUCTIVA");
        var id = await _repo.SaveInterfaceAsync(new ConfigInterface
        {
            NombreInterface  = "PRODUCTIVA Listado",
            TipoUnidadTiempo = "HORAS",
            IntervaloTiempo  = 1,
            EsActivo         = true,
            TipoInterfaceID  = productiva.TipoInterfaceID,
        });

        var todas = await _repo.GetAllInterfacesAsync();
        var fila = todas.Single(i => i.InterfaceID == id);
        // El listado trae el id (para resolver en memoria contra el diccionario en la UI) pero
        // NO hace JOIN: Tipo queda null a propósito (evita N+1 y ambigüedad de Descripcion).
        Assert.Equal(productiva.TipoInterfaceID, fila.TipoInterfaceID);
        Assert.Null(fila.Tipo);
    }

    [Fact]
    public async Task InterfazSinClasificar_TieneTipoInterfaceIDNull()
    {
        AplicarSchemaCanonico();
        var id = await _repo.SaveInterfaceAsync(new ConfigInterface
        {
            NombreInterface  = "SIN CLASIFICAR",
            TipoUnidadTiempo = "HORAS",
            IntervaloTiempo  = 1,
            EsActivo         = true,
            // TipoInterfaceID omitido => null (sin clasificar).
        });

        var cargada = await _repo.GetInterfaceAsync(id);
        Assert.Null(cargada!.TipoInterfaceID);
        Assert.Null(cargada.Tipo);
    }

    [Theory]
    [InlineData(false, false, false, false, true)]
    [InlineData(false, false, true, true, false)]
    [InlineData(true, false, false, true, false)]
    [InlineData(false, true, false, false, false)]
    public void Capacidades_SeCombinanPorFlags_NoPorNombre(
        bool soloLectura, bool sistema, bool catalogo, bool lecturaEsperada, bool resguardoEsperado)
    {
        var tipo = new ConfigInterfaceTipo { Codigo = "PERSONALIZADO", SoloLectura = soloLectura,
            EsSistema = sistema, ModoCatalogo = catalogo, RequiereResguardoReal = true };
        Assert.Equal(lecturaEsperada, tipo.EsSoloLectura);
        Assert.Equal(resguardoEsperado, tipo.ExigeResguardoReal);
    }

    [Fact]
    public async Task Estadisticas_ExcluyenSistemaPorFlag_YLogsConservanHistorialCompleto()
    {
        AplicarSchemaCanonico();
        using var conn = Open();
        conn.Execute("""
            INSERT INTO Config_InterfaceTipos (TipoInterfaceID,Codigo,Nombre,EsSistema)
            VALUES (90,'PERSONALIZADO','Sin prefijo reservado',1);
            INSERT INTO Config_Interfaces (InterfaceID,NombreInterface,TipoInterfaceID)
            VALUES (1,'Negocio',1),(2,'Auxiliar',90),(3,'Sin clasificar',NULL),(4,'Referencia',5);
            INSERT INTO Log_ExecutionBatches (InterfaceID,SistemaOrigen,NombreInterface,Estado)
            SELECT InterfaceID,'TEST',NombreInterface,'COMPLETADO' FROM Config_Interfaces;
            """);
        var estadisticas = await _repo.GetEstadisticasAsync();
        Assert.Equal(new[] { 1, 3, 4 }, estadisticas.Select(s => s.InterfaceID).OrderBy(i => i));
        Assert.Equal(3, (await _repo.GetDashboardCountsAsync()).LotesHoy);
        Assert.Equal(4, (await _repo.GetBatchesAsync()).Count);
        Assert.Equal(new[] { 1, 3, 4 }, (await _repo.GetBatchesAsync(excluirSyncTenants: true))
            .Select(b => b.InterfaceID!.Value).OrderBy(i => i));
    }

    [Fact]
    public async Task EnsureSchema_SobreBaseLegacy_AgregaTipoInterfaceID_Y_SiembraTipos()
    {
        // Base "legacy": Config_Interfaces SIN la columna TipoInterfaceID y SIN Config_InterfaceTipos,
        // con el conjunto mínimo de tablas que EnsureSchemaAsync necesita (mismo set que el test de
        // renombrado de columna en SchemaCanonicalTests). La migración debe ser idempotente.
        using (var conn = Open())
        {
            conn.Execute(
                "CREATE TABLE Config_Authentication (AuthID INTEGER PRIMARY KEY);" +
                "CREATE TABLE Config_Endpoints (EndpointID INTEGER PRIMARY KEY);" +
                "CREATE TABLE Config_InterfaceSteps (StepID INTEGER PRIMARY KEY);" +
                "CREATE TABLE Log_ExecutionBatches (BatchID INTEGER PRIMARY KEY);" +
                "CREATE TABLE Log_ExecutionSteps (StepLogID INTEGER PRIMARY KEY);" +
                "CREATE TABLE Log_PaginacionInbound (PaginaID INTEGER PRIMARY KEY);" +
                "CREATE TABLE Config_Interfaces (InterfaceID INTEGER PRIMARY KEY, NombreInterface TEXT NOT NULL);" +
                "INSERT INTO Config_Interfaces (InterfaceID, NombreInterface) VALUES (1,'iface-legacy');");
        }
        SqliteConnection.ClearAllPools();

        await _repo.EnsureSchemaAsync();

        using (var check = Open())
        {
            // La columna nueva existe en la tabla pre-existente.
            var cols = (await check.QueryAsync<string>(
                "SELECT name FROM pragma_table_info('Config_Interfaces');")).ToList();
            Assert.Contains("TipoInterfaceID", cols);

            // El diccionario se sembró con los 5 tipos, en el orden canónico.
            var codigos = (await check.QueryAsync<string>(
                "SELECT Codigo FROM Config_InterfaceTipos ORDER BY TipoInterfaceID;")).ToList();
            Assert.Equal(new[] { "PRODUCTIVA", "TENANT", "TEST", "SONDA", "CATALOGO" }, codigos);

            // La fila legacy queda sin clasificar (NULL); no se pierde ni se clasifica de prepo.
            var tipo = await check.ExecuteScalarAsync<long?>(
                "SELECT TipoInterfaceID FROM Config_Interfaces WHERE InterfaceID=1;");
            Assert.Null(tipo);
        }

        // Idempotencia: re-ejecutar no duplica la semilla ni lanza.
        SqliteConnection.ClearAllPools();
        await _repo.EnsureSchemaAsync();
        using (var check2 = Open())
        {
            Assert.Equal(5, await check2.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM Config_InterfaceTipos;"));
        }
    }
}
