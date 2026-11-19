using System.Text.Json;
using IntegraRH.Core.Models;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Tests puros de JsonFieldFlattener.FlattenMany (descubrimiento de campos multi-muestra
/// del auto-configurador de FieldMappings). Caso disparador: campos null en el primer
/// registro de la página (Visma employees) que sí traen datos en registros posteriores.
/// </summary>
public static class JsonFieldFlattenerTests
{
    private static List<FlattenedField> FlattenManyJson(params string[] registrosJson) =>
        JsonFieldFlattener.FlattenMany(
            registrosJson.Select(r => JsonDocument.Parse(r).RootElement));

    private static string? Tipo(List<FlattenedField> campos, string path) =>
        campos.FirstOrDefault(c => c.JsonPath == path)?.TipoDato;

    // ── Decisión 1: unión — null en el 1er registro no elimina el campo ────────

    [Fact]
    public static void CampoNullEnPrimerRegistro_SeDescubreDesdeRegistrosPosteriores()
    {
        var campos = FlattenManyJson(
            """{ "name": "Larisa", "secondLastName": null }""",
            """{ "name": "Daniel",  "secondLastName": "Pilotto" }""");

        var second = Assert.Single(campos, c => c.JsonPath == "$.secondLastName");
        Assert.Equal("TEXT", second.TipoDato);   // tipo inferido del registro 2, no TEXT-por-defecto
        Assert.Equal("secondLastName", second.NombreCampo);
    }

    [Fact]
    public static void CampoNullEnTodasLasMuestras_SeMapeaComoTextNullable()
    {
        var campos = FlattenManyJson(
            """{ "name": "A", "socialName": null }""",
            """{ "name": "B", "socialName": null }""");

        Assert.Equal("TEXT", Tipo(campos, "$.socialName"));
    }

    // ── Decisión 2: orden de primera aparición (Value001..NN estables) ─────────

    [Fact]
    public static void Orden_PrimerRegistroPrimero_YNuevosCamposAparecenAlFinal()
    {
        var campos = FlattenManyJson(
            """{ "b": 1, "a": 2 }""",
            """{ "a": 5, "z": 6 }""");

        Assert.Equal(
            new[] { "$.b", "$.a", "$.z" },   // orden del reg. 0 primero; $.z se apila al final
            campos.Select(c => c.JsonPath));
    }

    // ── Decisión 3: lattice de ensanchado INTEGER < DECIMAL < TEXT ─────────────

    [Theory]
    [InlineData("""{ "v": 5 }""",    """{ "v": 5.5 }""", "DECIMAL")]  // INTEGER+DECIMAL → DECIMAL
    [InlineData("""{ "v": 5 }""",    """{ "v": "x" }""", "TEXT")]     // INTEGER+TEXT    → TEXT
    [InlineData("""{ "v": true }""", """{ "v": 1 }""",   "TEXT")]     // BOOLEAN+num     → TEXT
    [InlineData("""{ "v": 5 }""",    """{ "v": 7 }""",   "INTEGER")]  // sin conflicto   → se conserva
    [InlineData("""{ "v": null }""", """{ "v": 2.5 }""", "DECIMAL")]  // null no contamina el consenso
    public static void ConflictoDeTipos_SeEnsanchaSegunLattice(string r1, string r2, string esperado)
    {
        var campos = FlattenManyJson(r1, r2);
        Assert.Equal(esperado, Tipo(campos, "$.v"));
    }

    // ── Estructuras anidadas ───────────────────────────────────────────────────

    [Fact]
    public static void ObjetoAnidado_SeFusionaPorPath_IncluidoNullParcial()
    {
        var campos = FlattenManyJson(
            """{ "attrs": { "IdEmployee": "6824" }, "boss": null }""",
            """{ "attrs": { "IdEmployee": "6747" }, "boss": { "name": "Ana" } }""");

        Assert.Equal("TEXT",    Tipo(campos, "$.attrs.IdEmployee"));
        Assert.Equal("TEXT",    Tipo(campos, "$.boss.name"));
        // "$.boss" fue null en una muestra y objeto en otra: no debe quedar como escalar fantasma.
        Assert.DoesNotContain(campos, c => c.JsonPath == "$.boss");
    }

    [Fact]
    public static void ArrayVacioEnPrimerRegistro_SeDescubreSiOtroTraeElementos()
    {
        var campos = FlattenManyJson(
            """{ "nav": [] }""",
            """{ "nav": [{ "code": "X1" }] }""");

        Assert.Equal("TEXT", Tipo(campos, "$.nav[0].code"));
    }

    // ── Compatibilidad con Flatten (muestra única) ─────────────────────────────

    [Fact]
    public static void UnaSolaMuestra_SinNulls_MismoResultadoQueFlatten()
    {
        const string registro = """{ "fileNumber": "300098", "active": true, "idPerson": 6824 }""";
        var raiz = JsonDocument.Parse(registro).RootElement;

        var esperado = JsonFieldFlattener.Flatten(raiz);
        var actual   = FlattenManyJson(registro);

        Assert.Equal(
            esperado.Select(c => (c.JsonPath, c.TipoDato, c.NombreCampo)),
            actual.Select(c => (c.JsonPath, c.TipoDato, c.NombreCampo)));
    }

    // ── Colisión de nombres (comportamiento heredado de Flatten) ───────────────

    [Fact]
    public static void ColisionDeNombres_SeResuelveConPrefijoDelPadre()
    {
        var campos = FlattenManyJson(
            """{ "job": { "externalCode": "J1" }, "person": { "externalCode": "P1" } }""");

        Assert.Equal("TEXT", Tipo(campos, "$.job.externalCode"));
        Assert.Contains(campos, c => c.JsonPath == "$.job.externalCode"    && c.NombreCampo == "job_externalCode");
        Assert.Contains(campos, c => c.JsonPath == "$.person.externalCode" && c.NombreCampo == "person_externalCode");
    }

    [Fact]
    public static void MuestrasNoObjeto_SeOmitenSinLanzar()
    {
        var json = """[1, "x", { "a": 1 }]""";
        var raiz = JsonDocument.Parse(json).RootElement; // array, no objeto

        var campos = JsonFieldFlattener.FlattenMany(new[] { raiz });
        Assert.Empty(campos);
    }
}
