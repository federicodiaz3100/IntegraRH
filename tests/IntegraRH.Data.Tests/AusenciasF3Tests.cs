using System.Text.Json.Nodes;
using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;
using IntegraRH.Engine.Orchestration;
using Xunit;

namespace IntegraRH.Data.Tests;

public sealed class AusenciasF3Tests
{
    static TransformMapping Mapping(string campo = "idNationality", string politica = "BLOQUEAR", bool obligatorio = false) => new()
    {
        InterfaceID = 11,
        EndpointIDOrigen = 70,
        CampoDestino = campo,
        NombreCampoOrigen = "nationality",
        Transformacion = "xlate:nationality:idNationality",
        ExigirEquivalencia = true,
        TratamientoVacio = politica,
        EsObligatorio = obligatorio
    };
    static List<StagingRow> Grupo(string? valor) => new() { new() { EndpointID = 70, Campos = new() { ["nationality"] = valor } } };
    static CrosswalkResolver Crosswalk(bool vigente = true, bool vacio = false) => CrosswalkResolver.Construir(
        new[] { new ConfigCatalogoDominio { DominioID = 80, Codigo = "nationality" } },
        new[] { new ConfigCodigoEquivalencia { DominioID = 80, CampoLogico = "idNationality", CodigoOrigen = vacio ? "" : "ARG", ValorDestino = "1", EsVigente = vigente } });

    [Theory]
    [InlineData("ARG")]
    [InlineData(" arg ")]
    [InlineData("Arg")]
    public void TraduccionExplicita_RespetaNormalizacion(string origen)
    {
        var r = EntidadJsonBuilder.ConstruirValidada(new[] { Mapping() }, Grupo(origen), Crosswalk());
        Assert.Empty(r.Incidencias); Assert.Equal(1, r.Entidad["idNationality"]!.GetValue<long>());
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("  ", true)]
    [InlineData("ZZZ", true)]
    [InlineData("ARG", false)]
    public void SinTraduccion_BloqueaConCampoDominioSinValorCrudo(string? origen, bool vigente)
    {
        var r = EntidadJsonBuilder.ConstruirValidada(new[] { Mapping() }, Grupo(origen), Crosswalk(vigente));
        var incidencia = Assert.Single(r.Incidencias);
        Assert.Equal("idNationality", incidencia.CampoDestino); Assert.Equal("nationality", incidencia.Dominio);
        Assert.DoesNotContain("ZZZ", incidencia.ToString());
    }

    [Theory]
    [InlineData("OMITIR", false)]
    [InlineData("NULL", true)]
    [InlineData("BLOQUEAR", true)]
    [InlineData("LEGACY", true)]
    public void Vacio_OptIn_NoEludeObligatorio(string politica, bool propiedad)
    {
        var m = Mapping(politica: politica, obligatorio: true);
        var r = EntidadJsonBuilder.ConstruirValidada(new[] { m }, Grupo(" "), Crosswalk());
        Assert.Equal(propiedad, r.Entidad.ContainsKey("idNationality"));
        Assert.Single(EntidadJsonBuilder.ValidarObligatorios(r.Entidad, new[] { m }));
        Assert.Equal(politica == "BLOQUEAR" ? 1 : 0, r.Incidencias.Count);
    }

    [Theory]
    [InlineData("OMITIR")]
    [InlineData("NULL")]
    [InlineData("BLOQUEAR")]
    public void EquivalenciaVaciaExplicita_TienePrioridad(string politica)
    {
        var m = Mapping(politica: politica, obligatorio: true);
        var r = EntidadJsonBuilder.ConstruirValidada(new[] { m }, Grupo(null), Crosswalk(vacio: true));
        Assert.Empty(r.Incidencias); Assert.Empty(EntidadJsonBuilder.ValidarObligatorios(r.Entidad, new[] { m }));
        Assert.Equal(1, r.Entidad["idNationality"]!.GetValue<long>());
    }

    [Theory]
    [InlineData("0", "int", "0")]
    [InlineData("false", "bool", "false")]
    [InlineData("7", "int", "7")]
    public void CeroFalseYDefaultExplicito_NoSonAusencia(string valor, string transformacion, string json)
    {
        var m = Mapping(obligatorio: true); m.ExigirEquivalencia = false; m.Transformacion = transformacion; m.ValorConstante = valor;
        var r = EntidadJsonBuilder.ConstruirValidada(new[] { m }, Grupo(null));
        Assert.Empty(r.Incidencias); Assert.Empty(EntidadJsonBuilder.ValidarObligatorios(r.Entidad, new[] { m }));
        Assert.Equal(json, r.Entidad["idNationality"]!.ToJsonString());
    }

