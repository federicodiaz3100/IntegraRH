using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;
using IntegraRH.Data.Repositories;
using IntegraRH.Data.Security;
using Xunit;

namespace IntegraRH.Data.Tests;

public sealed class MaestrosMigrationTests : IDisposable
{
    readonly string path = TestDb.NewTempDbPath();
    string Cs => new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
    static readonly string[] Routes = ["/api/countries", "/api/address-types", "/api/relationship-types", "/api/document-types",
        "/api/nationalities", "/api/marital-status", "/api/states/3", "/api/cities/3"];
    static string Script => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "migrate_maestros_demanda.sql"));
    static string Snapshot(SqliteConnection db) => JsonSerializer.Serialize(new[] {
        db.Query("SELECT * FROM Config_Interfaces ORDER BY InterfaceID"),
        db.Query("SELECT * FROM Config_InterfaceSteps ORDER BY StepID"),
        db.Query("SELECT * FROM Config_Endpoints ORDER BY EndpointID"),
        db.Query("SELECT * FROM Config_FieldMappings ORDER BY MappingID") });

    async Task<SqliteConnection> Preparar()
    {
        SqlCipherProvider.Init();
        using (var schema = new SqliteConnection(Cs))
        {
            schema.Open();
            schema.Execute(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "schema_sqlite.sql")));
        }
        await new SqliteRepository(Cs).EnsureSchemaAsync();
        var db = new SqliteConnection(Cs); db.Open();
        db.Execute("""
            INSERT INTO Config_Authentication (AuthID,SistemaOrigen,TipoAuth) VALUES (70,'Prueba','BASIC');
            INSERT INTO Config_Interfaces (InterfaceID,NombreInterface,EsActivo) VALUES (80,'CATALOGO Estados Civiles (Visma)',0),(81,'Sonda preservada',0);
            INSERT INTO Config_Endpoints (EndpointID,SistemaOrigen,NombreEndpoint,URL_Base,RutaEndpoint)
              VALUES (500,'SAP SuccessFactors','SSFF PerPersonal maritalStatusNav (catalogo)','https://example.invalid','/diagnostico');
            INSERT INTO Config_InterfaceSteps (InterfaceID,OrdenPaso,TipoPaso,EndpointID_Inbound) VALUES (80,2,'INBOUND_API',500);
            """);
        for (int i = 0; i < Routes.Length; i++)
        {
            db.Execute("""
                INSERT INTO Config_Endpoints (EndpointID,SistemaOrigen,AuthID,NombreEndpoint,URL_Base,RutaEndpoint,TablaStagingDestino,JSONPath_NodosDatos)
                  VALUES (@id,'Prueba',70,@ruta,'https://example.invalid',@ruta,@tabla,@nodo);
                INSERT INTO Config_FieldMappings (EndpointID,JSON_Path,ColumnaStaging,NombreCampoDestino,EsClaveNegocio)
                  VALUES (@id,'$.id','Value001','id',@clave);
                """, new { id = 600 + i, ruta = Routes[i], tabla = i < 6 ? "Staging_Catalogo" : "Staging_GenericData",
                    nodo = i == 4 ? "$.paginatedList" : "$", clave = i < 6 ? 1 : 0 });
        }
        db.Execute("""
            INSERT INTO Config_InterfaceSteps (InterfaceID,OrdenPaso,TipoPaso,EndpointID_Inbound,TenantId)
              VALUES (80,1,'INBOUND_API',605,'3710'),(80,3,'INBOUND_API',603,'3710'),(80,4,'INBOUND_API',600,'3710'),(81,1,'INBOUND_API',606,'3710');
            """);
        return db;
    }

    [Fact]
    public async Task Migracion_ClavesNaturales_Idempotente_ConservaSondasYMappings()
    {
        using var db = await Preparar();
        var sonda = JsonSerializer.Serialize(db.Query("SELECT * FROM Config_InterfaceSteps WHERE InterfaceID=81"));
        db.Execute("BEGIN IMMEDIATE;" + Script + "COMMIT;");
        var primera = Snapshot(db);
        db.Execute("BEGIN IMMEDIATE;" + Script + "COMMIT;");
        Assert.Equal(primera, Snapshot(db));
        Assert.Equal(sonda, JsonSerializer.Serialize(db.Query("SELECT * FROM Config_InterfaceSteps WHERE InterfaceID=81")));
        Assert.Equal(0, db.ExecuteScalar<int>("SELECT EsActivo FROM Config_InterfaceSteps WHERE InterfaceID=80 AND EndpointID_Inbound=500"));
        Assert.Equal(8, db.ExecuteScalar<int>("SELECT COUNT(*) FROM Config_InterfaceSteps WHERE InterfaceID<>81 AND EsActivo=1"));
        Assert.Equal(0, db.ExecuteScalar<int>("SELECT COUNT(*) FROM Config_Interfaces WHERE EsActivo=1"));
        Assert.Equal(2, db.ExecuteScalar<int>("SELECT COUNT(*) FROM Config_Interfaces WHERE IntervaloTiempo=525600 AND ProximaEjecucion='2099-01-01 00:00:00'"));
        Assert.Equal(0, db.ExecuteScalar<int>("SELECT PaginaInicial FROM Config_Endpoints WHERE EndpointID=604"));
        Assert.Equal(0, db.ExecuteScalar<int>("SELECT COUNT(*) FROM Config_TransformMappings"));
        Assert.Equal("ok", db.ExecuteScalar<string>("PRAGMA integrity_check"));
    }

    [Theory]
    [InlineData("ambiguo")]
    [InlineData("filtro")]
    [InlineData("tenant")]
    [InlineData("salida")]
    [InlineData("clave")]
    [InlineData("agenda-pendiente")]
    [InlineData("lease")]
    [InlineData("geografia-invalida")]
    public async Task Migracion_PrecondicionInvalida_RollbackCompleto(string caso)
    {
        using var db = await Preparar();
        db.Execute(caso switch
        {
            "ambiguo" => "UPDATE Config_Endpoints SET RutaEndpoint='/api/countries' WHERE EndpointID=601;",
            "filtro" => "INSERT INTO Config_EndpointParams (EndpointID,NombreParametro,ValorParametro) VALUES (600,'id','1');",
            "tenant" => "UPDATE Config_InterfaceSteps SET TenantId='otro' WHERE InterfaceID=80 AND EndpointID_Inbound=600;",
            "salida" => "UPDATE Config_InterfaceSteps SET EndpointID_Outbound=600 WHERE InterfaceID=80;",
            "clave" => "UPDATE Config_FieldMappings SET EsClaveNegocio=0 WHERE EndpointID=600;",
            "agenda-pendiente" => "UPDATE Config_Interfaces SET ParametrosEjecucion='{}' WHERE InterfaceID=80;",
            "lease" => "UPDATE Config_Interfaces SET EjecutandoPor='prueba' WHERE InterfaceID=81;",
            _ => "INSERT INTO Config_Interfaces (InterfaceID,NombreInterface) VALUES (90,'CATALOGO Geografía Argentina (Visma)'); INSERT INTO Config_InterfaceSteps (InterfaceID,OrdenPaso,TipoPaso,EndpointID_Outbound) VALUES (90,1,'OUTBOUND_API',600);"
        });
        var antes = Snapshot(db);
        var ex = Assert.Throws<SqliteException>(() => db.Execute("BEGIN IMMEDIATE;" + Script + "COMMIT;"));
        Assert.Contains("Precondición de maestros", ex.Message);
        Assert.Equal(antes, Snapshot(db));
        Assert.Equal(0, db.ExecuteScalar<int>("SELECT COUNT(*) FROM sqlite_temp_master WHERE name LIKE '_maestros%';"));
    }

    public void Dispose() => TestDb.CleanupDb(path);
}
