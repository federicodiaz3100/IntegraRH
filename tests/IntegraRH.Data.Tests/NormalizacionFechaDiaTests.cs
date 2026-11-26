using IntegraRH.Core.Models;
using IntegraRH.Engine.Orchestration;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>Token <c>fecha_dia</c> (día yyyy-MM-dd) y validación del tipo FECHA de variables.</summary>
public sealed class NormalizacionFechaDiaTests
{
    [Theory]
    [InlineData("/Date(1793577600000)/", "2026-11-02")]
    [InlineData("2026-11-02", "2026-11-02")]
    [InlineData("11/02/2026", "2026-11-02")]
    [InlineData("2026-11-02T00:00:00", "2026-11-02")]
    public void FechaDia_DevuelveDiaCalendario(string crudo, string esperado)
    {
        Assert.Equal(esperado, Normalizacion.AplicarTransformacion(crudo, "fecha_dia"));
    }

    [Theory]
    [InlineData("cadena inválida")]
    [InlineData("")]
    [InlineData("   ")]
    public void FechaDia_NoParseable_DevuelveNull(string crudo)
    {
        Assert.Null(Normalizacion.AplicarTransformacion(crudo, "fecha_dia"));
    }

    [Fact]
    public void FechaDia_Nulo_DevuelveNull()
    {
        Assert.Null(Normalizacion.AplicarTransformacion(null, "fecha_dia"));
    }

    [Fact]
    public void Validar_AceptaTipoFecha()
    {
        var variable = new ConfigInterfaceVariable
        {
            Nombre = "fechaInicio", CampoOrigen = "startDate", CampoFiltro = "userId",
            ParametroCorrelacion = "empleado", EndpointIDOrigen = 12, TipoDato = "FECHA"
        };
        variable.Validar();
    }

    [Fact]
    public void Validar_RechazaTipoDesconocido()
    {
        var variable = new ConfigInterfaceVariable
        {
            Nombre = "fechaInicio", CampoOrigen = "startDate", CampoFiltro = "userId",
            ParametroCorrelacion = "empleado", EndpointIDOrigen = 12, TipoDato = "DATE"
        };
        Assert.Throws<InvalidOperationException>(() => variable.Validar());
    }
}
