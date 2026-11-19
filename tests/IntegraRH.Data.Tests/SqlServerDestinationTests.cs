using System.Text.Json;
using Microsoft.Data.SqlClient;
using IntegraRH.Core.Models;
using IntegraRH.Engine.Http;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Tests puros de SqlServerDestination (sin conexión real): parsing de la URL de config,
/// validación anti-inyección de identificadores, generación del MERGE (UPSERT),
/// conversión de valores según TipoDato y armado de la cadena de conexión.
/// </summary>
public sealed class SqlServerDestinationTests
{
    private static ConfigEndpointColumnMapping Map(
        string columna, string tipo = "TEXT", bool clave = false, string? ruta = null) =>
        new() { RutaJSON = ruta ?? columna, NombreColumna = columna, TipoDato = tipo, EsClave = clave };

    // ── EsSqlServer / ParsearConexion ────────────────────────────────────────

    [Theory]
    [InlineData("sqlserver://MISEQ/IntegraRHDemo", true)]
    [InlineData("  SQLSERVER://x/y ", true)]           // tolerante a espacios y mayúsculas
    [InlineData("file:///C|/salida/", false)]
    [InlineData("https://api.example.com", false)]
    [InlineData(null, false)]
    public void EsSqlServer_ReconoceSoloElEsquema(string? url, bool esperado) =>
        Assert.Equal(esperado, SqlServerDestination.EsSqlServer(url));

    [Fact]
    public void ParsearConexion_InstanciaConBackslash_SeparaEnUltimaBarra()
    {
        var (servidor, bd) = SqlServerDestination.ParsearConexion(@"sqlserver://MISEQ\SQLEXPRESS/IntegraRHDemo");
        Assert.Equal(@"MISEQ\SQLEXPRESS", servidor);
        Assert.Equal("IntegraRHDemo", bd);
    }

    [Fact]
    public void ParsearConexion_Puerto_y_SlashFinal()
    {
        var (servidor, bd) = SqlServerDestination.ParsearConexion("sqlserver://localhost:1433/prueba/");
        Assert.Equal("localhost:1433", servidor);
        Assert.Equal("prueba", bd);
    }

    [Theory]
    [InlineData("sqlserver://servidor")]          // falta la base de datos
    [InlineData("sqlserver:///basedatos")]        // falta el servidor
    [InlineData("sqlserver://servidor/")]         // base vacía
    public void ParsearConexion_FormatosInvalidos_Lanzan(string url) =>
        Assert.Throws<ArgumentException>(() => SqlServerDestination.ParsearConexion(url));

    // ── ValidarObjeto (anti-inyección desde valores de config) ───────────────

    [Theory]
    [InlineData("Empleados", "[Empleados]")]
    [InlineData("dbo.Empleados", "[dbo].[Empleados]")]
    [InlineData("[My Table]", "[My Table]")]                 // ya entre corchetes, se conserva
    [InlineData("#temp", "[#temp]")]
    public void ValidarObjeto_NormalizaConCorchetes(string entrada, string esperada) =>
        Assert.Equal(esperada, SqlServerDestination.ValidarObjeto(entrada));

    [Theory]
    [InlineData("dbo.Tabla; DROP TABLE x")]      // punto y coma
    [InlineData("[bad]]name]")]                  // corchete cerrado evadido
    [InlineData("a.b.c.d")]                      // más de 3 segmentos
    [InlineData("1Empleado")]                    // empieza con dígito
    [InlineData("")]                             // vacío
    public void ValidarObjeto_NombresPeligrosos_O_Invalidos_Lanzan(string nombre) =>
        Assert.ThrowsAny<ArgumentException>(() => SqlServerDestination.ValidarObjeto(nombre));

    // ── ResolverTablaDestino ─────────────────────────────────────────────────

    [Fact]
    public void ResolverTablaDestino_SinParametro_Lanza()
    {
        var ep = new ConfigEndpoint { URL_Base = "sqlserver://s/bd", NombreEndpoint = "x" };
        var ex = Assert.Throws<InvalidOperationException>(() => SqlServerDestination.ResolverTablaDestino(ep));
        Assert.Contains("TargetTable", ex.Message);
    }

    [Fact]
    public void ResolverTablaDestino_ConParametro_ValidaYNormaliza()
    {
        var ep = new ConfigEndpoint
        {
            URL_Base = "sqlserver://s/bd",
            Params = new() { new() { NombreParametro = "TargetTable", ValorParametro = " dbo.Empleados " } }
        };
        Assert.Equal("[dbo].[Empleados]", SqlServerDestination.ResolverTablaDestino(ep));
    }

    // ── BuildUpsertSql ───────────────────────────────────────────────────────

    [Fact]
    public void BuildUpsert_MultiColumna_GeneraMergeCompleto()
    {
        var mappings = new[] { Map("idem", "INT", clave: true), Map("nombre"), Map("sueldo", "DECIMAL") };
        var sql = SqlServerDestination.BuildUpsertSql("[dbo].[Empleados]", mappings);

        Assert.Contains("MERGE INTO [dbo].[Empleados] WITH (HOLDLOCK) AS tgt", sql);
        Assert.Contains("USING (SELECT @p0 AS [idem], @p1 AS [nombre], @p2 AS [sueldo]) AS src", sql);
        Assert.Contains("ON tgt.[idem] = src.[idem]", sql);
        // UPDATE solo de las NO clave
        Assert.Contains("WHEN MATCHED THEN UPDATE SET tgt.[nombre] = src.[nombre], tgt.[sueldo] = src.[sueldo]", sql);
        Assert.Contains("WHEN NOT MATCHED THEN INSERT ([idem], [nombre], [sueldo]) VALUES (@p0, @p1, @p2);", sql);
    }

