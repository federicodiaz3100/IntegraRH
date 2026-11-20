using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;
using IntegraRH.Engine.Orchestration;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Guardia M1 (IF16): si la lectura INBOUND del lado derecho de una reconciliación tuvo error en el
/// lote (HTTP no exitoso, excepción o página no procesable), la reconciliación no clasifica ni
/// encola altas. Usa el motor de paginación real contra SQLite con un HTTP falso.
/// Lado derecho: endpoint 16 (búsqueda Visma). Lado izquierdo: endpoint 10 (SSFF). Alta: endpoint 84.
/// </summary>
public sealed class IF16M1GuardiaLecturaTests : IDisposable
{
    private const int LoteID = 101;
    private const int EndpointDerecha = 16;
    private const int EndpointAlta = 84;

    private readonly F3TestDb _db = new();
    public void Dispose() => _db.Dispose();

    public IF16M1GuardiaLecturaTests()
    {
        using var c = _db.Open();
        c.Execute("""
            INSERT INTO Config_Endpoints (EndpointID,SistemaOrigen,NombreEndpoint,URL_Base,RutaEndpoint)
            VALUES (16,'TEST','VismaBusqueda','https://example.invalid','/search'),
                   (10,'TEST','SSFF','https://example.invalid','/left');
            INSERT INTO Config_FieldMappings (EndpointID,JSON_Path,ColumnaStaging,NombreCampoDestino)
            VALUES (16,'$.document','Value001','document'),
                   (10,'$.personIdExternal','Value001','personIdExternal'),
                   (10,'$.nationalId','Value002','nationalId');
            INSERT INTO Config_TransformMappings (InterfaceID,ReconciliacionID,CampoDestino,EndpointIDOrigen,NombreCampoOrigen,EsClaveConsolidacion,RutaDestino,Orden)
            VALUES (11,1,'fileNumber',10,'personIdExternal',1,NULL,1),
                   (11,1,'number',10,'nationalId',0,'documents[]',2);
            INSERT INTO Config_Reconciliaciones (ReconciliacionID,InterfaceID,Nombre,EndpointID_Derecha,EndpointsIzquierda,
                   CampoClave_Izquierda,Normalizacion_Izquierda,CampoClave_Derecha,Normalizacion_Derecha)
            VALUES (1,11,'Empleado',16,'10','personIdExternal','trim','document',NULL);
            INSERT INTO Config_ReconciliacionAcciones (ReconciliacionID,Codigo,Accion,EndpointID_Destino)
            VALUES (1,'C1','ENQUEUE',84),(1,'C6','ENQUEUE',84);
            INSERT INTO Config_ReconciliacionAcciones (ReconciliacionID,Codigo,Accion)
            VALUES (1,'C2','SKIP');
            INSERT INTO Staging_GenericData (EndpointID,LoteID,TenantId,Value001,Value002)
            VALUES (10,101,NULL,'P2','55-6666667-7');
            """);
    }

    private IntegrationContext Contexto() => new()
    {
        InterfaceID = 11,
        LoteID = LoteID,
        TenantPaso = null,
        ReconciliacionID = 1,
        Parametros = new Dictionary<string, string> { ["dryRun"] = "false" },
    };

    /// <summary>Lee el lado derecho por INBOUND (como lo haría el paso de la interfaz) y devuelve el contexto.</summary>
    private async Task<IntegrationContext> LeerDerechaAsync(IHttpEngine http, int endpointID = EndpointDerecha)
    {
        var ctx = Contexto();
        await _db.Ingest(http).IngestAsync(ctx, endpointID, null, false);
        return ctx;
    }

    private Task<StepResult> Reconciliar(IntegrationContext ctx) =>
        new ReconcileTransform(_db.Repo, NullLogger<ReconcileTransform>.Instance).ExecuteAsync(ctx, null);

