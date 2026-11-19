using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;
using IntegraRH.Data.Migrations;
using Xunit;

namespace IntegraRH.Data.Tests;

public sealed class F3MigrationTests
{
    // Datos sintéticos: no copian catálogos ni procedencia de bases operativas.
    static F3TestDb Preparar()
    {
        var db = new F3TestDb(); using var c = db.Open();
        c.Execute("""
            UPDATE Config_Interfaces SET NombreInterface='IF_LEGAJO' WHERE InterfaceID=11;
            UPDATE Config_Endpoints SET RutaEndpoint='/api/search-engines/employees' WHERE EndpointID=71;
            UPDATE Config_Endpoints SET RutaEndpoint='/api/basic-employees' WHERE EndpointID=84;
            UPDATE Config_Endpoints SET RutaEndpoint='/api/employee-mediator',MetodoHTTP='PUT' WHERE EndpointID=85;
            UPDATE Config_Endpoints SET RutaEndpoint='/odata/v2/PerPerson?$filter=personIdExternal%20eq%20%27{{param:empleado}}%27' WHERE EndpointID=70;
            UPDATE Config_FieldMappings SET NombreCampoDestino='countryOfBirth' WHERE EndpointID=70 AND NombreCampoDestino='country';
            INSERT INTO Config_Endpoints (EndpointID,SistemaOrigen,NombreEndpoint,URL_Base,RutaEndpoint) VALUES
              (0,'TEST','Constantes históricas','https://example.invalid','/constantes'),
              (72,'TEST','Personal','https://example.invalid','/odata/v2/PerPersonal?$filter=personIdExternal%20eq%20%27{{param:empleado}}%27'),
              (73,'TEST','Nacionalidades','https://example.invalid','/api/nationalities'),
              (74,'TEST','Países','https://example.invalid','/api/countries'),
              (75,'TEST','LEGAJO Visma Consulta Familiares','https://example.invalid','/api/employees/{{collect:71:IdEmployee@alta:84|fileNumber={{param:empleado}}}}/relatives'),
              (76,'TEST','LEGAJO Visma Consulta Domicilio','https://example.invalid','/api/addresses/{{collect:71:idPerson@alta:84|fileNumber={{param:empleado}}}}/1'),
              (77,'TEST','LEGAJO Visma Consulta Documento','https://example.invalid','/api/entity-documents?idEntity={{collect:71:idPerson@alta:84|fileNumber={{param:empleado}}}}&identityTypeId=1');
            UPDATE Config_Endpoints SET TablaStagingDestino='Staging_Catalogo' WHERE EndpointID IN (73,74);
            INSERT INTO Config_FieldMappings (EndpointID,JSON_Path,ColumnaStaging,NombreCampoDestino) VALUES
              (72,'$.nationality','Value002','nationality'),(73,'$.description','Value002','description'),(74,'$.description','Value002','description');
            INSERT INTO Config_Reconciliaciones (ReconciliacionID,InterfaceID,Nombre,EndpointID_Derecha,EndpointsIzquierda,CampoClave_Izquierda,CampoClave_Derecha)
              VALUES (90,11,'LEGAJO Empleado',71,'70,72','personIdExternal','fileNumber');
            INSERT INTO Config_ReconciliacionAcciones (ReconciliacionID,Codigo,Accion,EndpointID_Destino) VALUES (90,'C1','ENQUEUE',84),(90,'C6','ENQUEUE',84),(90,'C3','ENQUEUE',85);
            INSERT INTO Config_InterfaceSteps (InterfaceID,OrdenPaso,TipoPaso,EndpointID_Inbound,TenantId) VALUES
              (11,1,'INBOUND_API',71,'A'),(11,2,'INBOUND_API',70,NULL),(11,3,'INBOUND_API',72,NULL),(12,1,'INBOUND_API',73,'A');
            INSERT INTO Config_InterfaceSteps (InterfaceID,OrdenPaso,TipoPaso,ReconciliacionID,TransformHandler,TenantId) VALUES (11,4,'CONSOLIDATE_TRANSFORM',90,'Reconcile','A');
            INSERT INTO Config_InterfaceSteps (InterfaceID,OrdenPaso,TipoPaso,EndpointID_Outbound,TenantId) VALUES (11,5,'OUTBOUND_API',84,'A'),(11,6,'OUTBOUND_API',85,'A');
            INSERT INTO Config_InterfaceSteps (InterfaceID,OrdenPaso,TipoPaso,EndpointID_Inbound,TenantId,RequiereReconciliacionID) VALUES
              (11,7,'INBOUND_API',75,'A',90),(11,8,'INBOUND_API',76,'A',90),(11,9,'INBOUND_API',77,'A',90);
            INSERT INTO Config_TransformMappings (InterfaceID,ReconciliacionID,EndpointID_Destino,CampoDestino,EndpointIDOrigen,NombreCampoOrigen,ValorConstante,Transformacion,RutaDestino,EsObligatorio) VALUES
              (11,90,84,'idNationality',0,'','1','int',NULL,1),(11,90,84,'idCountryOfBirth',0,'','1','int',NULL,1),
              (11,90,85,'idNationality',0,'','1','int','person',0),(11,90,85,'idCountryOfBirth',0,'','1','int','person',0),
              (12,NULL,NULL,'Ajeno',70,'nationality',NULL,'trim',NULL,0);
            UPDATE Log_ExecutionBatches SET Estado='COMPLETADO' WHERE LoteID=102;
            INSERT INTO Staging_Catalogo (EndpointID,TenantId,ClaveNegocio,Value002,UltimoLoteID) VALUES (74,'A','1','SIN DATOS',100),(74,'A','3','ARGENTINA',100);
            """);
        for (var pagina = 0; pagina < 9; pagina++)
            c.Execute("INSERT INTO Log_PaginacionInbound (LoteID,EndpointID,NumeroPagina,TotalPaginas,TotalRegistros,RegistrosRecibidos,Estado,HTTP_StatusCode) VALUES (102,73,@pagina,9,203,@recibidos,'COMPLETADO',200)", new { pagina, recibidos = pagina == 8 ? 3 : 25 });
        for (var id = 1; id <= 203; id++)
            c.Execute("INSERT INTO Staging_Catalogo (EndpointID,TenantId,ClaveNegocio,Value002,UltimoLoteID) VALUES (73,'A',@clave,@descripcion,102)", new { clave = id.ToString(), descripcion = id == 1 ? "ARGENTINA" : "Prueba" });
        return db;
    }
    static string Configuracion(SqliteConnection c) => JsonSerializer.Serialize(new
    {
        endpoints = c.Query("SELECT * FROM Config_Endpoints ORDER BY EndpointID"),
        mappings = c.Query("SELECT * FROM Config_TransformMappings ORDER BY TransformMappingID"),
        variables = c.Query("SELECT * FROM Config_InterfaceVariables ORDER BY InterfaceVariableID"),
        dominios = c.Query("SELECT * FROM Config_CatalogoDominios ORDER BY DominioID"),
        equivalencias = c.Query("SELECT * FROM Config_CodigoEquivalencias ORDER BY EquivalenciaID")
    });

