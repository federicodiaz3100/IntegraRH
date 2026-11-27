using Microsoft.Data.Sqlite;
using IntegraRH.Data.Repositories;
using IntegraRH.Engine.Orchestration;
using IntegraRH.Core.Models;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Base temporal con Config_FieldMappings + Staging_GenericData (Value001/Value002)
/// para probar {{collect:...}} y GetStagingFieldValuesAsync.
/// </summary>
public sealed class CollectTestDb : IDisposable
{
    public string DbPath { get; }
    public string ConnectionString { get; }
    public SqliteRepository Repo { get; }

    public CollectTestDb()
    {
        DbPath = TestDb.NewTempDbPath();
        TestDb.CreatePlain(DbPath);
        ConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DbPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString();
        Repo = new SqliteRepository(ConnectionString);
        // Config_FieldMappings ya forma parte del schema canónico del fixture (TestDb.CreatePlain).
    }

    public void Mapping(int endpointID, string jsonPath, string columna, string nombreCampo, bool activo = true)
    {
        using var conn = new SqliteConnection(ConnectionString);
        conn.Open();
        TestDb.Exec(conn,
            "INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, NombreCampoDestino, EsActivo) " +
            "VALUES ($e,$j,$c,$n,$a)",
            ("$e", endpointID), ("$j", jsonPath), ("$c", columna), ("$n", nombreCampo), ("$a", activo ? 1 : 0));
    }

    public void Fila(int endpointID, long loteID, string? value001, string? value002)
    {
        using var conn = new SqliteConnection(ConnectionString);
        conn.Open();
        TestDb.Exec(conn,
            "INSERT INTO Staging_GenericData (EndpointID, LoteID, Value001, Value002) VALUES ($e,$l,$v1,$v2)",
            ("$e", endpointID), ("$l", loteID), ("$v1", value001 ?? (object)DBNull.Value), ("$v2", value002 ?? (object)DBNull.Value));
    }

    /// <summary>
    /// Encola y despacha una alta (outbound ENVIADO) hacia <paramref name="endpointIDDestino"/> cuyo
    /// PayloadJSON lleva el legajo y cuya RespuestaDestino trae el id nuevo. Alimenta el fallback
    /// {{collect:...@alta:&lt;ep&gt;}} cuando el snapshot aún no contiene al legajo recién creado.
    /// </summary>
    public void Alta(int endpointIDDestino, string payloadJson, string? respuestaDestino, string estado = "ENVIADO")
    {
        using var conn = new SqliteConnection(ConnectionString);
        conn.Open();
        TestDb.Exec(conn,
            "INSERT INTO Outbound_PayloadQueue (LoteID, InterfaceID, EndpointID_Destino, PayloadJSON, Estado, RespuestaDestino) " +
            "VALUES (1, 1, $d, $p, $s, $r)",
            ("$d", endpointIDDestino), ("$p", payloadJson), ("$s", estado),
            ("$r", (object?)respuestaDestino ?? DBNull.Value));
    }

    public void Dispose() => TestDb.CleanupDb(DbPath);
}

public sealed class GetStagingFieldValuesTests : IDisposable
{
    private readonly CollectTestDb _db = new();
    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task ValoresDistinct_DelUltimoLote_SinVacios_Ordenados()
    {
        _db.Mapping(16, "$.id", "Value001", "employeeId");
        _db.Fila(16, 100, "VIEJO", null);            // lote anterior → ignorado
        _db.Fila(16, 101, "B", null);
        _db.Fila(16, 101, "A", null);
        _db.Fila(16, 101, "A", null);                // duplicado → una vez
        _db.Fila(16, 101, null, null);               // NULL → excluido
        _db.Fila(16, 101, "  ", null);               // vacío/espacios → excluido
        _db.Fila(99, 101, "OTRO_ENDPOINT", null);    // otro endpoint → ignorado

        var valores = await _db.Repo.GetStagingFieldValuesAsync(16, "employeeId");

        Assert.Equal(new[] { "A", "B" }, valores);   // DISTINCT + ORDER BY
    }

