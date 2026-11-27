using System.Text.RegularExpressions;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Las dos copias canónicas de schema_sqlite.sql deben tener el mismo bloque del módulo de incidencias
/// (tablas, columnas, índices y seeds). Si una cambia y la otra no, esta prueba falla.
/// </summary>
public sealed class IncidenciasEsquemaCopiasTests
{
    private const string Marcador = "-- Módulo de incidencias";

    private static readonly string[] Tablas =
    {
        "Config_IncidenciaMotivos",
        "Config_IncidenciaTiposResolucion",
        "Config_IncidenciaMotivoTiposResolucion",
        "Config_IncidenciaInterfaces",
        "Log_Incidencias",
        "Log_IncidenciaEventos"
    };

    private static readonly string[] Indices =
    {
        "UX_Incidencias_Abierta",
        "IX_Incidencias_Listado",
        "IX_Incidencias_Legajo"
    };

    private static string RaizRepositorio()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "IntegraRH.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static string BloqueIncidencias(string rutaRelativa)
    {
        var ruta = Path.Combine(RaizRepositorio(), rutaRelativa);
        var texto = File.ReadAllText(ruta);
        var inicio = texto.IndexOf(Marcador, StringComparison.Ordinal);
        Assert.True(inicio >= 0, $"No se encontró el bloque de incidencias en {rutaRelativa}.");
        return Normalizar(texto[inicio..]);
    }

    private static string Normalizar(string texto) => Regex.Replace(texto, @"\s+", " ").Trim();

    [Fact]
    public void CopiasDelEsquema_TienenMismoBloqueDeIncidencias()
    {
        var migracion = BloqueIncidencias(Path.Combine("src", "IntegraRH.Data", "Migrations", "schema_sqlite.sql"));
        var database = BloqueIncidencias(Path.Combine("database", "schema_sqlite.sql"));

        Assert.Equal(migracion, database);
    }

    [Fact]
    public void CopiasDelEsquema_BloqueIncluyeTablasEIndices()
    {
        var migracion = BloqueIncidencias(Path.Combine("src", "IntegraRH.Data", "Migrations", "schema_sqlite.sql"));
        var database = BloqueIncidencias(Path.Combine("database", "schema_sqlite.sql"));

        foreach (var tabla in Tablas)
        {
            Assert.Contains($"CREATE TABLE IF NOT EXISTS {tabla} (", migracion);
            Assert.Contains($"CREATE TABLE IF NOT EXISTS {tabla} (", database);
        }

        foreach (var indice in Indices)
        {
            Assert.Contains(indice, migracion);
            Assert.Contains(indice, database);
        }
    }
}