    [Fact]
    public void LegacyMantieneCrudoYMap_NoCambiaSinOptIn()
    {
        var m = Mapping(politica: "LEGACY"); m.ExigirEquivalencia = false;
        Assert.Equal("ZZZ", EntidadJsonBuilder.ConstruirEntidad(new[] { m }, Grupo("ZZZ"), Crosswalk())["idNationality"]!.GetValue<string>());
        m.Transformacion = "map:ARG=1,=3";
        Assert.Equal(3, EntidadJsonBuilder.ConstruirEntidad(new[] { m }, Grupo(null))["idNationality"]!.GetValue<long>());
    }

    [Fact]
    public void GuardianOpcional_ConservaBloqueoExplicitoYObligatorios()
    {
        var m = Mapping(politica: "OMITIR"); m.RutaDestino = "documents[]?idNationality";
        var r = EntidadJsonBuilder.ConstruirValidada(new[] { m }, Grupo(null), Crosswalk());
        Assert.False(r.Entidad.ContainsKey("documents")); Assert.Empty(r.Incidencias);
        m.EsObligatorio = true;
        Assert.Single(EntidadJsonBuilder.ValidarObligatorios(r.Entidad, new[] { m }));
        m.TratamientoVacio = "BLOQUEAR";
        Assert.Single(EntidadJsonBuilder.ConstruirValidada(new[] { m }, Grupo(null), Crosswalk()).Incidencias);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StagingToJson_ExcluyeSoloInvalida_InclusoLote(bool lote)
    {
        using var db = new F3TestDb(); using var c = db.Open();
        c.Execute("""
            INSERT INTO Config_CatalogoDominios (DominioID,Codigo,Nombre) VALUES (80,'nationality','Nacionalidad');
            INSERT INTO Config_CodigoEquivalencias (TenantId,DominioID,CampoLogico,CodigoOrigen,ValorDestino) VALUES ('A',80,'idNationality','ARG','1');
            INSERT INTO Staging_GenericData (EndpointID,LoteID,Value001,Value002) VALUES (70,101,'1','ARG'),(70,101,'2','ZZZ');
            """);
        if (lote) c.Execute("INSERT INTO Config_EndpointParams (EndpointID,NombreParametro,ValorParametro) VALUES (84,'PayloadPorLote','true')");
        var mappings = new List<TransformMapping> { new() { InterfaceID = 11, EndpointIDOrigen = 70, CampoDestino = "id", NombreCampoOrigen = "id", EsClaveConsolidacion = true }, Mapping() };
        await db.Repo.SaveTransformMappingsAsync(11, mappings);
        var ctx = F3TestDb.Contexto(true);
        var r = await new StagingToJsonTransform(db.Repo, NullLogger<StagingToJsonTransform>.Instance).ExecuteAsync(ctx, 84);
        Assert.True(r.Exitoso, r.DetalleError); Assert.Equal(1, r.BloqueosValidacion); Assert.Equal(1, r.RegistrosSalida);
        Assert.True(ctx.HuboErroresValidacion); Assert.Contains("idNationality: SIN_EQUIVALENCIA", r.DetalleError);
        var payload = Assert.Single(await db.Repo.GetLotePayloadsAsync(101));
        var json = JsonNode.Parse(payload.PayloadJSON)!; var entidad = lote ? json[0]! : json;
        Assert.Equal("1", entidad["id"]!.GetValue<string>()); Assert.Equal(1, entidad["idNationality"]!.GetValue<int>());
        Assert.DoesNotContain("ZZZ", payload.PayloadJSON);
    }

    [Theory]
    [InlineData("OMITIR")]
    [InlineData("NULL")]
    public void OpcionalVacio_NoBloquea(string politica)
    {
        var m = Mapping(politica: politica);
        var r = EntidadJsonBuilder.ConstruirValidada(new[] { m }, Grupo(null), Crosswalk());
        Assert.Empty(r.Incidencias);
        Assert.Empty(EntidadJsonBuilder.ValidarObligatorios(r.Entidad, new[] { m }));
        Assert.Equal(politica == "NULL", r.Entidad.ContainsKey("idNationality"));
        if (politica == "NULL") Assert.Null(r.Entidad["idNationality"]);
    }

    [Theory]
    [InlineData("xlate:")]
    [InlineData("xlate:nationality:")]
    [InlineData("xlate::idNationality")]
    [InlineData("int")]
    public async Task EquivalenciaEstricta_RechazaTokenIncompletoAlGuardar(string token)
    {
        using var db = new F3TestDb(); var m = Mapping(); m.Transformacion = token;
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Repo.SaveTransformMappingsAsync(11, new() { m }));
        Assert.Empty(await db.Repo.GetTransformMappingsAsync(11));
    }

