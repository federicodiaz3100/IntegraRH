using IntegraRH.Core.Models;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>Reglas puras de incidencias: clave, modo, filtro de tenant, cierre y política de escritura.</summary>
public sealed class IncidenciasReglasTests
{
    private static string Clave(
        int interfaz = 20, string tenant = "3710", string legajo = "10000002", string dominio = "contrato",
        string campo = "contract", string motivo = "SIN_EQUIVALENCIA", string valor = "A", string modo = "SIMULACIÓN") =>
        IncidenciaReglas.ClaveIdempotencia(interfaz, tenant, legajo, dominio, campo, motivo, valor, modo);

    [Fact]
    public void MismosOchoCampos_DanLaMismaClave()
    {
        Assert.Equal(Clave(), Clave());
    }

    [Fact]
    public void CambiarCualquieraDeLosOchoCampos_DaOtraClave()
    {
        var baseClave = Clave();
        Assert.NotEqual(baseClave, Clave(interfaz: 21));
        Assert.NotEqual(baseClave, Clave(tenant: "3711"));
        Assert.NotEqual(baseClave, Clave(legajo: "10000003"));
        Assert.NotEqual(baseClave, Clave(dominio: "puesto"));
        Assert.NotEqual(baseClave, Clave(campo: "documents.number"));
        Assert.NotEqual(baseClave, Clave(motivo: "VALOR_INVALIDO"));
        Assert.NotEqual(baseClave, Clave(valor: "B"));
        Assert.NotEqual(baseClave, Clave(modo: "REAL"));
    }

    [Fact]
    public void Trim_YNulo_SeTratanComoEquivalentes()
    {
        var conEspacios = IncidenciaReglas.ClaveIdempotencia(20, " 3710 ", " 10000002 ", "contrato", "contract", "SIN_EQUIVALENCIA", " A ", "SIMULACIÓN");
        Assert.Equal(Clave(), conEspacios);

        var conNulo = IncidenciaReglas.ClaveIdempotencia(20, "3710", "10000002", "contrato", "contract", "SIN_EQUIVALENCIA", null, "SIMULACIÓN");
        var conVacio = IncidenciaReglas.ClaveIdempotencia(20, "3710", "10000002", "contrato", "contract", "SIN_EQUIVALENCIA", "", "SIMULACIÓN");
        Assert.Equal(conVacio, conNulo);
    }

    [Fact]
    public void SimulacionYReal_DanClavesDistintas()
    {
        Assert.NotEqual(
            Clave(modo: IncidenciaReglas.ModoEjecucion(esSimulacion: true)),
            Clave(modo: IncidenciaReglas.ModoEjecucion(esSimulacion: false)));
    }

    [Fact]
    public void ModoEjecucion_DevuelveSimulacionOReal()
    {
        Assert.Equal("SIMULACIÓN", IncidenciaReglas.ModoEjecucion(true));
        Assert.Equal("REAL", IncidenciaReglas.ModoEjecucion(false));
    }

    [Fact]
    public void DecidirCierre_ClaveRegistrada_SigueBloqueando()
    {
        var clave = Clave();
        var inc = new IncidenciaCierre(clave, 5, "10000002", null);
        var r = IncidenciaReglas.DecidirCierre(
            inc,
            new HashSet<string> { clave },
            new HashSet<int> { 5 },
            new HashSet<(int, string)> { (5, "10000002") });
        Assert.False(r.Cierra);
        Assert.Equal("sigue bloqueando", r.Motivo);
    }

    [Fact]
    public void DecidirCierre_PasoNoEvaluado_NoCierra()
    {
        var inc = new IncidenciaCierre(Clave(), 5, "10000002", null);
        var r = IncidenciaReglas.DecidirCierre(
            inc,
            new HashSet<string>(),
            new HashSet<int>(),
            new HashSet<(int, string)> { (5, "10000002") });
        Assert.False(r.Cierra);
    }

    [Fact]
    public void DecidirCierre_LegajoNoEvaluado_NoCierra()
    {
        var inc = new IncidenciaCierre(Clave(), 5, "10000002", null);
        var r = IncidenciaReglas.DecidirCierre(
            inc,
            new HashSet<string>(),
            new HashSet<int> { 5 },
            new HashSet<(int, string)>());
        Assert.False(r.Cierra);
    }

    [Fact]
    public void DecidirCierre_CausaConPasoNoEvaluado_NoCierra()
    {
        var inc = new IncidenciaCierre(Clave(), 7, "10000002", 3);
        var r = IncidenciaReglas.DecidirCierre(
            inc,
            new HashSet<string>(),
            new HashSet<int> { 7 },
            new HashSet<(int, string)> { (7, "10000002") });
        Assert.False(r.Cierra);
        Assert.Equal("paso de origen no evaluado", r.Motivo);
    }

    [Fact]
    public void DecidirCierre_CasoCompleto_Cierra()
    {
        var inc = new IncidenciaCierre(Clave(), 7, "10000002", 3);
        var r = IncidenciaReglas.DecidirCierre(
            inc,
            new HashSet<string>(),
            new HashSet<int> { 7, 3 },
            new HashSet<(int, string)> { (7, "10000002"), (3, "10000002") });
        Assert.True(r.Cierra);
    }

    [Fact]
    public void EjecutaEnReproceso_SinTenantOMismoTenant_Ejecuta()
    {
        Assert.True(IncidenciaReglas.EjecutaEnReproceso(null, "3710"));
        Assert.True(IncidenciaReglas.EjecutaEnReproceso("", "3710"));
        Assert.True(IncidenciaReglas.EjecutaEnReproceso("3710", "3710"));
    }

    [Fact]
    public void EjecutaEnReproceso_OtroTenant_NoEjecuta()
    {
        Assert.False(IncidenciaReglas.EjecutaEnReproceso("3711", "3710"));
    }

    [Fact]
    public void EjecutaEnReproceso_PasoConTenantSinTenantReproceso_NoEjecuta()
    {
        Assert.False(IncidenciaReglas.EjecutaEnReproceso("3710", ""));
    }

    [Fact]
    public void PuedeEscribir_DesarrolloPermite_ClienteDeniegaConMotivo()
    {
        var permitido = PoliticaIncidencias.PuedeEscribir(esDesarrollo: true);
        Assert.True(permitido.Permitido);
        Assert.Null(permitido.Motivo);

        var denegado = PoliticaIncidencias.PuedeEscribir(esDesarrollo: false);
        Assert.False(denegado.Permitido);
        Assert.False(string.IsNullOrWhiteSpace(denegado.Motivo));
    }
}