    [Fact]
    public async Task FiltroDeIgualdad_RestringePorOtroCampo()
    {
        _db.Mapping(16, "$.id", "Value001", "employeeId");
        _db.Mapping(16, "$.cat", "Value002", "jobCategory");
        _db.Fila(16, 101, "CHOFER1", "Chofer");
        _db.Fila(16, 101, "OFICINA1", "Oficina");
        _db.Fila(16, 101, "CHOFER2", "Chofer");

        var valores = await _db.Repo.GetStagingFieldValuesAsync(
            16, "employeeId", new[] { ("jobCategory", "=", "Chofer") });

        Assert.Equal(new[] { "CHOFER1", "CHOFER2" }, valores);
    }

    [Fact]
    public async Task FiltrosOperadores_Distinto_Contiene_Comparativo_In()
    {
        _db.Mapping(16, "$.id", "Value001", "employeeId");
        _db.Mapping(16, "$.cat", "Value002", "jobCategory");
        _db.Fila(16, 101, "C1", "Chofer");
        _db.Fila(16, 101, "O1", "Oficina");
        _db.Fila(16, 101, "M1", "Móvil");
        _db.Fila(16, 101, "N1", null);   // sin categoría

        // !=  (los NULL también cuentan como "distinto de Oficina")
        Assert.Equal(new[] { "C1", "M1", "N1" }, await _db.Repo.GetStagingFieldValuesAsync(
            16, "employeeId", new[] { ("jobCategory", "!=", "Oficina") }));

        // ~= contiene (case-insensitive en SQLite para ASCII; 'ofer' está dentro de 'Chofer')
        Assert.Equal(new[] { "C1" }, await _db.Repo.GetStagingFieldValuesAsync(
            16, "employeeId", new[] { ("jobCategory", "~=", "ofer") }));

        // > comparativo textual ('Oficina' > 'N', pero 'Chofer' y 'Móvil' no)
        Assert.Equal(new[] { "O1" }, await _db.Repo.GetStagingFieldValuesAsync(
            16, "employeeId", new[] { ("jobCategory", ">", "N") }));

        // in lista
        Assert.Equal(new[] { "C1", "M1" }, await _db.Repo.GetStagingFieldValuesAsync(
            16, "employeeId", new[] { ("jobCategory", "in", "Chofer, Móvil") }));
    }

    [Fact]
    public async Task FiltroContiene_EscapaComodinesDelValor()
    {
        _db.Mapping(16, "$.id", "Value001", "employeeId");
        _db.Mapping(16, "$.pct", "Value002", "nota");
        _db.Fila(16, 101, "A", "100%");
        _db.Fila(16, 101, "B", "50x");

        // El '%' del valor NO debe actuar como comodín LIKE: solo coincide "100%"
        Assert.Equal(new[] { "A" }, await _db.Repo.GetStagingFieldValuesAsync(
            16, "employeeId", new[] { ("nota", "~=", "0%") }));
    }

    [Fact]
    public async Task EndpointSinFilas_DevuelveVacio()
    {
        _db.Mapping(16, "$.id", "Value001", "employeeId");
        Assert.Empty(await _db.Repo.GetStagingFieldValuesAsync(16, "employeeId"));
    }