    private int Payloads(int endpointDestino)
    {
        using var c = _db.Open();
        return c.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM Outbound_PayloadQueue WHERE LoteID=@l AND EndpointID_Destino=@e",
            new { l = LoteID, e = endpointDestino });
    }

    private static HttpResponse Respuesta(int status, string body) =>
        new() { StatusCode = status, Body = body };

    // ── 1. Lectura correcta con cero registros: alta (C6) ──

    [Fact]
    public async Task LecturaCorrectaSinRegistros_ClasificaC6_yEncolaAlta()
    {
        var http = new HttpScript(() => Respuesta(200, "{\"data\":[]}"));
        var ctx = await LeerDerechaAsync(http);
        Assert.DoesNotContain(EndpointDerecha, ctx.EndpointsConLecturaFallida);

        var r = await Reconciliar(ctx);

        Assert.True(r.Exitoso, r.DetalleError);
        Assert.Equal(1, r.RegistrosSalida);
        Assert.Equal(1, Payloads(EndpointAlta));
        var d = Assert.Single(await _db.Repo.GetReconciliacionDetalleAsync(LoteID));
        Assert.Equal("C6", d.Codigo);
        Assert.Equal("ENQUEUE", d.Accion);
    }

    // ── 2. Error HTTP: sin alta, no concluyente ──

    [Fact]
    public async Task ErrorHttp_NoClasificaNiEncolaAlta_QuedaNoConcluyente()
    {
        var http = new HttpScript(() => Respuesta(500, "error interno"));
        var ctx = await LeerDerechaAsync(http);
        Assert.Contains(EndpointDerecha, ctx.EndpointsConLecturaFallida);

        var r = await Reconciliar(ctx);

        await AfirmarNoConcluyenteAsync(ctx, r);
    }

    // ── 3. Error de página (cuerpo no procesable): sin alta, no concluyente ──

    [Fact]
    public async Task ErrorDePagina_NoClasificaNiEncolaAlta_QuedaNoConcluyente()
    {
        var http = new HttpScript(() => Respuesta(200, "<html>portal caído</html>"));
        var ctx = await LeerDerechaAsync(http);
        Assert.Contains(EndpointDerecha, ctx.EndpointsConLecturaFallida);

        var r = await Reconciliar(ctx);

        await AfirmarNoConcluyenteAsync(ctx, r);
    }

    // ── 3b. Excepción durante la lectura: sin alta, no concluyente ──

    [Fact]
    public async Task ExcepcionEnLectura_NoClasificaNiEncolaAlta_QuedaNoConcluyente()
    {
        var http = new HttpScript(() => throw new InvalidOperationException("conexión cortada"));
        var ctx = await LeerDerechaAsync(http);
        Assert.Contains(EndpointDerecha, ctx.EndpointsConLecturaFallida);

        var r = await Reconciliar(ctx);

        await AfirmarNoConcluyenteAsync(ctx, r);
    }

    // ── 4. Lectura correcta con un registro: sin cambio (C2, no se encola nada) ──

    [Fact]
    public async Task LecturaCorrectaConUnRegistro_NoCambia_ClasificaC2()
    {
        var http = new HttpScript(() => Respuesta(200, "{\"data\":[{\"document\":\"P2\"}]}"));
        var ctx = await LeerDerechaAsync(http);
        Assert.Empty(ctx.EndpointsConLecturaFallida);

        var r = await Reconciliar(ctx);

        Assert.True(r.Exitoso, r.DetalleError);
        Assert.Equal(0, r.RegistrosSalida);
        Assert.Equal(0, Payloads(EndpointAlta));
        var d = Assert.Single(await _db.Repo.GetReconciliacionDetalleAsync(LoteID));
        Assert.Equal("C2", d.Codigo);
        Assert.Equal("SKIP", d.Accion);
        Assert.Null(ctx.MotivoDependencia(1));
    }

    // ── 5. Regresión: un error en OTRO endpoint no bloquea esta reconciliación ──

    [Fact]
    public async Task ErrorEnOtroEndpoint_NoAfectaLaReconciliacion_SigueEncolandoC6()
    {
        var http = new HttpScript(() => Respuesta(200, "{\"data\":[]}"));
        var ctx = await LeerDerechaAsync(http);
        ctx.EndpointsConLecturaFallida.Add(85);

        var r = await Reconciliar(ctx);

        Assert.True(r.Exitoso, r.DetalleError);
        Assert.Equal(1, r.RegistrosSalida);
        Assert.Equal(1, Payloads(EndpointAlta));
    }

    // ── 6. 404 en primera página, marca=0 (default): colección vacía, clasificación actual (C6, alta) ──

    [Fact]
    public async Task PrimeraPagina404_SinMarca_ClasificaC6_yEncolaAlta()
    {
        var http = new HttpScript(() => Respuesta(404, "{}"));
        var ctx = await LeerDerechaAsync(http);
        Assert.Empty(ctx.EndpointsConLecturaFallida);

        var r = await Reconciliar(ctx);

        Assert.True(r.Exitoso, r.DetalleError);
        Assert.Equal(1, Payloads(EndpointAlta));
        var d = Assert.Single(await _db.Repo.GetReconciliacionDetalleAsync(LoteID));
        Assert.Equal("C6", d.Codigo);
    }

    // ── 7. 404 en primera página, marca=1: lectura fallida, no concluyente, sin alta ──

    [Fact]
    public async Task PrimeraPagina404_ConMarca_NoConcluye_SinAlta()
    {
        MarcarTratar404(EndpointDerecha);
        var http = new HttpScript(() => Respuesta(404, "{}"));
        var ctx = await LeerDerechaAsync(http);
        Assert.Contains(EndpointDerecha, ctx.EndpointsConLecturaFallida);

        var r = await Reconciliar(ctx);

        await AfirmarNoConcluyenteAsync(ctx, r);
    }

    // ── 8. 200 con cero registros, marca=1: sigue siendo lectura correcta (C6, alta) ──

    [Fact]
    public async Task LecturaCorrectaSinRegistros_ConMarca404_SigueClasificandoC6()
    {
        MarcarTratar404(EndpointDerecha);
        var http = new HttpScript(() => Respuesta(200, "{\"data\":[]}"));
        var ctx = await LeerDerechaAsync(http);
        Assert.Empty(ctx.EndpointsConLecturaFallida);

        var r = await Reconciliar(ctx);

        Assert.True(r.Exitoso, r.DetalleError);
        Assert.Equal(1, Payloads(EndpointAlta));
        var d = Assert.Single(await _db.Repo.GetReconciliacionDetalleAsync(LoteID));
        Assert.Equal("C6", d.Codigo);
    }

    private void MarcarTratar404(int endpointID)
    {
        using var c = _db.Open();
        c.Execute("UPDATE Config_Endpoints SET Tratar404ComoFallida=1 WHERE EndpointID=@e", new { e = endpointID });
    }

    private async Task AfirmarNoConcluyenteAsync(IntegrationContext ctx, StepResult r)
    {
        Assert.False(r.Exitoso);
        Assert.Contains("no concluyente", r.DetalleError);
        Assert.Equal(0, Payloads(EndpointAlta));
        Assert.Empty(await _db.Repo.GetReconciliacionDetalleAsync(LoteID));
        Assert.NotNull(ctx.MotivoDependencia(1));
        Assert.Contains("no concluyente", ctx.MotivoDependencia(1));
    }

    private sealed class HttpScript(Func<HttpResponse> respuesta) : IHttpEngine
    {
        public Task<HttpResponse> SendAsync(string url, string method, Dictionary<string, string> headers,
            string? body = null, CancellationToken cancellationToken = default)
            => Task.FromResult(respuesta());
    }
}
