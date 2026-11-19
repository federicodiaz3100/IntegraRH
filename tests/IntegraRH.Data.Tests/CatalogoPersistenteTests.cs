using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using IntegraRH.Core;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;
using IntegraRH.Data.Repositories;
using IntegraRH.Data.Security;
using IntegraRH.Engine.Auth;
using IntegraRH.Engine.Orchestration;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Fase 2 — Catálogo persistente (<c>Staging_Catalogo</c>): versión única por (endpoint, tenant),
/// sin LoteID, actualizado por diferencias (delta) sobre la clave de negocio
/// (<c>Config_FieldMappings.EsClaveNegocio</c>) + hash de contenido. Estos tests fijan la semántica
/// del diseño (sección B/C del plan):
///   · <see cref="SqliteRepository.UpsertCatalogoAsync"/>: NUEVO / MODIFICADO / sinCambios; el
///     refresh AUTO NO pisa una fila MANUAL (desacuerdo => conflicto flaggeado, acuerdo => sinCambios).
///   · <see cref="SqliteRepository.RetirarCatalogoAusentesAsync"/>: baja lógica (EsVigente=0) sólo de
///     filas AUTO ausentes del lote; jamás hard-delete, jamás toca MANUAL.
///   · <see cref="SqliteRepository.CargarCatalogoManualAsync"/>: carga MANUAL (override gana sobre AUTO).
///   · <see cref="SqliteRepository.LimpiarCatalogoAsync"/>: acción EXPLÍCITA (baja lógica default / hard-delete).
///   · Endpoint virtual (<c>SinApi</c>): <see cref="PaginationEngine.IngestAsync"/> lo excluye de toda
///     captura (retorna vacío SIN llamar HTTP).
/// La whitelist anti-inyección de <c>TablaStagingDestino</c> se cubre en <see cref="StagingSchemaWhitelistTests"/>.
/// </summary>
public sealed class CatalogoPersistenteTests : IDisposable
{
    readonly string _path = TestDb.NewTempDbPath();
    readonly string _cs;
    readonly SqliteRepository _repo;

    public CatalogoPersistenteTests()
    {
        SqlCipherProvider.Init();
        _cs = new SqliteConnectionStringBuilder { DataSource = _path, Pooling = false }.ToString();
        _repo = new SqliteRepository(_cs);
        AplicarSchemaCanonico();
    }

    SqliteConnection Open() { var c = new SqliteConnection(_cs); c.Open(); return c; }