    [Fact]
    public async Task CampoNoMapeado_LanzaErrorClaro()
    {
        _db.Mapping(16, "$.id", "Value001", "employeeId");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _db.Repo.GetStagingFieldValuesAsync(16, "noExiste"));
        Assert.Contains("no está mapeado", ex.Message);
    }

    [Fact]
    public async Task MapeoInactivo_LanzaError()
    {
        _db.Mapping(16, "$.id", "Value001", "employeeId", activo: false);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _db.Repo.GetStagingFieldValuesAsync(16, "employeeId"));
    }

    [Fact]
    public async Task ColumnaNoConvencional_RechazadaAunqueEsteEnMapeo()
    {
        // Defensa anti-inyección: aunque alguien escriba una columna maliciosa en el mapeo,
        // el repositorio solo acepta ValueNNN.
        _db.Mapping(16, "$.id", "Value001; DROP TABLE Staging_GenericData;--", "malo");
        _db.Fila(16, 101, "x", null);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _db.Repo.GetStagingFieldValuesAsync(16, "malo"));

        // La tabla de staging sigue intacta (no se ejecutó el SQL embebido).
        _db.Mapping(16, "$.ok", "Value001", "bueno");
        Assert.Equal(new[] { "x" }, await _db.Repo.GetStagingFieldValuesAsync(16, "bueno"));
    }

    // ── Acotado al lote en curso (collect obsoleto) ──────────────────────────

    [Fact]
    public async Task LoteActual_AcotaLaLectura_AlLoteInformado()
    {
        _db.Mapping(16, "$.id", "Value001", "employeeId");
        _db.Fila(16, 100, "VIEJO", null);
        _db.Fila(16, 101, "NUEVO", null);

        // Sin loteActual → legacy: último lote con datos.
        Assert.Equal(new[] { "NUEVO" }, await _db.Repo.GetStagingFieldValuesAsync(16, "employeeId"));

        // Con loteActual → solo ESE lote, aunque no sea el último.
        Assert.Equal(new[] { "VIEJO" }, await _db.Repo.GetStagingFieldValuesAsync(
            16, "employeeId", loteActual: 100));
    }

    [Fact]
    public async Task LoteActual_SinFilasEnEseLote_DevuelveVacio_NoReciclaElUltimo()
    {
        // Reproducción del collect obsoleto: el endpoint origen corrió en el lote actual con
        // 0 filas (ej. ep30 sin relaciones); la lectura NO debe caer al último lote con datos.
        _db.Mapping(30, "$.rel", "Value002", "relatedPersonIdExternal");
        _db.Fila(30, 762, null, "5896_d1");
        _db.Fila(30, 762, null, "5896_d2");

        Assert.Empty(await _db.Repo.GetStagingFieldValuesAsync(
            30, "relatedPersonIdExternal", loteActual: 772));
    }
}

public sealed class TemplateResolverTests : IDisposable
{
    private readonly CollectTestDb _db = new();
    public void Dispose() => _db.Dispose();

    private static ConfigEndpoint Ep(int? pageSize = null) => new() { TamanoPagina = pageSize };

    [Fact]
    public void Parsear_SinFiltros()
    {
        var (ep, campo, filtros, quote, _, _) = TemplateResolver.Parsear("16:employeeId");
        Assert.Equal(16, ep);
        Assert.Equal("employeeId", campo);
        Assert.Empty(filtros);
        Assert.False(quote);
    }

    [Fact]
    public void Parsear_ConFiltrosMultiples_Y_Operadores()
    {
        var (ep, campo, filtros, quote, _, _) = TemplateResolver.Parsear(
            "16:employeeId|cat=Chofer;dep in Norte,Sur;name~=Mar;status!=Baja;endDate>=20260101");
        Assert.Equal(16, ep);
        Assert.Equal("employeeId", campo);
        Assert.False(quote);
        Assert.Equal(("cat", "=", "Chofer"), filtros[0]);
        Assert.Equal(("dep", "in", "Norte,Sur"), filtros[1]);
        Assert.Equal(("name", "~=", "Mar"), filtros[2]);
        Assert.Equal(("status", "!=", "Baja"), filtros[3]);
        Assert.Equal(("endDate", ">=", "20260101"), filtros[4]);
    }

    [Fact]
    public void Parsear_OperadorIn_SinDistinguirMayusculas()
    {
        var (_, _, filtros, _, _, _) = TemplateResolver.Parsear("16:campo|otro IN a,b");
        Assert.Equal(("otro", "in", "a,b"), filtros[0]);
    }

    [Fact]
    public void Parsear_ValorConSignoIgual_SeConservaCompleto()
    {
        // El primer operador encontrado separa campo/valor; un '=' dentro del valor no rompe.
        var (_, _, filtros, _, _, _) = TemplateResolver.Parsear("16:campo|token=ab==");
        Assert.Equal(("token", "=", "ab=="), filtros[0]);
    }

    [Fact]
    public void Parsear_DirectivaQuote_PegadaAlCampo()
    {
        var (_, campo, filtros, quote, _, _) = TemplateResolver.Parsear("30:personIdExternal@quote");
        Assert.Equal("personIdExternal", campo);
        Assert.True(quote);
        Assert.Empty(filtros);
    }

    [Fact]
    public void Parsear_QuoteConFiltros_Y_AliasQ()
    {
        var (_, campo, filtros, quote, _, _) = TemplateResolver.Parsear("30:personIdExternal@q|activo=true");
        Assert.Equal("personIdExternal", campo);
        Assert.True(quote);
        Assert.Equal(("activo", "=", "true"), filtros[0]);
    }

