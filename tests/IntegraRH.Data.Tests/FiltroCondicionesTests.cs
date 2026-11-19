using IntegraRH.Engine.Orchestration;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Grammar del filtro del paso CONSOLIDATE_TRANSFORM (Config_InterfaceSteps.Filtro):
/// 'campo op valor' separados por ';' (AND). Mismos operadores que {{collect|f=v}}.
/// </summary>
public sealed class FiltroCondicionesTests
{
    private static Dictionary<string, string?> Campos(params (string k, string? v)[] pairs)
        => FiltroCondiciones.NormalizarCampos(pairs.Select(p => new KeyValuePair<string, string?>(p.k, p.v)));

    private static bool Cumple(Dictionary<string, string?> campos, string expr) =>
        FiltroCondiciones.Cumple(campos, FiltroCondiciones.Parsear(expr));

    [Fact]
    public void Parsear_NuloOVacio_SinCondiciones_PasanTodas()
    {
        Assert.Empty(FiltroCondiciones.Parsear(null));
        Assert.Empty(FiltroCondiciones.Parsear("  "));
        Assert.True(FiltroCondiciones.Cumple(Campos(("a", "x")), FiltroCondiciones.Parsear("")));
    }

    [Theory]
    [InlineData("GroupDescription ~= chofer", true)]    // contiene, sin distinguir mayúsculas
    [InlineData("GroupDescription ~= CHOFER", true)]
    [InlineData("GroupDescription ~= Manager", false)]
    [InlineData("Type = Ingreso", true)]               // igualdad exacta (case-sensitive)
    [InlineData("Type = ingreso", false)]
    [InlineData("Type != Ingreso", false)]
    [InlineData("Origin != MISSING", true)]            // campo ausente = vacío, distinto de un valor
    [InlineData("Origin != ", false)]                  // (no es condición válida: se prueba aparte)
    public void Cumple_OperadoresBasicos(string expr, bool esperado)
    {
        if (expr == "Origin != ")   // valor vacío no parsea: el regex exige .+
        {
            Assert.Throws<FormatException>(() => FiltroCondiciones.Parsear(expr));
            return;
        }
        var campos = Campos(("GroupDescription", "Chofer D"), ("Type", "Ingreso"));
        Assert.Equal(esperado, Cumple(campos, expr));
    }

    [Fact]
    public void Cumple_ComparacionTextual_FormatoyyyyMMddHHmmss()
    {
        var campos = Campos(("Date", "20261022045653"));
        Assert.True(Cumple(campos, "Date >= 20261022000000"));
        Assert.False(Cumple(campos, "Date > 20261022045653"));
        Assert.True(Cumple(campos, "Date < 20261023000000"));
    }

    [Fact]
    public void Cumple_In_ListaSeparadaPorComas()
    {
        var campos = Campos(("Type", "Ingreso"));
        Assert.True(Cumple(campos, "Type in Ingreso, Salida"));
        Assert.False(Cumple(campos, "Type in Salida, Almuerzo"));
    }

    [Fact]
    public void Cumple_MuchasCondiciones_CombinadasAND()
    {
        var campos = Campos(("GroupDescription", "Chofer D"), ("Type", "Ingreso"), ("Date", "20261022045653"));
        Assert.True(Cumple(campos, "GroupDescription ~= Chofer; Type = Ingreso; Date >= 20261022000000"));
        Assert.False(Cumple(campos, "GroupDescription ~= Chofer; Type = Salida"));
    }

    [Fact]
    public void Cumple_CampoAusente_TratadoComoVacio()
    {
        var campos = Campos(("Type", "Ingreso"));
        Assert.False(Cumple(campos, "BoxSn ~= NYU"));        // ausente = '' no contiene
        Assert.True(Cumple(campos, "BoxSn != NYU"));         // '' sí es distinto
        Assert.Throws<FormatException>(() => FiltroCondiciones.Parsear("BoxSn = ")); // valor vacío no parsea
    }

    [Theory]
    [InlineData("sin_operador")]                 // sin operador
    [InlineData("= valor")]                      // sin campo
    [InlineData("campo >= ")]                    // valor vacío con >=
    public void Parsear_Invalidos_LanzanFormatException(string expr)
    {
        Assert.Throws<FormatException>(() => FiltroCondiciones.Parsear(expr));
    }

    [Fact]
    public void NormalizarCampos_PrimerValorNoVacioGana()
    {
        // Entidad N:1: dos filas, la primera con BoxSn vacío, la segunda con valor
        var fusion = FiltroCondiciones.NormalizarCampos(new[]
        {
            new KeyValuePair<string, string?>("BoxSn", null),
            new KeyValuePair<string, string?>("BoxSn", "NYU1"),
        });
        Assert.Equal("NYU1", fusion["BoxSn"]);
    }

    [Fact]
    public void Cumple_BusquedaDeCampo_SinDistinguirMayusculas()
    {
        var campos = Campos(("groupdescription", "Chofer D"));
        Assert.True(Cumple(campos, "GroupDescription ~= chofer"));
    }
}