    /// <summary>Aplica el schema canónico completo (incluye Staging_Catalogo y Config_Endpoints.SinApi).</summary>
    void AplicarSchemaCanonico()
    {
        using var conn = Open();
        conn.Execute(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "schema_sqlite.sql")));
    }

    /// <summary>
    /// Crea un endpoint de catálogo con dos field mappings: Value001=id (CLAVE de negocio, '$.id')
    /// y Value002=description ('$.description'). Devuelve el EndpointID.
    /// </summary>
    int CrearEndpointCatalogo(bool sinApi = false)
    {
        using var conn = Open();
        conn.Execute(
            @"INSERT INTO Config_Endpoints
                (SistemaOrigen, NombreEndpoint, URL_Base, RutaEndpoint, MetodoHTTP,
                 TablaStagingDestino, SinApi, TipoBody, EsActivo)
              VALUES ('VISMA', 'ep-catalogo', 'http://x', '/api/x', 'GET',
                      'Staging_Catalogo', @sinApi, 'NONE', 1);",
            new { sinApi = sinApi ? 1 : 0 });
        var ep = (int)conn.ExecuteScalar<long>("SELECT last_insert_rowid();");
        conn.Execute(
            @"INSERT INTO Config_FieldMappings
                (EndpointID, JSON_Path, ColumnaStaging, TipoDato, NombreCampoDestino, EsClaveNegocio, EsActivo)
              VALUES
                (@ep, '$.id',          'Value001', 'TEXT', 'id',          1, 1),
                (@ep, '$.description', 'Value002', 'TEXT', 'description', 0, 1);",
            new { ep });
        return ep;
    }

    /// <summary>Serializa filas (id, description) a un array JSON como el que devuelve la API.</summary>
    static string Json(params (string id, string desc)[] filas) =>
        System.Text.Json.JsonSerializer.Serialize(filas.Select(f => new { id = f.id, description = f.desc }));

    static IReadOnlyDictionary<string, string?>[] Manual(params (string id, string desc)[] filas) =>
        filas.Select(f => (IReadOnlyDictionary<string, string?>)new Dictionary<string, string?>
        {
            ["id"] = f.id,
            ["description"] = f.desc,
        }).ToArray();

    public void Dispose() => TestDb.CleanupDb(_path);

    // ── UpsertCatalogoAsync: delta AUTO ─────────────────────────────────────────

    [Fact]
    public async Task UpsertCatalogo_ClaveNueva_InsertaComoAuto()
    {
        var ep = CrearEndpointCatalogo();

        var r = await _repo.UpsertCatalogoAsync(ep, "3710", Json(("10", "DNI")), loteID: 100);

        Assert.Equal(1, r.Recibidos);
        Assert.Equal(1, r.Nuevos);
        Assert.Equal(1, r.Insertados);
        Assert.Equal(0, r.Modificados);

        using var conn = Open();
        Assert.Equal("AUTO", await conn.ExecuteScalarAsync<string>(
            "SELECT Origen FROM Staging_Catalogo WHERE EndpointID=@ep AND ClaveNegocio='10'", new { ep }));
        Assert.Equal(1, await conn.ExecuteScalarAsync<int>(
            "SELECT EsVigente FROM Staging_Catalogo WHERE EndpointID=@ep AND ClaveNegocio='10'", new { ep }));
        Assert.Equal(100, await conn.ExecuteScalarAsync<int>(
            "SELECT UltimoLoteID FROM Staging_Catalogo WHERE EndpointID=@ep AND ClaveNegocio='10'", new { ep }));
        Assert.Equal("DNI", await conn.ExecuteScalarAsync<string>(
            "SELECT Value002 FROM Staging_Catalogo WHERE EndpointID=@ep AND ClaveNegocio='10'", new { ep }));
        Assert.NotNull(await conn.ExecuteScalarAsync<string>(
            "SELECT HashContenido FROM Staging_Catalogo WHERE EndpointID=@ep AND ClaveNegocio='10'", new { ep }));
    }

    [Fact]
    public async Task UpsertCatalogo_HashDistinto_ModificaAuto_SinDuplicar()
    {
        var ep = CrearEndpointCatalogo();
        await _repo.UpsertCatalogoAsync(ep, "3710", Json(("10", "DNI")), 100);

        var r = await _repo.UpsertCatalogoAsync(ep, "3710", Json(("10", "Documento Nacional")), 101);

        Assert.Equal(1, r.Modificados);
        Assert.Equal(0, r.Nuevos);
        Assert.Equal(1, r.Insertados);

        using var conn = Open();
        // Una única fila (no duplicó): la clave de negocio + UNIQUE(EndpointID,TenantId,ClaveNegocio).
        Assert.Equal(1, await conn.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM Staging_Catalogo WHERE EndpointID=@ep AND ClaveNegocio='10'", new { ep }));
        Assert.Equal("Documento Nacional", await conn.ExecuteScalarAsync<string>(
            "SELECT Value002 FROM Staging_Catalogo WHERE EndpointID=@ep AND ClaveNegocio='10'", new { ep }));
        Assert.Equal(101, await conn.ExecuteScalarAsync<int>(
            "SELECT UltimoLoteID FROM Staging_Catalogo WHERE EndpointID=@ep AND ClaveNegocio='10'", new { ep }));
        Assert.Equal("AUTO", await conn.ExecuteScalarAsync<string>(
            "SELECT Origen FROM Staging_Catalogo WHERE EndpointID=@ep AND ClaveNegocio='10'", new { ep }));
    }

    [Fact]
    public async Task UpsertCatalogo_HashIgual_SoloTocaUltimoLote()
    {
        var ep = CrearEndpointCatalogo();
        await _repo.UpsertCatalogoAsync(ep, "3710", Json(("10", "DNI")), 100);

        var r = await _repo.UpsertCatalogoAsync(ep, "3710", Json(("10", "DNI")), 105);

        Assert.Equal(1, r.SinCambios);
        Assert.Equal(0, r.Modificados);
        Assert.Equal(0, r.Nuevos);

        // "sinCambios" igual toca UltimoLoteID => el retire del lote 105 NO la retirará.
        using var conn = Open();
        Assert.Equal(105, await conn.ExecuteScalarAsync<int>(
            "SELECT UltimoLoteID FROM Staging_Catalogo WHERE EndpointID=@ep AND ClaveNegocio='10'", new { ep }));
    }

    [Fact]
    public async Task UpsertCatalogo_SinClaveNegocio_Lanza()
    {
        var ep = CrearEndpointCatalogo();
        using (var conn = Open())
            conn.Execute("UPDATE Config_FieldMappings SET EsClaveNegocio=0 WHERE EndpointID=@ep", new { ep });

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _repo.UpsertCatalogoAsync(ep, "3710", Json(("10", "DNI")), 100));
        Assert.Contains("EsClaveNegocio", ex.Message);
    }

    // ── Baja lógica (retire) sólo de AUTO ───────────────────────────────────────

    [Fact]
    public async Task RetirarCatalogo_AutoAusente_DaBajaLogica_SinBorrar()
    {
        var ep = CrearEndpointCatalogo();
        await _repo.UpsertCatalogoAsync(ep, "3710", Json(("10", "DNI"), ("20", "CUIL")), 100);
        // Lote 101: la clave 20 desapareció del origen; la 10 sigue (sinCambios => toca UltimoLoteID=101).
        await _repo.UpsertCatalogoAsync(ep, "3710", Json(("10", "DNI")), 101);

        var retirados = await _repo.RetirarCatalogoAusentesAsync(ep, "3710", 101);

        Assert.Equal(1, retirados);
        using var conn = Open();
        Assert.Equal(1, await conn.ExecuteScalarAsync<int>(
            "SELECT EsVigente FROM Staging_Catalogo WHERE EndpointID=@ep AND ClaveNegocio='10'", new { ep }));
        Assert.Equal(0, await conn.ExecuteScalarAsync<int>(
            "SELECT EsVigente FROM Staging_Catalogo WHERE EndpointID=@ep AND ClaveNegocio='20'", new { ep }));
        // Baja lógica, NUNCA hard-delete: las dos filas siguen físicamente.
        Assert.Equal(2, await conn.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM Staging_Catalogo WHERE EndpointID=@ep", new { ep }));
    }

    [Fact]
    public async Task RetirarCatalogo_NoTocaFilasManual()
    {
        var ep = CrearEndpointCatalogo();
        await _repo.UpsertCatalogoAsync(ep, "3710", Json(("10", "DNI")), 100);           // AUTO
        await _repo.CargarCatalogoManualAsync(ep, "3710", Manual(("99", "Manual-sin-api")), "admin"); // MANUAL

        // Lote 101 no trae ninguna de las dos claves.
        var retirados = await _repo.RetirarCatalogoAusentesAsync(ep, "3710", 101);

        Assert.Equal(1, retirados); // sólo la AUTO (10)
        using var conn = Open();
        Assert.Equal(0, await conn.ExecuteScalarAsync<int>(
            "SELECT EsVigente FROM Staging_Catalogo WHERE EndpointID=@ep AND ClaveNegocio='10'", new { ep }));
        Assert.Equal(1, await conn.ExecuteScalarAsync<int>(
            "SELECT EsVigente FROM Staging_Catalogo WHERE EndpointID=@ep AND ClaveNegocio='99'", new { ep }));
    }

    // ── Encuentro MANUAL ↔ AUTO (el override MANUAL gana) ───────────────────────

    [Fact]
    public async Task UpsertCatalogo_FilaManualEnDesacuerdo_NoLaPisa()
    {
        var ep = CrearEndpointCatalogo();
        await _repo.CargarCatalogoManualAsync(ep, "3710", Manual(("10", "MANUAL-override")), "admin");

        // Captura AUTO con valor DISTINTO para la misma clave => desacuerdo (conflicto flaggeado, no pisado).
        var r = await _repo.UpsertCatalogoAsync(ep, "3710", Json(("10", "DNI-AUTO")), 100);

        // El conflicto NO se refleja en Nuevos/Modificados/SinCambios (sólo se loggea como warning).
        Assert.Equal(1, r.Recibidos);
        Assert.Equal(0, r.Nuevos);
        Assert.Equal(0, r.Modificados);
        Assert.Equal(0, r.SinCambios);

        using var conn = Open();
        Assert.Equal("MANUAL", await conn.ExecuteScalarAsync<string>(
            "SELECT Origen FROM Staging_Catalogo WHERE EndpointID=@ep AND ClaveNegocio='10'", new { ep }));
        Assert.Equal("MANUAL-override", await conn.ExecuteScalarAsync<string>(
            "SELECT Value002 FROM Staging_Catalogo WHERE EndpointID=@ep AND ClaveNegocio='10'", new { ep }));
    }

    [Fact]
    public async Task UpsertCatalogo_FilaManualEnAcuerdo_CuentaSinCambios_Y_SigueManual()
    {
        var ep = CrearEndpointCatalogo();
        await _repo.CargarCatalogoManualAsync(ep, "3710", Manual(("10", "DNI")), "admin");

        // Captura AUTO con el MISMO contenido => acuerdo (sinCambios); la fila NO se convierte a AUTO.
        var r = await _repo.UpsertCatalogoAsync(ep, "3710", Json(("10", "DNI")), 100);

        Assert.Equal(1, r.SinCambios);
        Assert.Equal(0, r.Modificados);
        using var conn = Open();
        Assert.Equal("MANUAL", await conn.ExecuteScalarAsync<string>(
            "SELECT Origen FROM Staging_Catalogo WHERE EndpointID=@ep AND ClaveNegocio='10'", new { ep }));
    }

    // ── Carga manual (endpoints virtuales / correcciones) ───────────────────────

    [Fact]
    public async Task CargarCatalogoManual_InsertaComoManual_SinLote()
    {
        var ep = CrearEndpointCatalogo(sinApi: true);

        var r = await _repo.CargarCatalogoManualAsync(ep, "3710", Manual(("7", "Tipo manual")), "admin");

        Assert.Equal(1, r.Nuevos);
        using var conn = Open();
        Assert.Equal("MANUAL", await conn.ExecuteScalarAsync<string>(
            "SELECT Origen FROM Staging_Catalogo WHERE EndpointID=@ep AND ClaveNegocio='7'", new { ep }));
        Assert.Equal("admin", await conn.ExecuteScalarAsync<string>(
            "SELECT ModificadoPor FROM Staging_Catalogo WHERE EndpointID=@ep AND ClaveNegocio='7'", new { ep }));
        // Una fila manual no pertenece a ningún lote => UltimoLoteID NULL (el retire nunca la toca).
        Assert.Null(await conn.ExecuteScalarAsync<long?>(
            "SELECT UltimoLoteID FROM Staging_Catalogo WHERE EndpointID=@ep AND ClaveNegocio='7'", new { ep }));
        Assert.Equal("Tipo manual", await conn.ExecuteScalarAsync<string>(
            "SELECT Value002 FROM Staging_Catalogo WHERE EndpointID=@ep AND ClaveNegocio='7'", new { ep }));
    }

    [Fact]
    public async Task CargarCatalogoManual_OverrideSobreAuto_GanaManual()
    {
        var ep = CrearEndpointCatalogo();
        await _repo.UpsertCatalogoAsync(ep, "3710", Json(("10", "DNI-AUTO")), 100);

        var r = await _repo.CargarCatalogoManualAsync(ep, "3710", Manual(("10", "DNI-corregido")), "admin");

        Assert.Equal(1, r.Modificados);
        using var conn = Open();
        Assert.Equal("MANUAL", await conn.ExecuteScalarAsync<string>(
            "SELECT Origen FROM Staging_Catalogo WHERE EndpointID=@ep AND ClaveNegocio='10'", new { ep }));
        Assert.Equal("DNI-corregido", await conn.ExecuteScalarAsync<string>(
            "SELECT Value002 FROM Staging_Catalogo WHERE EndpointID=@ep AND ClaveNegocio='10'", new { ep }));
    }

    [Theory]
    [InlineData("DNI")]
    [InlineData("Descripción corregida")]
    public async Task CargarCatalogoManual_ReponeRetirada_PreservaIdentidadYAuditoria(string descripcion)
    {
        var ep = CrearEndpointCatalogo();
        await _repo.UpsertCatalogoAsync(ep, "3710", Json(("10", "DNI")), 100);
        await _repo.CargarCatalogoManualAsync(ep, "3710", Manual(("10", "DNI")), "autor-original");
        var eq = Equivalencia(); eq.EndpointIDDestino = ep;
        var eqId = await _repo.SaveCodigoEquivalenciaAsync(eq);
        await _repo.SetCodigoEquivalenciaVigenciaAsync(eqId, false);
        await _repo.LimpiarCatalogoAsync(ep, "3710");
        using (var conn = Open())
            conn.Execute("UPDATE Staging_Catalogo SET FechaUltima='2000-01-01 00:00:00' WHERE EndpointID=@ep", new { ep });
        var anterior = Assert.Single(await _repo.GetCatalogoAsync(ep, "3710", false));

        var r = await _repo.CargarCatalogoManualAsync(ep, "3710", Manual(("10", descripcion)), "reposición");

        Assert.Equal(1, r.Modificados);
        Assert.Equal(1, r.Insertados);
        Assert.Equal(0, r.Nuevos);
        Assert.Equal(0, r.SinCambios);
        var actual = Assert.Single(await _repo.GetCatalogoAsync(ep, "3710"));
        Assert.Equal(anterior.CatalogoID, actual.CatalogoID);
        Assert.Equal(anterior.ClaveNegocio, actual.ClaveNegocio);
        Assert.Equal(anterior.FechaPrimera, actual.FechaPrimera);
        Assert.Equal(100, actual.UltimoLoteID);
        Assert.Equal(descripcion, actual.Campos["description"]);
        Assert.Equal("MANUAL", actual.Origen);
        Assert.Equal("reposición", actual.ModificadoPor);
        Assert.True(actual.FechaUltima > anterior.FechaUltima);
        Assert.Empty(await _repo.GetCodigoEquivalenciasAsync("3710"));
    }

    [Fact]
    public async Task CargarCatalogoManual_VigenteIdentica_NoModificaAuditoria()
    {
        var ep = CrearEndpointCatalogo();
        await _repo.CargarCatalogoManualAsync(ep, "3710", Manual(("10", "DNI")), "autor-original");
        var antes = Assert.Single(await _repo.GetCatalogoAsync(ep, "3710"));
        var r = await _repo.CargarCatalogoManualAsync(ep, "3710", Manual(("10", "DNI")), "otro-autor");
        Assert.Equal(1, r.SinCambios);
        Assert.Equal(0, r.Modificados);
        Assert.Equal(0, r.Insertados);
        var despues = Assert.Single(await _repo.GetCatalogoAsync(ep, "3710"));
        Assert.Equal(antes.CatalogoID, despues.CatalogoID);
        Assert.Equal(antes.FechaUltima, despues.FechaUltima);
        Assert.Equal("autor-original", despues.ModificadoPor);
    }

    [Fact]
    public async Task CargarCatalogoManual_Reposicion_AislaEndpointYTenant()
    {
        var ep = CrearEndpointCatalogo();
        var otro = CrearEndpointCatalogo();
        foreach (var (endpoint, tenant) in new[] { (ep, "3710"), (ep, "5180"), (otro, "3710") })
        {
            await _repo.CargarCatalogoManualAsync(endpoint, tenant, Manual(("10", "DNI")), "original");
            await _repo.LimpiarCatalogoAsync(endpoint, tenant);
        }
        await _repo.CargarCatalogoManualAsync(ep, "3710", Manual(("10", "DNI")), "reposición");
        Assert.Single(await _repo.GetCatalogoAsync(ep, "3710"));
        Assert.Empty(await _repo.GetCatalogoAsync(ep, "5180"));
        Assert.Empty(await _repo.GetCatalogoAsync(otro, "3710"));
        Assert.False(Assert.Single(await _repo.GetCatalogoAsync(ep, "5180", false)).EsVigente);
        Assert.False(Assert.Single(await _repo.GetCatalogoAsync(otro, "3710", false)).EsVigente);
    }

    [Theory]
    [InlineData("DNI")]
    [InlineData("Distinto")]
    public async Task CapturaAuto_NoReponeManualRetirada(string descripcion)
    {
        var ep = CrearEndpointCatalogo();
        await _repo.CargarCatalogoManualAsync(ep, "3710", Manual(("10", "DNI")), "original");
        await _repo.LimpiarCatalogoAsync(ep, "3710");
        await _repo.UpsertCatalogoAsync(ep, "3710", Json(("10", descripcion)), 101);
        Assert.Empty(await _repo.GetCatalogoAsync(ep, "3710"));
        var fila = Assert.Single(await _repo.GetCatalogoAsync(ep, "3710", false));
        Assert.Equal("DNI", fila.Campos["description"]);
        Assert.Equal("MANUAL", fila.Origen);
        Assert.Equal("original", fila.ModificadoPor);
        Assert.Null(fila.UltimoLoteID);
    }

    // ── LimpiarCatalogoAsync: acción EXPLÍCITA (no es la purga histórica) ────────

    [Fact]
    public async Task LimpiarCatalogo_BajaLogica_PorDefecto()
    {
        var ep = CrearEndpointCatalogo();
        await _repo.UpsertCatalogoAsync(ep, "3710", Json(("10", "DNI"), ("20", "CUIL")), 100);

        var afectados = await _repo.LimpiarCatalogoAsync(ep, "3710");

        Assert.Equal(2, afectados);
        using var conn = Open();
        Assert.Equal(0, await conn.ExecuteScalarAsync<int>(
            "SELECT COALESCE(SUM(EsVigente),0) FROM Staging_Catalogo WHERE EndpointID=@ep", new { ep }));
        // Baja lógica: las filas siguen físicamente.
        Assert.Equal(2, await conn.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM Staging_Catalogo WHERE EndpointID=@ep", new { ep }));
    }

    [Fact]
    public async Task LimpiarCatalogo_HardDelete_BorraFisicamente()
    {
        var ep = CrearEndpointCatalogo();
        await _repo.UpsertCatalogoAsync(ep, "3710", Json(("10", "DNI")), 100);

        var afectados = await _repo.LimpiarCatalogoAsync(ep, "3710", hardDelete: true);

        Assert.Equal(1, afectados);
        using var conn = Open();
        Assert.Equal(0, await conn.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM Staging_Catalogo WHERE EndpointID=@ep", new { ep }));
    }

    // ── Endpoint virtual (SinApi): excluido de toda captura ─────────────────────

    [Fact]
    public async Task Ingest_EndpointVirtualSinApi_OmiteCaptura_SinLlamarHttp()
    {
        var ep = CrearEndpointCatalogo(sinApi: true);
        var http = new HttpRegistro();
        var execLogger = new ExecutionLogger(_repo);
        var auth = new AuthProviderFactory(new SinRed(), execLogger, _repo, new AuthLocks());
        var engine = new PaginationEngine(_repo, execLogger, http, auth, NullLogger<PaginationEngine>.Instance);
        var ctx = new IntegrationContext
        {
            LoteID = 1,
            InterfaceID = 1,
            NombreInterface = "CATALOGO virtual",
            SistemaOrigen = "VISMA",
        };

        var result = await engine.IngestAsync(ctx, ep, "3710", modoIncremental: false);

        // Retorna vacío y NO toca la red (el guard de SinApi retorna antes de construir headers/HTTP).
        Assert.Equal(0, result.TotalRegistros);
        Assert.Equal(0, result.PaginasOK);
        Assert.False(result.TieneErrores);
        Assert.Empty(http.Urls);
    }

    // ── F2.5: crosswalk, referencias y construcción del payload ──────────────────

    static ConfigCodigoEquivalencia Equivalencia(string codigo = "cuil", string valor = "10",
        string tenant = "3710", string campo = "idType") => new()
    {
        DominioID = 1, TenantId = tenant, CampoLogico = campo, CodigoOrigen = codigo,
        ValorDestino = valor, Origen = "MANUAL", ModificadoPor = "prueba"
    };

    static TransformMapping Xlate(string campo = "idType") => new()
    {
        CampoDestino = campo, EndpointIDOrigen = 48, NombreCampoOrigen = "cardType",
        Transformacion = $"xlate:documentType:{campo}", RutaDestino = "documents[]"
    };

    [Fact]
    public async Task Crosswalk_ResuelveTuplaDocumento_ConviveConMap_YRespetaTenant()
    {
        await _repo.SaveCodigoEquivalenciaAsync(Equivalencia());
        await _repo.SaveCodigoEquivalenciaAsync(Equivalencia(valor: "3", campo: "idCountry"));
        await _repo.SaveCodigoEquivalenciaAsync(Equivalencia(valor: "99", tenant: "5180"));
        var mappings = new[] { Xlate(), Xlate("idCountry"), new TransformMapping
        { CampoDestino = "gender", ValorConstante = "M", Transformacion = "map:M=1,F=2" } };
        var resolver = await CrosswalkResolver.CargarAsync(_repo, mappings, "3710");
        var raiz = EntidadJsonBuilder.ConstruirEntidad(mappings, new List<StagingRow>
        { new() { EndpointID = 48, Campos = new() { ["cardType"] = " CUIL " } } }, resolver);
        Assert.Equal(10L, raiz["documents"]![0]!["idType"]!.GetValue<long>());
        Assert.Equal(3L, raiz["documents"]![0]!["idCountry"]!.GetValue<long>());
        Assert.Equal(1L, raiz["gender"]!.GetValue<long>());
        var otro = await CrosswalkResolver.CargarAsync(_repo, mappings, "5180");
        Assert.Equal("99", otro.Resolver("documentType", "idType", "cuil"));
        Assert.Null(otro.Resolver("documentType", "idCountry", "cuil"));
        Assert.True((await CrosswalkResolver.CargarAsync(_repo, mappings, null)).EstaVacio);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task Crosswalk_ClaveVacia_ResuelveDefault(string? codigo)
    {
        await _repo.SaveCodigoEquivalenciaAsync(Equivalencia(codigo: "", valor: "1"));
        var resolver = await CrosswalkResolver.CargarAsync(_repo, new[] { Xlate() }, "3710");
        Assert.Equal("1", resolver.Resolver("documentType", "idType", codigo));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("00123")]
    [InlineData("Sin traducción")]
    public async Task Crosswalk_SinCoincidencia_ConservaCrudoYTipo_EmiteAviso(string? codigo)
    {
        var avisos = new List<string>();
        var resolver = await CrosswalkResolver.CargarAsync(_repo, new[] { Xlate() }, "3710",
            avisarFaltante: (d, c) => avisos.Add($"{d}:{c}"));
        var raiz = EntidadJsonBuilder.ConstruirEntidad(new[] { Xlate() }, new List<StagingRow>
        { new() { EndpointID = 48, Campos = new() { ["cardType"] = codigo } } }, resolver);
        Assert.Equal(codigo, raiz["documents"]![0]!["idType"]?.GetValue<string>());
        resolver.Resolver("documentType", "idType", codigo);
        Assert.Equal("documentType:idType", Assert.Single(avisos));
    }

    [Fact]
    public async Task Crosswalk_BajaYReposicion_NoBorra_YNoCargaInactivas()
    {
        var id = await _repo.SaveCodigoEquivalenciaAsync(Equivalencia());
        await _repo.SetCodigoEquivalenciaVigenciaAsync(id, false, "baja");
        Assert.Empty(await _repo.GetCodigoEquivalenciasAsync("3710"));
        Assert.Single(await _repo.GetCodigoEquivalenciasAsync("3710", soloVigentes: false));
        Assert.True((await CrosswalkResolver.CargarAsync(_repo, new[] { Xlate() }, "3710")).EstaVacio);
        await _repo.SetCodigoEquivalenciaVigenciaAsync(id, true, "reposición");
        var fila = Assert.Single(await _repo.GetCodigoEquivalenciasAsync("3710"));
        Assert.Equal(id, fila.EquivalenciaID);
        Assert.Equal("reposición", fila.ModificadoPor);
        Assert.NotNull(fila.FechaCreacion);
        Assert.NotNull(fila.FechaModificacion);
    }

    [Fact]
    public async Task Crosswalk_Flip_AcuerdoPromueve_ConflictoPreserva_Idempotente()
    {
        await _repo.SaveCodigoEquivalenciaAsync(Equivalencia());
        await _repo.SaveCodigoEquivalenciaAsync(Equivalencia(codigo: "DNI", valor: "99"));
        var propuestas = new[] { Equivalencia(), Equivalencia(codigo: "DNI", valor: "1"),
            Equivalencia(codigo: "otro", valor: "2") };
        var r = await _repo.ReconciliarCrosswalkAsync(propuestas, "captura");
        Assert.Equal(new CrosswalkFlipResult(1, 1, 0, 0, 1), r);
        var filas = await _repo.GetCodigoEquivalenciasAsync("3710");
        Assert.Equal("AUTO", filas.Single(e => e.CodigoOrigen == "cuil").Origen);
        Assert.Equal("captura", filas.Single(e => e.CodigoOrigen == "cuil").ModificadoPor);
        Assert.Equal("99", filas.Single(e => e.CodigoOrigen == "DNI").ValorDestino);
        Assert.Equal("MANUAL", filas.Single(e => e.CodigoOrigen == "DNI").Origen);
        Assert.Equal(new CrosswalkFlipResult(0, 0, 0, 2, 1),
            await _repo.ReconciliarCrosswalkAsync(propuestas, "captura"));
        propuestas[2].ValorDestino = "3";
        Assert.Equal(1, (await _repo.ReconciliarCrosswalkAsync(propuestas)).Modificados);
    }

    [Fact]
    public async Task Crosswalk_ReferenciaValida_AceptaSoloClaveVigenteDelTenant()
    {
        var ep = CrearEndpointCatalogo();
        await _repo.UpsertCatalogoAsync(ep, "3710", Json(("10", "CUIL")), 100);
        var eq = Equivalencia();
        eq.EndpointIDDestino = ep;
        var id = await _repo.SaveCodigoEquivalenciaAsync(eq);
        eq.ValorDestino = "CUIL";
        await Assert.ThrowsAsync<InvalidOperationException>(() => _repo.SaveCodigoEquivalenciaAsync(eq));
        eq.ValorDestino = "10";
        eq.TenantId = "5180";
        await Assert.ThrowsAsync<InvalidOperationException>(() => _repo.SaveCodigoEquivalenciaAsync(eq));
        eq.TenantId = "3710";
        await _repo.LimpiarCatalogoAsync(ep, "3710");
        await Assert.ThrowsAsync<InvalidOperationException>(() => _repo.SaveCodigoEquivalenciaAsync(eq));
        await _repo.SetCodigoEquivalenciaVigenciaAsync(id, false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _repo.SetCodigoEquivalenciaVigenciaAsync(id, true));
        Assert.Equal("10", Assert.Single(await _repo.GetCodigoEquivalenciasAsync("3710", soloVigentes: false)).ValorDestino);
    }

    [Fact]
    public async Task Crosswalk_CatalogoManual_ValidaEstructuralmente()
    {
        var ep = CrearEndpointCatalogo(sinApi: true);
        await _repo.CargarCatalogoManualAsync(ep, "3710", Manual(("10", "Manual")), "operador");
        var eq = Equivalencia();
        eq.EndpointIDDestino = ep;
        Assert.True(await _repo.SaveCodigoEquivalenciaAsync(eq) > 0);
        var fila = Assert.Single(await _repo.GetCatalogoAsync(ep, "3710"));
        Assert.Equal("Manual", fila.Campos["description"]);
        Assert.Equal("MANUAL", fila.Origen);
        Assert.Equal("operador", fila.ModificadoPor);
        Assert.Null(fila.UltimoLoteID);
        Assert.NotNull(fila.FechaPrimera);
        Assert.Empty(await _repo.GetCatalogoAsync(ep, "5180"));
        await _repo.LimpiarCatalogoAsync(ep, "3710");
        Assert.Empty(await _repo.GetCatalogoAsync(ep, "3710"));
        Assert.False(Assert.Single(await _repo.GetCatalogoAsync(ep, "3710", false)).EsVigente);
    }

    [Fact]
    public async Task Crosswalk_ClaveGuardada_NoSeRenombraSilenciosamente()
    {
        var eq = Equivalencia();
        eq.EquivalenciaID = await _repo.SaveCodigoEquivalenciaAsync(eq);
        eq.CodigoOrigen = "DNI";
        await Assert.ThrowsAsync<InvalidOperationException>(() => _repo.SaveCodigoEquivalenciaAsync(eq));
        Assert.Single(await _repo.GetCodigoEquivalenciasAsync("3710"));
    }

    [Fact]
    public async Task Crosswalk_SinToken_NoConsultaTablasNuevas()
    {
        using var conn = Open();
        conn.Execute("DROP TABLE Config_CodigoEquivalencias; DROP TABLE Config_CatalogoDominios;");
        var resolver = await CrosswalkResolver.CargarAsync(_repo,
            new[] { new TransformMapping { Transformacion = "map:M=1,F=2" } }, "3710");
        Assert.True(resolver.EstaVacio);
    }

    [Fact]
    public async Task CapturaCompleta_RevalidaCrosswalk_PromueveSoloReferenciasAutoConfirmadas()
    {
        var ep = CrearEndpointCatalogo();
        await _repo.UpsertCatalogoAsync(ep, "3710", Json(("10", "CUIL"), ("99", "Anterior")), 100);
        await _repo.UpsertCatalogoAsync(ep, "5180", Json(("10", "Otro tenant")), 100);
        var valida = Equivalencia(); valida.EndpointIDDestino = ep;
        var retirada = Equivalencia(codigo: "otra", valor: "99"); retirada.EndpointIDDestino = ep;
        var otroTenant = Equivalencia(tenant: "5180"); otroTenant.EndpointIDDestino = ep;
        await _repo.SaveCodigoEquivalenciaAsync(valida);
        await _repo.SaveCodigoEquivalenciaAsync(retirada);
        await _repo.SaveCodigoEquivalenciaAsync(otroTenant);
        await _repo.UpsertCatalogoAsync(ep, "3710", Json(("10", "CUIL")), 101);
        Assert.Equal(1, await _repo.RetirarCatalogoAusentesAsync(ep, "3710", 101));
        var filas = await _repo.GetCodigoEquivalenciasAsync("3710");
        Assert.Equal("AUTO", filas.Single(e => e.CodigoOrigen == "cuil").Origen);
        Assert.Equal("catalogo-lote-101", filas.Single(e => e.CodigoOrigen == "cuil").ModificadoPor);
        Assert.Equal("MANUAL", filas.Single(e => e.CodigoOrigen == "otra").Origen);
        Assert.Equal("MANUAL", Assert.Single(await _repo.GetCodigoEquivalenciasAsync("5180")).Origen);
    }

    [Fact]
    public async Task Simulacion_Crosswalk_NoTocaPendientesDeOtrosLotes_NiRed()
    {
        var ep = CrearEndpointCatalogo();
        using (var conn = Open())
        {
            conn.Execute("INSERT INTO Config_Interfaces (InterfaceID,NombreInterface) VALUES (1,'Prueba');");
            conn.Execute("INSERT INTO Log_ExecutionBatches (LoteID,InterfaceID,SistemaOrigen,NombreInterface) VALUES (100,1,'TEST','Prueba'),(101,1,'TEST','Prueba');");
        }
        await _repo.EnqueueOutboundAsync(100, 1, ep, "{}");
        await _repo.EnqueueOutboundAsync(101, 1, ep, "{}");
        var http = new HttpRegistro();
        var auth = new AuthProviderFactory(new SinRed(), new ExecutionLogger(_repo), _repo, new AuthLocks());
        var dispatcher = new OutboundDispatcher(_repo, http, auth, NullLogger<OutboundDispatcher>.Instance);
        var ctx = new IntegrationContext { LoteID = 100, InterfaceID = 1,
            Parametros = new Dictionary<string, string> { ["dryRun"] = "true" } };
        var r = await dispatcher.DispatchAsync(ctx, ep, "3710");
        Assert.Equal(1, r.EnCola);
        Assert.Equal(0, r.Enviados);
        Assert.Empty(http.Urls);
        Assert.Equal("SIMULADO", Assert.Single(await _repo.GetLotePayloadsAsync(100)).Estado);
        Assert.Equal("PENDIENTE", Assert.Single(await _repo.GetLotePayloadsAsync(101)).Estado);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task CapturaPaginada_Completa_RespetaBaseYRetiraSoloTenantActual(int inicial)
    {
        var (ep, ctx) = PrepararCaptura(inicial);
        await _repo.UpsertCatalogoAsync(ep, "3710", Json(("99", "Anterior")), 100);
        await _repo.UpsertCatalogoAsync(ep, "otro", Json(("99", "Otro")), 100);
        await _repo.CargarCatalogoManualAsync(ep, "3710", Manual(("88", "Manual")), "operador");
        var http = new PaginasSimuladas(
            Pagina(inicial, 3, Json(("1", "Uno"), ("2", "Dos"))),
            Pagina(inicial + 1, 3, Json(("3", "Tres"))));
        var result = await MotorCaptura(http).IngestAsync(ctx, ep, "3710", false);
        Assert.False(result.TieneErrores);
        Assert.Equal(2, result.PaginasOK);
        Assert.Equal(3, result.Auditoria.Recibidos);
        Assert.Equal(2, http.Urls.Count);
        Assert.Contains($"pageNumber={inicial}&pageSize=2", http.Urls[0]);
        Assert.Contains($"pageNumber={inicial + 1}&pageSize=2", http.Urls[1]);
        var filas = await _repo.GetCatalogoAsync(ep, "3710", false);
        Assert.False(filas.Single(f => f.ClaveNegocio == "99").EsVigente);
        Assert.True(filas.Single(f => f.ClaveNegocio == "88").EsVigente);
        Assert.True(Assert.Single(await _repo.GetCatalogoAsync(ep, "otro")).EsVigente);
    }

    [Theory]
    [InlineData("duplicada")]
    [InlineData("vacia")]
    [InlineData("pagina-repetida")]
    [InlineData("total-cambiante")]
    [InlineData("total-ausente")]
    [InlineData("menos-filas")]
    [InlineData("mas-filas")]
    [InlineData("nodo-null")]
    [InlineData("http")]
    public async Task CapturaPaginada_Incompleta_NoRetiraAusentes(string caso)
    {
        var (ep, ctx) = PrepararCaptura(0);
        await _repo.UpsertCatalogoAsync(ep, "3710", Json(("99", "Conservar")), 100);
        var segunda = caso switch
        {
            "duplicada" => Pagina(1, 3, Json(("1", "Repetida"))),
            "vacia" => Pagina(1, 3, Json(("", "Sin clave"))),
            "pagina-repetida" => Pagina(0, 3, Json(("3", "Tres"))),
            "total-cambiante" => Pagina(1, 4, Json(("3", "Tres"))),
            "total-ausente" => "{\"pageNumber\":1,\"paginatedList\":[]}",
            "menos-filas" => Pagina(1, 3, "[]"),
            "mas-filas" => Pagina(1, 3, Json(("3", "Tres"), ("4", "Cuatro"))),
            "nodo-null" => Pagina(1, 3, "null"),
            _ => "HTTP_ERROR"
        };
        var http = new PaginasSimuladas(Pagina(0, 3, Json(("1", "Uno"), ("2", "Dos"))), segunda);
        var result = await MotorCaptura(http).IngestAsync(ctx, ep, "3710", false);
        Assert.True(result.TieneErrores);
        Assert.Equal(1, result.PaginasError);
        Assert.Equal(2, http.Urls.Count);
        Assert.True((await _repo.GetCatalogoAsync(ep, "3710", false)).Single(f => f.ClaveNegocio == "99").EsVigente);
    }

    [Fact]
    public async Task CapturaPaginada_DeshabilitadaConTotalParcial_NoRetira()
    {
        var (ep, ctx) = PrepararCaptura(0);
        using (var conn = Open()) conn.Execute("UPDATE Config_Endpoints SET SoportaPaginacion=0 WHERE EndpointID=@ep", new { ep });
        await _repo.UpsertCatalogoAsync(ep, "3710", Json(("99", "Conservar")), 100);
        var result = await MotorCaptura(new PaginasSimuladas(Pagina(0, 3, Json(("1", "Uno"), ("2", "Dos")))))
            .IngestAsync(ctx, ep, "3710", false);
        Assert.True(result.TieneErrores);
        Assert.Equal("99", Assert.Single(await _repo.GetCatalogoAsync(ep, "3710")).ClaveNegocio);
    }

    (int Endpoint, IntegrationContext Contexto) PrepararCaptura(int inicial)
    {
        var ep = CrearEndpointCatalogo();
        using var conn = Open();
        conn.Execute("""
            UPDATE Config_Endpoints SET SoportaPaginacion=1, TipoPaginacion='PAGE_NUMBER',
              PaginaInicial=@inicial, TamanoPagina=2, NombreParamPagina='pageNumber', NombreParamTamano='pageSize',
              JSONPath_PaginaActual='$.pageNumber', JSONPath_TotalRegistros='$.quantity', JSONPath_NodosDatos='$.paginatedList'
              WHERE EndpointID=@ep;
            INSERT INTO Config_Interfaces (InterfaceID,NombreInterface) VALUES (1,'Catálogo de prueba');
            INSERT INTO Log_ExecutionBatches (LoteID,InterfaceID,SistemaOrigen,NombreInterface,ModoEjecucion)
              VALUES (101,1,'TEST','Catálogo de prueba','SIMULACIÓN');
            """, new { ep, inicial });
        return (ep, new IntegrationContext { LoteID = 101, InterfaceID = 1,
            Parametros = new Dictionary<string, string> { ["dryRun"] = "true" } });
    }

    PaginationEngine MotorCaptura(IHttpEngine http)
    {
        var logger = new ExecutionLogger(_repo);
        return new PaginationEngine(_repo, logger, http,
            new AuthProviderFactory(new SinRed(), logger, _repo, new AuthLocks()), NullLogger<PaginationEngine>.Instance);
    }

    static string Pagina(int numero, int total, string datos) =>
        $"{{\"pageNumber\":{numero},\"quantity\":{total},\"paginatedList\":{datos}}}";

    sealed class PaginasSimuladas(params string[] respuestas) : IHttpEngine
    {
        public List<string> Urls { get; } = new();
        public Task<HttpResponse> SendAsync(string url, string method, Dictionary<string, string> headers,
            string? body = null, CancellationToken cancellationToken = default)
        {
            Assert.Equal("GET", method);
            Assert.Equal("3710", headers["X-Tenant-Id"]);
            Assert.True(Urls.Count < respuestas.Length, "Se solicitó una página adicional.");
            var respuesta = respuestas[Urls.Count];
            Urls.Add(url);
            return Task.FromResult(new HttpResponse { StatusCode = respuesta == "HTTP_ERROR" ? 500 : 200, Body = respuesta });
        }
    }

    // ── Fakes ───────────────────────────────────────────────────────────────────

    /// <summary>IHttpEngine que registra las URLs llamadas (para probar que NO se llama HTTP).</summary>
    sealed class HttpRegistro : IHttpEngine
    {
        public List<string> Urls { get; } = new();
        public Task<HttpResponse> SendAsync(string url, string method, Dictionary<string, string> headers,
            string? body = null, CancellationToken cancellationToken = default)
        {
            Urls.Add(url);
            return Task.FromResult(new HttpResponse { StatusCode = 200, Body = "{\"data\":[]}" });
        }
    }

    /// <summary>IHttpClientFactory que lanza: garantiza que no haya red real en la prueba.</summary>
    sealed class SinRed : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            throw new InvalidOperationException("No se permite red real en estas pruebas.");
    }
}

/// <summary>
/// Whitelist anti-inyección de <c>Config_Endpoints.TablaStagingDestino</c> (sección B del plan).
/// El nombre de tabla NUNCA se interpola en SQL: <see cref="StagingSchema.NormalizarTablaStaging"/>
/// valida contra la whitelist y lanza (fail-closed) ante cualquier identificador no permitido.
/// </summary>
public sealed class StagingSchemaWhitelistTests
{
    [Fact]
    public void NormalizarTablaStaging_AceptaCanonical_PrefijoDbo_Y_DefaultGenericData()
    {
        Assert.Equal("Staging_GenericData", StagingSchema.NormalizarTablaStaging("Staging_GenericData"));
        Assert.Equal("Staging_Catalogo", StagingSchema.NormalizarTablaStaging("Staging_Catalogo"));
        // Tolera el prefijo de esquema SQL Server y casing/espacios (devuelve el canónico estable).
        Assert.Equal("Staging_Catalogo", StagingSchema.NormalizarTablaStaging("dbo.Staging_Catalogo"));
        Assert.Equal("Staging_Catalogo", StagingSchema.NormalizarTablaStaging("  staging_catalogo  "));
        // Null/vacío => default al staging genérico (retrocompatible).
        Assert.Equal("Staging_GenericData", StagingSchema.NormalizarTablaStaging(null));
        Assert.Equal("Staging_GenericData", StagingSchema.NormalizarTablaStaging("   "));
    }

    [Fact]
    public void NormalizarTablaStaging_RechazaIdentificadorNoPermitido_FailClosed()
    {
        // Cualquier valor fuera de la whitelist lanza: un intento de inyección nunca llega a SQL.
        Assert.Throws<InvalidOperationException>(() =>
            StagingSchema.NormalizarTablaStaging("Staging_GenericData; DROP TABLE Config_Endpoints"));
        Assert.Throws<InvalidOperationException>(() =>
            StagingSchema.NormalizarTablaStaging("Staging_Catalogo--"));
        Assert.Throws<InvalidOperationException>(() =>
            StagingSchema.NormalizarTablaStaging("OtraTabla"));
    }

    [Fact]
    public void EsTablaCatalogo_DiscriminaCatalogoDeGenerico()
    {
        Assert.True(StagingSchema.EsTablaCatalogo("Staging_Catalogo"));
        Assert.True(StagingSchema.EsTablaCatalogo("dbo.Staging_Catalogo"));
        Assert.False(StagingSchema.EsTablaCatalogo("Staging_GenericData"));
        Assert.False(StagingSchema.EsTablaCatalogo(null));
    }
}