    [Fact]
    public void Parsear_Oreq_ExtraeCampoDestino()
    {
        var (_, campo, filtros, quote, oreq, _) = TemplateResolver.Parsear(
            "30:relatedPersonIdExternal@oreq:personIdExternal");
        Assert.Equal("relatedPersonIdExternal", campo);
        Assert.False(quote);
        Assert.Equal("personIdExternal", oreq);
        Assert.Empty(filtros);
    }

    [Fact]
    public void Parsear_OreqConFiltros_Y_CampoDestino()
    {
        var (_, campo, filtros, _, oreq, _) = TemplateResolver.Parsear(
            "30:campo@oreq:prop|activo=true");
        Assert.Equal("campo", campo);
        Assert.Equal("prop", oreq);
        Assert.Equal(("activo", "=", "true"), filtros[0]);
    }

    [Fact]
    public void Parsear_Alta_ExtraeEndpointYLegajoDefault()
    {
        // @alta:<ep> sin campo de legajo → default 'fileNumber'; el campo coleccionado queda limpio.
        var (_, campo, filtros, _, _, alta) = TemplateResolver.Parsear(
            "16:IdEmployee@alta:21|fileNumber=997001");
        Assert.Equal("IdEmployee", campo);
        Assert.Equal((21, "fileNumber"), alta);
        Assert.Equal(("fileNumber", "=", "997001"), filtros[0]);
    }

    [Fact]
    public void Parsear_AltaConCampoLegajo_UsaEseCampo()
    {
        var (_, _, _, _, _, alta) = TemplateResolver.Parsear("16:campo@alta:21:legajo");
        Assert.Equal((21, "legajo"), alta);
    }

    [Fact]
    public void Parsear_Alta_SinEndpoint_Lanza()
    {
        var ex = Assert.Throws<ArgumentException>(() => TemplateResolver.Parsear("16:campo@alta"));
        Assert.Contains("necesita el endpoint destino", ex.Message);
    }

    [Fact]
    public void Parsear_Alta_EndpointNoNumerico_Lanza()
    {
        Assert.Throws<ArgumentException>(() => TemplateResolver.Parsear("16:campo@alta:abc"));
    }

    [Fact]
    public void Parsear_Oreq_SinCampoDestino_Lanza() =>
        Assert.Throws<ArgumentException>(() => TemplateResolver.Parsear("16:campo@oreq"));

    [Fact]
    public void Parsear_QuoteConArgumento_Lanza() =>
        Assert.Throws<ArgumentException>(() => TemplateResolver.Parsear("16:campo@quote:foo"));

    [Fact]
    public void Parsear_DirectivaDesconocida_LanzaArgumentException() =>
        Assert.Throws<ArgumentException>(() => TemplateResolver.Parsear("16:campo@raro"));

    [Theory]
    [InlineData("abc:campo")]           // endpointID no numérico
    [InlineData("16:")]                  // falta el campo
    [InlineData("16")]                   // falta el separador
    [InlineData("0:campo")]              // endpointID inválido
    [InlineData("16:campo|malfiltro")]   // filtro sin '='
    public void Parsear_FormatosInvalidos_LanzanArgumentException(string spec) =>
        Assert.Throws<ArgumentException>(() => TemplateResolver.Parsear(spec));

    [Fact]
    public async Task ResolverAsync_FechasYPage_ConFormatosCorrectos()
    {
        var template = """{"s":"{{startDate}}","e":"{{endDate}}","sd":"{{startDateTime}}","ed":"{{endDateTime}}","p":{{page}},"ps":{{pageSize}}}""";

        var resuelto = await TemplateResolver.ResolverAsync(template, Ep(pageSize: 50), paginaActual: 3, _db.Repo);

        using var doc = System.Text.Json.JsonDocument.Parse(resuelto);
        Assert.Matches(@"^\d{8}$", doc.RootElement.GetProperty("s").GetString()!);
        Assert.Matches(@"^\d{8}$", doc.RootElement.GetProperty("e").GetString()!);
        Assert.Matches(@"^\d{14}$", doc.RootElement.GetProperty("sd").GetString()!);
        Assert.Matches(@"^\d{14}$", doc.RootElement.GetProperty("ed").GetString()!);
        Assert.Equal("3", doc.RootElement.GetProperty("p").GetRawText());
        Assert.Equal("50", doc.RootElement.GetProperty("ps").GetRawText());
    }

