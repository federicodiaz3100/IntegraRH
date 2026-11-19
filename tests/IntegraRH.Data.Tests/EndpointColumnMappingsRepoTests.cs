using Microsoft.Data.Sqlite;
using IntegraRH.Core.Models;
using IntegraRH.Data.Repositories;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Ciclo de vida de Config_EndpointColumnMappings en el repositorio: SaveEndpointAsync los
/// reemplaza (borrado físico + reinserción, ignorando filas vacías y asignando Orden secuencial),
/// GetEndpointAsync expone solo los activos y GetEndpointByIdAnyAsync todos (la UI edita inactivos).
/// </summary>
public sealed class EndpointColumnMappingsRepoTests
{
    private static string PlainConnString(string dbPath) =>
        new SqliteConnectionStringBuilder
        {
            DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString();

    private static ConfigEndpoint NuevoEndpoint() => new()
    {
        SistemaOrigen = "RRHH",
        NombreEndpoint = "Export_Empleados_BD",
        URL_Base = "sqlserver://MISEQ/IntegraRHDemo",
        RutaEndpoint = "",
        Params = new() { new() { NombreParametro = "TargetTable", ValorParametro = "dbo.Empleados" } },
        ColumnMappings = new()
        {
            new() { RutaJSON = "idem",     NombreColumna = "EmployeeID", TipoDato = "INT",  EsClave = true },
            new() { RutaJSON = "nom",      NombreColumna = "Nombre",     TipoDato = "TEXT" },
            new() { RutaJSON = "  ",       NombreColumna = "Ignorada" },   // vacía → se descarta
            new() { RutaJSON = "sal",      NombreColumna = "Sueldo",     TipoDato = "DECIMAL" },
        },
    };

    [Fact]
    public async Task Save_Y_Readers_PersistenYFiltranColumnMappings()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var repo = new SqliteRepository(PlainConnString(dbPath));

            var id = await repo.SaveEndpointAsync(NuevoEndpoint());

            // GetEndpointAsync (ruta del Engine): 3 mapeos válidos, en orden de inserción
            var ep = await repo.GetEndpointAsync(id);
            Assert.NotNull(ep);
            Assert.Equal(3, ep!.ColumnMappings.Count);
            Assert.Equal(new[] { "EmployeeID", "Nombre", "Sueldo" },
                ep.ColumnMappings.Select(m => m.NombreColumna));
            Assert.Equal(new[] { 1, 2, 3 }, ep.ColumnMappings.Select(m => m.Orden));
            Assert.True(ep.ColumnMappings.First(m => m.NombreColumna == "EmployeeID").EsClave);
            Assert.Equal("DECIMAL", ep.ColumnMappings.Last(m => m.NombreColumna == "Sueldo").TipoDato);

            // Marcar una fila inactiva por SQL directo: GetEndpointAsync la oculta, AnyAsync la muestra
            using (var conn = new SqliteConnection(PlainConnString(dbPath)))
            {
                conn.Open();
                TestDb.Exec(conn,
                    "UPDATE Config_EndpointColumnMappings SET EsActivo = 0 WHERE EndpointID = $id AND NombreColumna = 'Nombre'",
                    ("$id", id));
            }
            SqliteConnection.ClearAllPools();

            var activo = await repo.GetEndpointAsync(id);
            Assert.Equal(2, activo!.ColumnMappings.Count);
            var todos = await repo.GetEndpointByIdAnyAsync(id);
            Assert.Equal(3, todos!.ColumnMappings.Count);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task SaveReemplazado_NoDejaFilasHuerfanas()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var repo = new SqliteRepository(PlainConnString(dbPath));

            var id = await repo.SaveEndpointAsync(NuevoEndpoint());

            // Segundo guardado con un solo mapeo: el reemplazo físico no debe acumular filas
            var ep2 = await repo.GetEndpointByIdAnyAsync(id);
            ep2!.ColumnMappings = new() { new() { RutaJSON = "idem", NombreColumna = "EmployeeID", TipoDato = "INT", EsClave = true } };
            await repo.SaveEndpointAsync(ep2);

            var despues = await repo.GetEndpointByIdAnyAsync(id);
            Assert.Single(despues!.ColumnMappings);
            Assert.Equal("EmployeeID", despues.ColumnMappings[0].NombreColumna);

            using var conn = new SqliteConnection(PlainConnString(dbPath));
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM Config_EndpointColumnMappings WHERE EndpointID = $id";
            cmd.Parameters.AddWithValue("$id", id);
            Assert.Equal(1L, (long)cmd.ExecuteScalar()!);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }
}