    [Fact]
    public async Task Crosswalk_DeOtroTenantNoSatisfaceEquivalenciaEstricta()
    {
        using var db = new F3TestDb(); using var c = db.Open();
        c.Execute("INSERT INTO Config_CatalogoDominios (DominioID,Codigo,Nombre) VALUES (80,'nationality','Nacionalidad'); INSERT INTO Config_CodigoEquivalencias (TenantId,DominioID,CampoLogico,CodigoOrigen,ValorDestino) VALUES ('B',80,'idNationality','ARG','1');");
        var mappings = new[] { Mapping() };
        var resolver = await CrosswalkResolver.CargarAsync(db.Repo, mappings, "A");
        Assert.Single(EntidadJsonBuilder.ConstruirValidada(mappings, Grupo("ARG"), resolver).Incidencias);
    }

    [Fact]
    public async Task Politicas_RoundtripYCopia_NoModificanDefaultLegacy()
    {
        using var db = new F3TestDb(); var m = Mapping();
        await db.Repo.SaveTransformMappingsAsync(11, new() { m });
        var leida = Assert.Single(await db.Repo.GetTransformMappingsAsync(11));
        Assert.True(leida.ExigirEquivalencia); Assert.Equal("BLOQUEAR", leida.TratamientoVacio);
        await db.Repo.SaveTransformMappingsAsync(12, new() { leida });
        Assert.True(Assert.Single(await db.Repo.GetTransformMappingsAsync(12)).ExigirEquivalencia);
        m.TratamientoVacio = "INVALIDO";
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Repo.SaveTransformMappingsAsync(11, new() { m }));
        Assert.Equal("BLOQUEAR", Assert.Single(await db.Repo.GetTransformMappingsAsync(11)).TratamientoVacio);
        Assert.False(new TransformMapping().ExigirEquivalencia); Assert.Equal("LEGACY", new TransformMapping().TratamientoVacio);
    }

    [Theory]
    [InlineData("C1")]
    [InlineData("C3")]
    [InlineData("C2")]
    public async Task Reconcile_AplicaPoliticasSoloAlConstruirPayload(string codigo)
    {
        using var db = new F3TestDb(); using var c = db.Open();
        c.Execute("""
            INSERT INTO Config_CatalogoDominios (DominioID,Codigo,Nombre) VALUES (80,'nationality','Nacionalidad');
            INSERT INTO Config_CodigoEquivalencias (TenantId,DominioID,CampoLogico,CodigoOrigen,ValorDestino) VALUES ('A',80,'idNationality','ARG','1');
            INSERT INTO Config_Reconciliaciones (ReconciliacionID,InterfaceID,Nombre,EndpointID_Derecha,EndpointsIzquierda,CampoClave_Izquierda,CampoClave_Derecha)
            VALUES (90,11,'Empleado',71,'70','id','fileNumber');
            INSERT INTO Config_ReconciliacionCampos (ReconciliacionID,CampoIzquierda,CampoDerecha) VALUES (90,'country','idPerson');
            INSERT INTO Config_ReconciliacionAcciones (ReconciliacionID,Codigo,Accion,EndpointID_Destino)
            VALUES (90,'C1','ENQUEUE',84),(90,'C3','ENQUEUE',84),(90,'C2','SKIP',NULL);
            INSERT INTO Staging_GenericData (EndpointID,LoteID,Value001,Value002,Value003) VALUES (70,101,'1','ARG','dato'),(70,101,'2',NULL,'dato');
            """);
        if (codigo != "C1") { db.Fila(codigo == "C2" ? "dato" : "cambio", clave: "1"); db.Fila(codigo == "C2" ? "dato" : "cambio", clave: "2"); }
        else db.Fila("otro", clave: "999"); // C1 con snapshot no vacío; C6 conserva su guarda independiente.
        await db.Repo.SaveTransformMappingsAsync(11, new() { new() { InterfaceID = 11, EndpointIDOrigen = 70, CampoDestino = "id", NombreCampoOrigen = "id", EsClaveConsolidacion = true }, Mapping() });
        var ctx = F3TestDb.Contexto(true); ctx.ReconciliacionID = 90;
        var r = await new ReconcileTransform(db.Repo, NullLogger<ReconcileTransform>.Instance).ExecuteAsync(ctx, null);
        Assert.True(r.Exitoso, r.DetalleError); Assert.Equal(codigo == "C2" ? 0 : 1, r.BloqueosValidacion);
        Assert.Equal(codigo == "C2" ? 0 : 1, (await db.Repo.GetLotePayloadsAsync(101)).Count);
    }
}