    [Fact]
    public async Task ResolverAsync_Collect_UnioneValoresConComa()
    {
        _db.Mapping(16, "$.id", "Value001", "employeeId");
        _db.Fila(16, 101, "R1", null);
        _db.Fila(16, 101, "R2", null);

        var resuelto = await TemplateResolver.ResolverAsync(
            """{"Identifier":"{{collect:16:employeeId}}"}""", Ep(), 1, _db.Repo);

        Assert.Equal("""{"Identifier":"R1,R2"}""", resuelto);
    }

    [Fact]
    public async Task ResolverAsync_CollectConFiltro_AplicaWhere()
    {
        _db.Mapping(16, "$.id", "Value001", "employeeId");
        _db.Mapping(16, "$.cat", "Value002", "jobCategory");
        _db.Fila(16, 101, "CHOFER", "Chofer");
        _db.Fila(16, 101, "OTRO", "Oficina");

        var resuelto = await TemplateResolver.ResolverAsync(
            """{"ids":"{{collect:16:employeeId|jobCategory=Chofer}}"}""", Ep(), 1, _db.Repo);

        Assert.Equal("""{"ids":"CHOFER"}""", resuelto);
    }

    [Fact]
    public async Task ResolverAsync_CollectSinValores_AbortaConError()
    {
        _db.Mapping(16, "$.id", "Value001", "employeeId");

        var ex = await Assert.ThrowsAnyAsync<InvalidOperationException>(() =>
            TemplateResolver.ResolverAsync("""{"i":"{{collect:16:employeeId}}"}""", Ep(), 1, _db.Repo));

        Assert.Contains("no encontró valores", ex.Message);
    }

    // ── @oreq:<campo> · OR de eq del OData v2 (SSFF rechaza in(...)) ────────────

    [Fact]
    public async Task ResolverCollect_Oreq_EmiteOrDeEqEntrecomillado()
    {
        _db.Mapping(30, "$.rel", "Value002", "relatedPersonIdExternal");
        _db.Fila(30, 101, null, "6357_d1");
        _db.Fila(30, 101, null, "6357_d2");

        var resuelto = await TemplateResolver.ResolverCollectAsync(
            "/odata/v2/PerPerson?$filter={{collect:30:relatedPersonIdExternal@oreq:personIdExternal}}",
            _db.Repo);

        Assert.Equal(
            "/odata/v2/PerPerson?$filter=personIdExternal eq '6357_d1' or personIdExternal eq '6357_d2'",
            resuelto);
    }

    [Fact]
    public async Task ResolverCollect_Oreq_EscapaComillaSimple()
    {
        _db.Mapping(30, "$.rel", "Value002", "relatedPersonIdExternal");
        _db.Fila(30, 101, null, "O'Brien");

        var resuelto = await TemplateResolver.ResolverCollectAsync(
            "f={{collect:30:relatedPersonIdExternal@oreq:personIdExternal}}", _db.Repo);

        Assert.Equal("f=personIdExternal eq 'O''Brien'", resuelto);
    }

    [Fact]
    public async Task ResolverCollect_Oreq_SinValores_EmitePredicadoSinMatch()
    {
        // 0 valores con @oreq ya NO aborta: emite un predicado inalcanzable para que el paso
        // responda 0 filas (el origen no trajo relaciones para este legajo/lote, no es un error).
        _db.Mapping(30, "$.rel", "Value002", "relatedPersonIdExternal");

        var resuelto = await TemplateResolver.ResolverCollectAsync(
            "f={{collect:30:relatedPersonIdExternal@oreq:personIdExternal}}", _db.Repo);

        Assert.Equal("f=personIdExternal eq '__integrarh_collect_vacio__'", resuelto);
    }

    [Fact]
    public async Task ResolverCollect_Quote_SinValores_EmiteLiteralSinMatch()
    {
        _db.Mapping(30, "$.pid", "Value001", "personIdExternal");

        var resuelto = await TemplateResolver.ResolverCollectAsync(
            "in ({{collect:30:personIdExternal@quote}})", _db.Repo);

        Assert.Equal("in ('__integrarh_collect_vacio__')", resuelto);
    }

