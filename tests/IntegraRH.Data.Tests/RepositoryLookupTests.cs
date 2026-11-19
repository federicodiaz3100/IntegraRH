using Microsoft.Data.Sqlite;
using IntegraRH.Data.Repositories;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Verifica que GetAuthBySistemaOrigenAsync devuelve el objeto COMPLETO por SistemaOrigen,
/// idéntico en forma a GetAuthByIdAnyAsync (incl. EsActivo real y Params).
/// </summary>
public sealed class RepositoryLookupTests
{
    private static string PlainConnString(string dbPath) =>
        new SqliteConnectionStringBuilder
        {
            DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString();

    [Fact]
    public async Task GetAuthBySistemaOrigen_DevuelveObjetoCompleto()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, new[]
            {
                ("SAP_SF_SBX", "BASIC", (string?)"sap-user", true),
                ("GeoVictoria_CL", "OAUTH_CLIENT_CRED", (string?)null, false),
            });

            // Agregar un Param activo y uno inactivo al primer sistema (AuthID=1).
            var cs = PlainConnString(dbPath);
            using (var conn = new SqliteConnection(cs))
            {
                conn.Open();
                TestDb.Exec(conn,
                    "INSERT INTO Config_AuthParams (AuthID, ParamNombre, ParamValor, EsActivo) VALUES (1, 'RefreshToken', 'rt-123', 1);");
                TestDb.Exec(conn,
                    "INSERT INTO Config_AuthParams (AuthID, ParamNombre, ParamValor, EsActivo) VALUES (1, 'Viejo', 'x', 0);");
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteRepository(cs);

            var sap = await repo.GetAuthBySistemaOrigenAsync("SAP_SF_SBX");
            Assert.NotNull(sap);
            Assert.Equal(1, sap!.AuthID);
            Assert.Equal("SAP_SF_SBX", sap.SistemaOrigen);
            Assert.Equal("sap-user", sap.Username);
            Assert.True(sap.EsActivo);
            Assert.Equal("rt-123", sap.Params["RefreshToken"]);
            Assert.False(sap.Params.ContainsKey("Viejo")); // solo params activos

            var geo = await repo.GetAuthBySistemaOrigenAsync("GeoVictoria_CL");
            Assert.NotNull(geo);
            Assert.False(geo!.EsActivo); // EsActivo real preservado (inactiva)

            var noExiste = await repo.GetAuthBySistemaOrigenAsync("NO_EXISTE");
            Assert.Null(noExiste);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }
}
