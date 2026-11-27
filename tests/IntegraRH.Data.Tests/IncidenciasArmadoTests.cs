using System.Reflection;
using IntegraRH.Core.Exceptions;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;
using IntegraRH.Engine.Orchestration;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>Incidencias del armado de entidad (diseño 2.1, T18 a T25): un campo, una fila.</summary>
public sealed class IncidenciasArmadoTests
{
    private static List<StagingRow> Grupo(int endpoint, params (string Campo, string? Valor)[] campos)
    {
        var fila = new StagingRow { EndpointID = endpoint };
        foreach (var (campo, valor) in campos)
            fila.Campos[campo] = valor;
        return new List<StagingRow> { fila };
    }

    [Fact]
    public void CampoObligatorioConXlateSinEquivalencia_DaUnaSolaFila()
    {
        // Un sexo sin traducción: la causa es SIN_EQUIVALENCIA. El obligatorio no agrega una segunda fila.
        var mappings = new List<TransformMapping>
        {
            new() { Orden = 1, CampoDestino = "gender", EndpointIDOrigen = 10, NombreCampoOrigen = "sex",
                    Transformacion = "xlate:sexo:genero", ExigirEquivalencia = true, EsObligatorio = true },
        };

        var resultado = EntidadJsonBuilder.ConstruirValidada(mappings, Grupo(10, ("sex", "M")));

        var inc = Assert.Single(resultado.Incidencias);
        Assert.Equal("SIN_EQUIVALENCIA", inc.MotivoCodigo);
        Assert.Equal("gender", inc.CampoDestino);
        Assert.Equal("sexo", inc.Dominio);
        Assert.Equal("genero", inc.CampoLogico);
        Assert.Empty(EntidadJsonBuilder.ValidarObligatorios(resultado.Entidad, mappings, resultado.Incidencias));
    }

    [Fact]
    public void DocumentoObligatorioVacio_DaOBLIGATORIO_VACIOConCampoDestino()
    {
        var mappings = new List<TransformMapping>
        {
            new() { Orden = 1, CampoDestino = "number", EndpointIDOrigen = 10, NombreCampoOrigen = "nationalId",
                    RutaDestino = "documents[]", EsObligatorio = true },
        };

        var resultado = EntidadJsonBuilder.ConstruirValidada(mappings, Grupo(10, ("nationalId", null)));

        Assert.Empty(resultado.Incidencias);
        var obligatorio = Assert.Single(EntidadJsonBuilder.ValidarObligatorios(resultado.Entidad, mappings, resultado.Incidencias));
        Assert.Equal("OBLIGATORIO_VACIO", obligatorio.MotivoCodigo);
        Assert.Equal("number", obligatorio.CampoDestino);
    }

    [Fact]
    public void XlateSinExigirEquivalencia_NoRegistraIncidencia()
    {
        // Política A6: sin equivalencia y sin ExigirEquivalencia, el valor crudo pasa sin incidencia.
        var mappings = new List<TransformMapping>
        {
            new() { Orden = 1, CampoDestino = "gender", EndpointIDOrigen = 10, NombreCampoOrigen = "sex",
                    Transformacion = "xlate:sexo:genero", ExigirEquivalencia = false },
        };

        var resultado = EntidadJsonBuilder.ConstruirValidada(mappings, Grupo(10, ("sex", "M")));

        Assert.Empty(resultado.Incidencias);
        Assert.Equal("M", resultado.Entidad["gender"]!.ToString());
    }

    [Fact]
    public void IntNoConvertible_DaValorInvalido_ySeEnviaElValorSinCambio()
    {
        var mappings = new List<TransformMapping>
        {
            new() { Orden = 1, CampoDestino = "idOrganizationModel", EndpointIDOrigen = 10,
                    NombreCampoOrigen = "modelo", Transformacion = "int" },
        };

        var resultado = EntidadJsonBuilder.ConstruirValidada(mappings, Grupo(10, ("modelo", "abc")));

        // Informativa: no bloquea, por eso no está en Incidencias.
        Assert.Empty(resultado.Incidencias);
        var inc = Assert.Single(resultado.Informativas);
        Assert.Equal("VALOR_INVALIDO", inc.MotivoCodigo);
        Assert.Equal("abc", inc.ValorCrudo);
        Assert.Equal("abc", resultado.Entidad["idOrganizationModel"]!.ToString());
    }

    [Fact]
    public void MapSinCoincidencia_DaSinEquivalencia_ySeEnviaElValorSinCambio()
    {
        // D4: el mapa 'map:' no pasa por el crosswalk, así que la incidencia no ofrece crear equivalencia (CampoLogico nulo).
        var mappings = new List<TransformMapping>
        {
            new() { Orden = 1, CampoDestino = "gender", EndpointIDOrigen = 10, NombreCampoOrigen = "sex",
                    Transformacion = "map:M=1,F=2" },
        };

        var resultado = EntidadJsonBuilder.ConstruirValidada(mappings, Grupo(10, ("sex", "X")));

        // Informativa: no bloquea, por eso no está en Incidencias.
        Assert.Empty(resultado.Incidencias);
        var inc = Assert.Single(resultado.Informativas);
        Assert.Equal("SIN_EQUIVALENCIA", inc.MotivoCodigo);
        Assert.Null(inc.CampoLogico);
        Assert.Equal("gender: SIN_EQUIVALENCIA", inc.ToString());
        Assert.Equal("X", resultado.Entidad["gender"]!.ToString());
    }

    // ── Collect sin valores (I3, diseño 3.9) ─────────────────────────────────

    /// <summary>Repositorio de prueba cuyo staging de collect siempre devuelve cero valores.</summary>
    public class RepoStagingVacio : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method is not null && method.Name == nameof(IRepository.GetStagingFieldValuesAsync))
            {
                var tipo = method.ReturnType.GetGenericArguments()[0];
                return typeof(Task).GetMethod(nameof(Task.FromResult))!
                    .MakeGenericMethod(tipo)
                    .Invoke(null, new object?[] { new List<string>() })!;
            }
            throw new InvalidOperationException("Método no soportado por el repositorio de prueba: " + method?.Name);
        }
    }

    [Fact]
    public async Task CollectSinValores_SinDirectiva_LanzaColeccionVacia()
    {
        var repo = DispatchProxy.Create<IRepository, RepoStagingVacio>();

        await Assert.ThrowsAsync<ColeccionVaciaException>(() =>
            TemplateResolver.ResolverCollectAsync("{{collect:16:employeeId}}", repo, default, null));
    }

    [Fact]
    public async Task CollectSinValores_ConQuote_NoLanza()
    {
        var repo = DispatchProxy.Create<IRepository, RepoStagingVacio>();

        var resultado = await TemplateResolver.ResolverCollectAsync("{{collect:30:personIdExternal@quote}}", repo, default, null);

        Assert.DoesNotContain("{{collect", resultado);
    }
}