    [Fact]
    public async Task ResolverCollect_Raw_SinValores_SigueAbortando()
    {
        // RAW (cuerpos JSON) mantiene el throw: una lista vacía rompería el formato del cuerpo.
        _db.Mapping(16, "$.id", "Value001", "employeeId");

        var ex = await Assert.ThrowsAnyAsync<InvalidOperationException>(() =>
            TemplateResolver.ResolverCollectAsync("{{collect:16:employeeId}}", _db.Repo));

        Assert.Contains("no encontró valores", ex.Message);
    }

    [Fact]
    public async Task ResolverCollect_ConLoteActual_NoReciclaLoteAnterior_Y_EmiteSinMatch()
    {
        // Escenario lote 772: ep30 tiene valores en un lote viejo (762) pero 0 filas en el lote
        // en curso (772) → el collect acotado no recicla y emite el predicado sin-match.
        _db.Mapping(30, "$.rel", "Value002", "relatedPersonIdExternal");
        _db.Fila(30, 762, null, "5896_d1");
        _db.Fila(30, 762, null, "5896_d2");

        var resuelto = await TemplateResolver.ResolverCollectAsync(
            "f={{collect:30:relatedPersonIdExternal@oreq:personIdExternal}}", _db.Repo,
            loteActual: 772);

        Assert.Equal("f=personIdExternal eq '__integrarh_collect_vacio__'", resuelto);
    }

    [Fact]
    public async Task ResolverCollect_ConLoteActual_ConValoresEnEseLote_ResuelveNormal()
    {
        _db.Mapping(30, "$.rel", "Value002", "relatedPersonIdExternal");
        _db.Fila(30, 762, null, "VIEJO");
        _db.Fila(30, 780, null, "6357_d1");
        _db.Fila(30, 780, null, "6357_d2");

        var resuelto = await TemplateResolver.ResolverCollectAsync(
            "f={{collect:30:relatedPersonIdExternal@oreq:personIdExternal}}", _db.Repo,
            loteActual: 780);

        Assert.Equal(
            "f=personIdExternal eq '6357_d1' or personIdExternal eq '6357_d2'", resuelto);
    }

    // ── @alta:<ep> · fallback a la respuesta del alta cuando el snapshot da 0 ────

    [Fact]
    public async Task ResolverCollect_Alta_CaeA_laRespuestaDelAlta_CuandoSnapshotVacio()
    {
        // Snapshot ep16 mapeado pero SIN fila para el legajo → collect da 0 → fallback al alta.
        _db.Mapping(16, "$.id", "Value001", "IdEmployee");
        _db.Mapping(16, "$.fn", "Value002", "fileNumber");
        // Alta (ep21) ENVIADA para el legajo 997001, con el id nuevo en la respuesta.
        _db.Alta(21, """{"fileNumber":"997001","name":"Ana"}""", "2207");

        var resuelto = await TemplateResolver.ResolverCollectAsync(
            "/api/employees/{{collect:16:IdEmployee@alta:21|fileNumber=997001}}/relatives", _db.Repo);

        Assert.Equal("/api/employees/2207/relatives", resuelto);
    }

    [Fact]
    public async Task ResolverCollect_Alta_GanaElSnapshot_CuandoTieneValores()
    {
        // Si el snapshot ya trae al empleado, NO se toca el alta (el fallback es solo para 0).
        _db.Mapping(16, "$.id", "Value001", "IdEmployee");
        _db.Mapping(16, "$.fn", "Value002", "fileNumber");
        _db.Fila(16, 101, "5001", "997001");
        _db.Alta(21, """{"fileNumber":"997001"}""", "2207");

        var resuelto = await TemplateResolver.ResolverCollectAsync(
            "id={{collect:16:IdEmployee@alta:21|fileNumber=997001}}", _db.Repo);

        Assert.Equal("id=5001", resuelto);
    }

    [Fact]
    public async Task ResolverCollect_Alta_SinAltaPrevia_AbortaConError()
    {
        // Snapshot vacío y NINGUNA alta ENVIADA para el legajo → sigue fallando alto.
        _db.Mapping(16, "$.id", "Value001", "IdEmployee");
        _db.Mapping(16, "$.fn", "Value002", "fileNumber");

        // El tipo es AltaIdPendienteException (hereda de InvalidOperationException) para que el
        // orquestador la distinga en simulación y omita el paso dependiente en vez de abortar.
        var ex = await Assert.ThrowsAsync<AltaIdPendienteException>(() =>
            TemplateResolver.ResolverCollectAsync(
                "{{collect:16:IdEmployee@alta:21|fileNumber=997001}}", _db.Repo));

        Assert.Contains("no encontró una alta ENVIADA", ex.Message);
    }

