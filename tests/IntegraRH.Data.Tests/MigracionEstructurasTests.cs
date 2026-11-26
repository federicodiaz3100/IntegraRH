using Microsoft.Data.Sqlite;
using IntegraRH.Data.Repositories;
using Xunit;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Migración de esquema de IF_ESTRUCTURAS: reconstrucción del CHECK de variables (FECHA),
/// idempotencia del bootstrap y el índice único filtrado de dominios por tipo.
/// </summary>
public sealed class MigracionEstructurasTests
{
    private const int EndpointPrueba = 9001;

    private static string PlainConnString(string dbPath) =>
        new SqliteConnectionStringBuilder
        {
            DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString();

    private static void Exec(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static string Escalar(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToString(cmd.ExecuteScalar()) ?? string.Empty;
    }

    private static void CrearEndpoint(SqliteConnection conn) =>
        Exec(conn, $"INSERT INTO Config_Endpoints (EndpointID, SistemaOrigen, NombreEndpoint, URL_Base, RutaEndpoint) VALUES ({EndpointPrueba},'SF','ep','http://x','/y')");

    private const string VariablesViejas = """
        CREATE TABLE Config_InterfaceVariables (
            InterfaceVariableID INTEGER PRIMARY KEY AUTOINCREMENT,
            InterfaceID INTEGER NOT NULL,
            Nombre TEXT NOT NULL COLLATE NOCASE,
            EndpointIDOrigen INTEGER NOT NULL,
            CampoOrigen TEXT NOT NULL,
            CampoFiltro TEXT NOT NULL,
            ParametroCorrelacion TEXT NOT NULL,
            TipoDato TEXT NOT NULL DEFAULT 'INTEGER' CHECK (TipoDato IN ('INTEGER','STRING')),
            EndpointIDFallback INTEGER NULL,
            CampoCorrelacionFallback TEXT NULL,
            RutaRespuestaFallback TEXT NULL,
            EsActivo INTEGER NOT NULL DEFAULT 1,
            UNIQUE (InterfaceID, Nombre),
            FOREIGN KEY (InterfaceID) REFERENCES Config_Interfaces(InterfaceID) ON DELETE CASCADE
        );
        """;

    [Fact]
    public async Task VariablesConCheckViejo_SeReconstruyen_ConservanIds_AceptanFecha()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var repo = new SqliteRepository(PlainConnString(dbPath));
            await repo.EnsureSchemaAsync();
            using (var conn = new SqliteConnection(PlainConnString(dbPath)))
            {
                conn.Open();
                Exec(conn, "DROP TABLE Config_InterfaceVariables");
                Exec(conn, VariablesViejas);
                Exec(conn, "INSERT INTO Config_Interfaces (NombreInterface) VALUES ('IF_TEST')");
                Exec(conn, """
                    INSERT INTO Config_InterfaceVariables (InterfaceVariableID, InterfaceID, Nombre, EndpointIDOrigen,
                        CampoOrigen, CampoFiltro, ParametroCorrelacion, TipoDato)
                    VALUES (41, 1, 'idPerson', 54, 'idPerson', 'fileNumber', 'empleado', 'INTEGER')
                    """);
            }

            await repo.EnsureVariablesSchemaAsync();

            using var check = new SqliteConnection(PlainConnString(dbPath));
            check.Open();
            Assert.Contains("'FECHA'", Escalar(check, "SELECT sql FROM sqlite_master WHERE name='Config_InterfaceVariables'"));
            Assert.Equal("41", Escalar(check, "SELECT InterfaceVariableID FROM Config_InterfaceVariables WHERE Nombre='idPerson'"));
            Exec(check, "INSERT INTO Config_InterfaceVariables (InterfaceID, Nombre, EndpointIDOrigen, CampoOrigen, CampoFiltro, ParametroCorrelacion, TipoDato) VALUES (1, 'fechaInicio', 54, 'startDate', 'fileNumber', 'empleado', 'FECHA')");
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task EsquemaEstructuras_DosVeces_NoCambiaNada()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var repo = new SqliteRepository(PlainConnString(dbPath));
            await repo.EnsureSchemaAsync();
            using (var conn = new SqliteConnection(PlainConnString(dbPath)))
            {
                conn.Open();
                CrearEndpoint(conn);
                Exec(conn, $"INSERT INTO Config_EstructurasDominio (TenantId, Rol, Codigo, IdTypeStructure, EndpointIDOrigen, CampoOrigen, EsActivo) VALUES ('3710','DOMINIO','empresa',10,{EndpointPrueba},'company',1)");
            }

            await repo.EnsureSchemaAsync();

            using var check = new SqliteConnection(PlainConnString(dbPath));
            check.Open();
            Assert.Equal("1", Escalar(check, "SELECT COUNT(*) FROM Config_EstructurasDominio"));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task IndiceFiltrado_AdmiteVariosNulos_RechazaTipoRepetidoPorTenant()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            TestDb.CreatePlain(dbPath);
            var repo = new SqliteRepository(PlainConnString(dbPath));
            await repo.EnsureSchemaAsync();
            using var conn = new SqliteConnection(PlainConnString(dbPath));
            conn.Open();
            CrearEndpoint(conn);

            Exec(conn, $"INSERT INTO Config_EstructurasDominio (TenantId, Rol, Codigo, IdTypeStructure, EndpointIDOrigen, CampoOrigen) VALUES ('3710','PENDIENTE','areaPersonal',NULL,{EndpointPrueba},'externalCode')");
            Exec(conn, $"INSERT INTO Config_EstructurasDominio (TenantId, Rol, Codigo, IdTypeStructure, EndpointIDOrigen, CampoOrigen) VALUES ('3710','FECHA_INICIO','inicio',NULL,{EndpointPrueba},'startDate')");
            Exec(conn, $"INSERT INTO Config_EstructurasDominio (TenantId, Rol, Codigo, IdTypeStructure, EndpointIDOrigen, CampoOrigen) VALUES ('3710','FECHA_FIN','fin',NULL,{EndpointPrueba},'endDate')");
            Exec(conn, $"INSERT INTO Config_EstructurasDominio (TenantId, Rol, Codigo, IdTypeStructure, EndpointIDOrigen, CampoOrigen) VALUES ('3710','DOMINIO','empresa',10,{EndpointPrueba},'company')");

            Assert.Throws<SqliteException>(() => Exec(conn,
                $"INSERT INTO Config_EstructurasDominio (TenantId, Rol, Codigo, IdTypeStructure, EndpointIDOrigen, CampoOrigen) VALUES ('3710','DOMINIO','sucursal',10,{EndpointPrueba},'location')"));
            Exec(conn, $"INSERT INTO Config_EstructurasDominio (TenantId, Rol, Codigo, IdTypeStructure, EndpointIDOrigen, CampoOrigen) VALUES ('9999','DOMINIO','empresa',10,{EndpointPrueba},'company')");
        }
        finally { TestDb.CleanupDb(dbPath); }
    }
}
