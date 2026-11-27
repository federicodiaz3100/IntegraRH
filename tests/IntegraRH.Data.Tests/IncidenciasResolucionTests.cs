using IntegraRH.Core.Exceptions;
using IntegraRH.Core.Models;
using IntegraRH.Data.Repositories;
using Microsoft.Data.Sqlite;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>Resolución manual de incidencias y lista de claves del catálogo, sobre base temporal (fase 1 de M4).</summary>
public sealed class IncidenciasResolucionTests : IDisposable
{
    private const string Motivo = "SIN_EQUIVALENCIA";
    private readonly string _path = TestDb.NewTempDbPath();
    private readonly SqliteRepository _repo;

    public IncidenciasResolucionTests()
    {
        TestDb.CreatePlain(_path, interfaces: 1);
        _repo = new SqliteRepository($"Data Source={_path}");
        _repo.EnsureSchemaAsync().GetAwaiter().GetResult();

        // Fila padre de Log_Incidencias.InterfaceID (interfaz 20), igual que en IncidenciasRegistroTests.
        using var conn = new SqliteConnection($"Data Source={_path}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO Config_Interfaces (InterfaceID, NombreInterface) VALUES (20, 'IF_PRUEBA_RESOLUCION')";
        cmd.ExecuteNonQuery();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { File.Delete(_path); } catch (IOException) { }
    }

    private static IncidenciaRegistro Registro(long lote, string valor = "A", string motivo = Motivo)
    {
        var modo = IncidenciaReglas.ModoEjecucion(esSimulacion: true);
        var clave = IncidenciaReglas.ClaveIdempotencia(20, "3710", "10000002", "contrato", "contract", motivo, valor, modo);
        return new IncidenciaRegistro(
            ClaveIdempotencia: clave,
            InterfaceID: 20,
            TenantId: "3710",
            Legajo: "10000002",
            Dominio: "contrato",
            DominioID: null,
            CampoDestino: "contract",
            CampoLogico: "contrato",
            ValorCrudo: valor,
            MotivoCodigo: motivo,
            Detalle: "prueba",
            Origen: "TRANSFORM",
            LoteID: lote,
            PasoOrden: 3,
            PasoNombre: "TRANSFORM_EstructurasVisma",
            ModoEjecucion: modo,
            ReconciliacionID: null,
            EndpointID_Destino: null,
            CausaDetalle: null,
            CausaPasoOrden: null);
    }

    [Fact]
    public async Task MarcarResuelta_CambiaEstadoTipoYRegistraEvento()
    {
        var (id, _) = await _repo.RegistrarIncidenciaAsync(Registro(813));

        var r = await _repo.ResolverIncidenciaAsync(id, "RESUELTA_MANUAL", null, "tester");

        Assert.True(r.Permitido);
        var inc = await _repo.GetIncidenciaAsync(id);
        Assert.Equal("RESUELTA", inc!.Estado);
        Assert.Equal("RESUELTA_MANUAL", inc.TipoResolucion);
        Assert.Equal("tester", inc.ResueltoPor);
        Assert.Contains(await _repo.GetIncidenciaEventosAsync(id), e => e.Evento == "RESUELTA");
    }

    [Fact]
    public async Task Descartar_SinNota_SeDeniegaYLaIncidenciaSigueAbierta()
    {
        var (id, _) = await _repo.RegistrarIncidenciaAsync(Registro(813));

        var r = await _repo.ResolverIncidenciaAsync(id, "DESCARTADA_MANUAL", "   ", "tester");

        Assert.False(r.Permitido);
        Assert.Equal("ABIERTA", (await _repo.GetIncidenciaAsync(id))!.Estado);
    }

    [Fact]
    public async Task Descartar_ConNota_CambiaAEstadoDescartada()
    {
        var (id, _) = await _repo.RegistrarIncidenciaAsync(Registro(813));

        var r = await _repo.ResolverIncidenciaAsync(id, "DESCARTADA_MANUAL", "Duplicado en origen", "tester");

        Assert.True(r.Permitido);
        var inc = await _repo.GetIncidenciaAsync(id);
        Assert.Equal("DESCARTADA", inc!.Estado);
        Assert.Equal("Duplicado en origen", inc.NotaResolucion);
        Assert.Contains(await _repo.GetIncidenciaEventosAsync(id), e => e.Evento == "DESCARTADA");
    }

    [Fact]
    public async Task SegundaResolucion_SeDeniega()
    {
        var (id, _) = await _repo.RegistrarIncidenciaAsync(Registro(813));
        await _repo.ResolverIncidenciaAsync(id, "RESUELTA_MANUAL", null, "tester");

        var r = await _repo.ResolverIncidenciaAsync(id, "RESUELTA_MANUAL", null, "tester");

        Assert.False(r.Permitido);
    }

    [Fact]
    public async Task TipoFueraDeLaMatrizDelMotivo_LanzaConfiguracionException()
    {
        var (id, _) = await _repo.RegistrarIncidenciaAsync(Registro(813));

        // REPROCESADA no está en la matriz de SIN_EQUIVALENCIA: solo lo asigna el cierre automático.
        await Assert.ThrowsAsync<IncidenciaConfiguracionException>(
            () => _repo.ResolverIncidenciaAsync(id, "REPROCESADA", null, "tester"));
        Assert.Equal("ABIERTA", (await _repo.GetIncidenciaAsync(id))!.Estado);
    }

    [Fact]
    public async Task ClavesCatalogoVigentes_SoloVigentesDelEndpointYTenant()
    {
        // Staging_Catalogo la crea EnsureSchemaAsync (no se vuelve a crear aquí). Se insertan solo las
        // columnas sin default: EndpointID y ClaveNegocio (NOT NULL), más TenantId y EsVigente que filtra la consulta.
        using (var conn = new SqliteConnection($"Data Source={_path}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"INSERT INTO Staging_Catalogo (EndpointID, TenantId, ClaveNegocio, EsVigente) VALUES
                    (58, '3710', '4597', 1),
                    (58, '3710', '4598', 0),
                    (58, '3711', '9999', 1),
                    (59, '3710', '1111', 1);";
            cmd.ExecuteNonQuery();
        }

        var claves = await _repo.GetClavesCatalogoVigentesAsync(58, "3710");

        Assert.Equal(new[] { "4597" }, claves);
    }
}