    [Fact]
    public async Task ResolverCollect_Alta_IgnoraAltaNoEnviada()
    {
        // Una alta PENDIENTE (aún no despachada) no aporta id: no debe resolver el fallback.
        _db.Mapping(16, "$.id", "Value001", "IdEmployee");
        _db.Mapping(16, "$.fn", "Value002", "fileNumber");
        _db.Alta(21, """{"fileNumber":"997001"}""", "2207", estado: "PENDIENTE");

        await Assert.ThrowsAsync<AltaIdPendienteException>(() =>
            TemplateResolver.ResolverCollectAsync(
                "{{collect:16:IdEmployee@alta:21|fileNumber=997001}}", _db.Repo));
    }

    [Fact]
    public async Task ResolverCollect_Alta_CampoLegajoPersonalizado_SeBuscaEnEseCampo()
    {
        // @alta:21:legajo → la igualdad del filtro se busca por 'legajo' en el cuerpo del alta.
        _db.Mapping(16, "$.id", "Value001", "IdEmployee");
        _db.Alta(21, """{"legajo":"777","fileNumber":"otra"}""", "3300");

        var resuelto = await TemplateResolver.ResolverCollectAsync(
            "{{collect:16:IdEmployee@alta:21:legajo|legajo=777}}", _db.Repo);

        Assert.Equal("3300", resuelto);
    }

    // ── {{param:clave}} · parámetros de corrida a demanda ─────────────────────

    [Fact]
    public void ResolverParametros_InsertaValorCrudo_ConLasComillasDeLaPlantilla()
    {
        var plantilla = "/odata/v2/PerPersonRelationship?$filter=personIdExternal eq '{{param:empleado}}'";
        var p = new Dictionary<string, string> { ["empleado"] = "103310" };

        var resuelto = TemplateResolver.ResolverParametros(plantilla, p);

        Assert.Equal(
            "/odata/v2/PerPersonRelationship?$filter=personIdExternal eq '103310'", resuelto);
    }

    [Fact]
    public void ResolverParametros_MultiplesClaves_ResuelveTodas()
    {
        var plantilla = "{{param:a}}-{{param:b}}";
        var p = new Dictionary<string, string> { ["a"] = "103310", ["b"] = "6357_d1" };

        Assert.Equal("103310-6357_d1", TemplateResolver.ResolverParametros(plantilla, p));
    }

    [Fact]
    public void ResolverParametros_SinPlaceholders_RetornaIgual_ConDiccionarioNulo()
    {
        const string plantilla = """{"ids":"{{collect:16:employeeId}}"}""";

        // No hay {{param}} → no-op, ni siquiera exige diccionario.
        Assert.Same(plantilla, TemplateResolver.ResolverParametros(plantilla, null));
    }