    [Fact]
    public async Task NaturalKeys_SinIdsOperativos_Idempotente_YConservaAjenos()
    {
        using var db = Preparar(); using var c = db.Open();
        var ajeno = JsonSerializer.Serialize(c.Query("SELECT * FROM Config_TransformMappings WHERE InterfaceID=12"));
        var fk = c.Query("PRAGMA foreign_key_check").Select(r => JsonSerializer.Serialize((object)r)).ToHashSet();
        var r = await F3LegajoMigration.AplicarAsync(c, 102);
        Assert.Equal(11, r.InterfaceID); Assert.Equal(90, r.ReconciliacionID); Assert.Equal("A", r.TenantId); Assert.Equal(203, r.Nacionalidades);
        var primera = Configuracion(c);
        await F3LegajoMigration.AplicarAsync(c, 102);
        Assert.Equal(primera, Configuracion(c));
        Assert.Equal(ajeno, JsonSerializer.Serialize(c.Query("SELECT * FROM Config_TransformMappings WHERE InterfaceID=12")));
        Assert.Equal(2, c.ExecuteScalar<int>("SELECT COUNT(*) FROM Config_InterfaceVariables"));
        Assert.Equal(3, c.ExecuteScalar<int>("SELECT COUNT(*) FROM Config_CodigoEquivalencias"));
        Assert.Equal(4, c.ExecuteScalar<int>("SELECT COUNT(*) FROM Config_TransformMappings WHERE ExigirEquivalencia=1 AND ValorConstante IS NULL AND TratamientoVacio='BLOQUEAR'"));
        Assert.Equal("ok", c.ExecuteScalar<string>("PRAGMA integrity_check"));
        Assert.Empty(c.Query("PRAGMA foreign_key_check").Select(r => JsonSerializer.Serialize((object)r)).Except(fk));
    }

