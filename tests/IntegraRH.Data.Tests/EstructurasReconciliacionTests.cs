using IntegraRH.Engine.Orchestration;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>Clasificación pura de estructuras por (idTypeStructure, startDate).</summary>
public sealed class EstructurasReconciliacionTests
{
    private const string Inicio = "2026-11-02";

    [Fact]
    public void HistorialVacio_EsAlta()
    {
        var r = EstructurasReconciliacion.Clasificar(10, Inicio, 1606, Array.Empty<FilaHistorial>());
        Assert.Equal("C1", r.Clase);
        Assert.Null(r.IdFila);
    }

    [Fact]
    public void MismoTipoYFechaConMismoValor_NoCambia()
    {
        var historial = new[] { new FilaHistorial(77, 10, 1606, Inicio) };
        var r = EstructurasReconciliacion.Clasificar(10, Inicio, 1606, historial);
        Assert.Equal("C2", r.Clase);
        Assert.Equal(77, r.IdFila);
    }

    [Fact]
    public void MismoTipoYFechaConValorDistintoConId_EsModificacion()
    {
        var historial = new[] { new FilaHistorial(77, 10, 1500, Inicio) };
        var r = EstructurasReconciliacion.Clasificar(10, Inicio, 1606, historial);
        Assert.Equal("C3", r.Clase);
        Assert.Equal(77, r.IdFila);
    }

    [Fact]
    public void MismoTipoYFechaConValorDistintoSinId_EsBloqueada()
    {
        var historial = new[] { new FilaHistorial(null, 10, 1500, Inicio) };
        var r = EstructurasReconciliacion.Clasificar(10, Inicio, 1606, historial);
        Assert.Equal("BLOQUEADA", r.Clase);
        Assert.Null(r.IdFila);
    }

    [Fact]
    public void MismoTipoConOtraFecha_EsAlta()
    {
        var historial = new[] { new FilaHistorial(77, 10, 1500, "2020-01-01") };
        var r = EstructurasReconciliacion.Clasificar(10, Inicio, 1606, historial);
        Assert.Equal("C1", r.Clase);
    }

    [Fact]
    public void ParDuplicado_VaACuarentena()
    {
        var historial = new[]
        {
            new FilaHistorial(77, 10, 1606, Inicio),
            new FilaHistorial(78, 10, 1606, Inicio)
        };
        var r = EstructurasReconciliacion.Clasificar(10, Inicio, 1606, historial);
        Assert.Equal("C7", r.Clase);
    }

    [Fact]
    public void OtroTipoEnElHistorial_NoAfectaLaClasificacion()
    {
        var historial = new[] { new FilaHistorial(90, 1, 1595, Inicio) };
        var r = EstructurasReconciliacion.Clasificar(10, Inicio, 1606, historial);
        Assert.Equal("C1", r.Clase);
    }
}