    [Fact]
    public void ResolverParametros_ClaveAusente_LanzaInvalidOperationException()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            TemplateResolver.ResolverParametros("x={{param:empleado}}", new Dictionary<string, string>()));

        Assert.Contains("falta el valor del parámetro", ex.Message);
    }

    [Theory]
    [InlineData("1033 10")]   // espacio
    [InlineData("O'Brien")]   // comilla simple (inyección OData)
    [InlineData("a&b=c")]     // separador de query
    [InlineData("a\"b")]      // comilla doble
    [InlineData("emp;")]      // punto y coma
    public void ResolverParametros_ValorFueraDeAllowlist_LanzaPorInyeccion(string valor)
    {
        var p = new Dictionary<string, string> { ["empleado"] = valor };

        var ex = Assert.Throws<InvalidOperationException>(() =>
            TemplateResolver.ResolverParametros("x={{param:empleado}}", p));

        Assert.Contains("valor inválido", ex.Message);
    }

    [Fact]
    public async Task ResolverAsync_AplicaParametrosEnBody()
    {
        var p = new Dictionary<string, string> { ["empleado"] = "103310" };

        var resuelto = await TemplateResolver.ResolverAsync(
            """{"id":"{{param:empleado}}"}""", Ep(), 1, _db.Repo, p);

        Assert.Equal("""{"id":"103310"}""", resuelto);
    }

    [Fact]
    public async Task ResolverAsync_ParametroAusenteEnBody_Aborta()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TemplateResolver.ResolverAsync(
                """{"id":"{{param:empleado}}"}""", Ep(), 1, _db.Repo, new Dictionary<string, string>()));
    }

    [Fact]
    public async Task ResolverCollectAsync_SinCollect_RetornaIgual()
    {
        var template = "{\"a\":1,\"b\":\"{{startDate}}\"}";
        Assert.Same(template, await TemplateResolver.ResolverCollectAsync(template, _db.Repo));
    }

    [Fact]
    public async Task ResolverCollectAsync_EnUrlDeSSFF_ReemplazaEnPath()
    {
        _db.Mapping(16, "$.id", "Value001", "externalId");
        _db.Fila(16, 101, "E123", null);

        var url = await TemplateResolver.ResolverCollectAsync(
            "https://api.example.com/odata/Employees('{{collect:16:externalId}}')", _db.Repo);

        Assert.Equal("https://api.example.com/odata/Employees('E123')", url);
    }

    [Fact]
    public async Task ResolverCollectAsync_Quote_EmiteLiteralesODataParaIn()
    {
        _db.Mapping(30, "$.pid", "Value001", "personIdExternal");
        _db.Fila(30, 101, "6357_d1", null);
        _db.Fila(30, 101, "6357_d2", null);

        // Sin @quote → RAW (default, no cambia).
        var raw = await TemplateResolver.ResolverCollectAsync(
            "/odata/PerPerson?$filter=personIdExternal in ({{collect:30:personIdExternal}})", _db.Repo);
        Assert.Equal("/odata/PerPerson?$filter=personIdExternal in (6357_d1,6357_d2)", raw);

        // Con @quote → literales 'a','b'.
        var quoted = await TemplateResolver.ResolverCollectAsync(
            "/odata/PerPerson?$filter=personIdExternal in ({{collect:30:personIdExternal@quote}})", _db.Repo);
        Assert.Equal(
            "/odata/PerPerson?$filter=personIdExternal in ('6357_d1','6357_d2')", quoted);
    }

    [Fact]
    public async Task ResolverCollectAsync_Quote_EscapaComillaInternaComoOData()
    {
        _db.Mapping(16, "$.id", "Value001", "employeeId");
        _db.Fila(16, 101, "O'Brien", null);
        _db.Fila(16, 101, "Doe", null);

        var quoted = await TemplateResolver.ResolverCollectAsync(
            "{{collect:16:employeeId@quote}}", _db.Repo);

        // ORDER BY -> 'Doe' antes que 'O''Brien'; la comilla interna se escapa como '' (OData).
        Assert.Equal("'Doe','O''Brien'", quoted);
    }
}

/// <summary>
/// El paso de interfaz puede llevar un BodyTemplate que reemplaza totalmente
/// al del endpoint (Config_InterfaceSteps.BodyTemplate). Round-trip de persistencia.
/// </summary>
public sealed class StepBodyOverridePersistenceTests
{
    [Fact]
    public async Task SaveInterfaceSteps_PersisteaYRecuperaBodyOverride()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath, interfaces: 1);
            var cs = new SqliteConnectionStringBuilder
            {
                DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
            }.ToString();
            var repo = new SqliteRepository(cs);

            var steps = new List<IntegraRH.Core.Models.ConfigInterfaceStep>
            {
                new() { InterfaceID = 1, OrdenPaso = 1, TipoPasoRaw = "INBOUND_API",
                        EndpointID_Inbound = null,
                        BodyTemplate = """{"Identifier":"{{collect:16:employeeId}}"}""" },
                new() { InterfaceID = 1, OrdenPaso = 2, TipoPasoRaw = "CONSOLIDATE_TRANSFORM",
                        TransformHandler = "StagingToJson", BodyTemplate = null },
            };
            await repo.SaveInterfaceStepsAsync(1, steps);

            var leidos = (await repo.GetAllInterfacesAsync())
                .First(i => i.InterfaceID == 1).Steps.OrderBy(s => s.OrdenPaso).ToList();

            Assert.Equal("""{"Identifier":"{{collect:16:employeeId}}"}""", leidos[0].BodyTemplate);
            Assert.Null(leidos[1].BodyTemplate); // paso sin override → usa el del endpoint
        }
        finally { TestDb.CleanupDb(dbPath); }
    }
}