    [Fact]
    public void BuildUpsert_TodasClave_OmiteWhenMatched()
    {
        var mappings = new[] { Map("a", clave: true), Map("b", clave: true) };
        var sql = SqlServerDestination.BuildUpsertSql("[t]", mappings);

        Assert.DoesNotContain("WHEN MATCHED", sql);
        Assert.Contains("ON tgt.[a] = src.[a] AND tgt.[b] = src.[b]", sql);
    }

    [Fact]
    public void BuildUpsert_SinClave_Lanza() =>
        Assert.Throws<InvalidOperationException>(() =>
            SqlServerDestination.BuildUpsertSql("[t]", new[] { Map("a"), Map("b") }));

    [Fact]
    public void BuildUpsert_ColumnaInyectada_Lanza()
    {
        // El nombre de columna pasa por ValidarObjeto: algo no identificador se rechaza
        Assert.Throws<ArgumentException>(() =>
            SqlServerDestination.BuildUpsertSql("[t]", new[] { Map("x]); DROP TABLE y --", clave: true) }));
    }

    // ── ValorParaColumna ─────────────────────────────────────────────────────

    private static JsonElement Doc(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void Valores_ConversionPorTipo()
    {
        var raiz = Doc("""
            { "id": "42", "nombre": "Ana", "sueldo": "1234.56",
              "ts": "20261022153000", "dia": "2026-10-22", "activo": "sí",
              "datos": { "ciudad": "MDQ" }, "vacio": "" }
            """);

        Assert.Equal(42L, SqlServerDestination.ValorParaColumna(raiz, Map("id", "INT")));
        Assert.Equal("Ana", SqlServerDestination.ValorParaColumna(raiz, Map("nombre")));
        Assert.Equal(1234.56m, SqlServerDestination.ValorParaColumna(raiz, Map("sueldo", "DECIMAL")));
        Assert.Equal(new DateTime(2026, 10, 22, 15, 30, 0),
            SqlServerDestination.ValorParaColumna(raiz, Map("ts", "DATETIME")));
        Assert.Equal(new DateTime(2026, 10, 22),
            SqlServerDestination.ValorParaColumna(raiz, Map("dia", "DATE")));
        Assert.Equal(true, SqlServerDestination.ValorParaColumna(raiz, Map("activo", "BIT")));
        Assert.Equal("MDQ", SqlServerDestination.ValorParaColumna(raiz, Map("datos.ciudad", ruta: "datos.ciudad")));
        Assert.Equal(DBNull.Value, SqlServerDestination.ValorParaColumna(raiz, Map("vacio")));
        Assert.Equal(DBNull.Value, SqlServerDestination.ValorParaColumna(raiz, Map("noExiste")));
    }

    [Fact]
    public void ValoresTipoInvalido_LanzanFormatException()
    {
        Assert.Throws<FormatException>(() =>
            SqlServerDestination.ValorParaColumna(Doc("{ \"id\": \"abc\" }"), Map("col", "INT", ruta: "id")));
        Assert.Throws<FormatException>(() =>
            SqlServerDestination.ValorParaColumna(Doc("{ \"flag\": \"nope\" }"), Map("col", "BIT", ruta: "flag")));
        Assert.Throws<FormatException>(() =>
            SqlServerDestination.ValorParaColumna(Doc("{ \"f\": \"hoy\" }"), Map("col", "DATETIME", ruta: "f")));
    }

    // ── BuildConnectionString ────────────────────────────────────────────────

    private static ConfigEndpoint EpSql(params (string N, string V)[] ps)
    {
        var ep = new ConfigEndpoint { URL_Base = @"sqlserver://MISEQ\SQLEXPRESS/IntegraRHDemo" };
        foreach (var (n, v) in ps) ep.Params.Add(new() { NombreParametro = n, ValorParametro = v });
        return ep;
    }

    // Se re-parsea la cadena generada con SqlConnectionStringBuilder en vez de casar
    // texto crudo: el orden y forma de serialización son responsabilidad del driver.
    private static Microsoft.Data.SqlClient.SqlConnectionStringBuilder Conn(ConfigEndpoint ep, ConfigAuthentication? auth) =>
        new(SqlServerDestination.BuildConnectionString(ep, auth));

    [Fact]
    public void ConnString_AuthSql_UsaUsuarioPassword()
    {
        var csb = Conn(EpSql(),
            new ConfigAuthentication { TipoAuthRaw = "SQL_SERVER", Username = "sa", Password = "secreta" });
        Assert.Equal("sa", csb.UserID);
        Assert.Equal("secreta", csb.Password);
        Assert.False(csb.IntegratedSecurity);
        Assert.Equal(@"MISEQ\SQLEXPRESS", csb.DataSource);
        Assert.Equal("IntegraRHDemo", csb.InitialCatalog);
        Assert.True(csb.TrustServerCertificate);
        Assert.Equal(SqlConnectionEncryptOption.Mandatory, csb.Encrypt);   // default de seguridad on-premise
    }

    [Fact]
    public void ConnString_SinAuth_IntegradaWindows()
    {
        var csb = Conn(EpSql(), auth: null);
        Assert.True(csb.IntegratedSecurity);
        Assert.Empty(csb.UserID);
    }

    [Fact]
    public void ConnString_ParamsOverrideEncrypt()
    {
        var csb = Conn(EpSql(("Encrypt", "Optional"), ("TrustServerCertificate", "false")), auth: null);
        Assert.Equal(SqlConnectionEncryptOption.Optional, csb.Encrypt);
        Assert.False(csb.TrustServerCertificate);
    }
}