    [Theory]
    [InlineData("pagina")]
    [InlineData("cantidad")]
    [InlineData("procedencia")]
    [InlineData("referencia")]
    [InlineData("compartido")]
    [InlineData("mapping")]
    [InlineData("ambiguo")]
    [InlineData("tenant")]
    public async Task PrecondicionInvalida_AbortaSinCambios(string caso)
    {
        using var db = Preparar(); using var c = db.Open();
        c.Execute(caso switch
        {
            "pagina" => "UPDATE Log_PaginacionInbound SET Estado='ERROR' WHERE NumeroPagina=8",
            "cantidad" => "UPDATE Log_PaginacionInbound SET TotalRegistros=202 WHERE NumeroPagina=8",
            "procedencia" => "UPDATE Staging_Catalogo SET UltimoLoteID=100 WHERE EndpointID=73",
            "referencia" => "UPDATE Staging_Catalogo SET Value002='OTRO' WHERE EndpointID=74 AND ClaveNegocio='1'",
            "compartido" => "INSERT INTO Config_InterfaceSteps (InterfaceID,OrdenPaso,TipoPaso,EndpointID_Inbound) VALUES (12,2,'INBOUND_API',75)",
            "mapping" => "UPDATE Config_TransformMappings SET ValorConstante='2' WHERE InterfaceID=11",
            "ambiguo" => "INSERT INTO Config_Endpoints (SistemaOrigen,NombreEndpoint,URL_Base,RutaEndpoint) VALUES ('TEST','Duplicado','https://example.invalid','/api/nationalities'); UPDATE Config_Endpoints SET TablaStagingDestino='Staging_Catalogo' WHERE NombreEndpoint='Duplicado'",
            _ => "UPDATE Config_InterfaceSteps SET TenantId='B' WHERE EndpointID_Outbound=84"
        });
        var antes = Configuracion(c);
        await Assert.ThrowsAsync<InvalidOperationException>(() => F3LegajoMigration.AplicarAsync(c, 102));
        Assert.Equal(antes, Configuracion(c));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Manual_AcuerdoPreservado_ConflictoRollbackTotal(bool acuerdo)
    {
        using var db = Preparar(); using var c = db.Open();
        c.Execute("INSERT INTO Config_CodigoEquivalencias (TenantId,DominioID,CampoLogico,CodigoOrigen,ValorDestino,EndpointIDDestino,Origen,ModificadoPor) VALUES ('A',7,'idCountryOfBirth','ARG',@valor,74,'MANUAL','Usuario')", new { valor = acuerdo ? "3" : "99" });
        var antes = Configuracion(c); var manual = JsonSerializer.Serialize(c.Query("SELECT * FROM Config_CodigoEquivalencias WHERE Origen='MANUAL'"));
        if (acuerdo) await F3LegajoMigration.AplicarAsync(c, 102);
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => F3LegajoMigration.AplicarAsync(c, 102));
            Assert.Equal(antes, Configuracion(c));
        }
        Assert.Equal(manual, JsonSerializer.Serialize(c.Query("SELECT * FROM Config_CodigoEquivalencias WHERE Origen='MANUAL'")));
    }
}
