using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;
using IntegraRH.Data.Repositories;
using IntegraRH.Engine.Orchestration;
using Xunit;
using IntegrationContext = IntegraRH.Core.Models.IntegrationContext;

namespace IntegraRH.Data.Tests;

/// <summary>
/// Tests de la primitiva de reconciliación: normalización/transformación (puras),
/// builder de JSON (constantes tipadas + arreglo documents[] + fecha SF) y el clasificador
/// <see cref="ReconcileTransform"/> end-to-end sobre un staging real (C1/C2/C5/C7 + desempate
/// por fila preferida + enrutado a destino de la matriz).
/// </summary>
public class ReconciliacionTransformTests
{
    // ───────────────────────── Normalización (pura) ─────────────────────────

    [Theory]
    [InlineData("20-07341220-0", "digits", "20073412200")]
    [InlineData("73.412.220", "digits", "73412220")]
    [InlineData("  abc ", "trim", "abc")]
    [InlineData("abc", "upper", "ABC")]
    [InlineData("  Ab C ", null, "Ab C")]        // sin token: solo trim
    [InlineData("", "digits", "")]
    public void NormalizarClave_aplica_token(string valor, string? token, string esperado)
        => Assert.Equal(esperado, Normalizacion.NormalizarClave(valor, token));

    [Theory]
    [InlineData("11/03/2025", "2025-11-03T00:00:00")]  // MM/DD/YYYY (SF), no DD/MM
    [InlineData("05/12/1956", "1956-05-12T00:00:00")]
    [InlineData("1/9/2020", "2020-01-09T00:00:00")]     // un dígito
    [InlineData("2025-11-03", "2025-11-03T00:00:00")]   // tolera ISO
    [InlineData("", null)]
    [InlineData("no-es-fecha", null)]
    public void AplicarTransformacion_sfdate_convierteMMDD(string? valor, string? esperado)
        => Assert.Equal(esperado, Normalizacion.AplicarTransformacion(valor, "sfdate_mdyyyy_iso"));

    [Theory]
    [InlineData("/Date(1767225600000)/", "2026-01-01T00:00:00")]        // ms UTC (formato real del OData SF)
    [InlineData("/Date(633225600000)/", "1990-01-25T00:00:00")]
    [InlineData("/Date(1767225600000+0000)/", "2026-01-01T00:00:00")]   // con offset
    [InlineData("/Date(-633225600000)/", "1949-12-08T00:00:00")]        // pre-epoch (negative ms)
    [InlineData("/Date(abc)/", null)]
    [InlineData("/Date()/", null)]
    public void AplicarTransformacion_sfdate_convierte_envolvente_Date(string? valor, string? esperado)
        => Assert.Equal(esperado, Normalizacion.AplicarTransformacion(valor, "sfdate_mdyyyy_iso"));

    [Theory]
    [InlineData("23.445.567", "23445567")]           // DNI con puntos: el destino lo pide sin separadores
    [InlineData("20-07341220-0", "20-07341220-0")]  // CUIL: el patrón del destino exige los guiones
    [InlineData(" 98.788.799 ", "98788799")]
    [InlineData("", "")]
    public void AplicarTransformacion_digitsDash_conservaSoloGuiones(string? valor, string? esperado)
        => Assert.Equal(esperado, Normalizacion.AplicarTransformacion(valor, "digits_dash"));

    // ───────────────────────── Builder de JSON (puro) ─────────────────────────

    [Fact]
    public void Builder_ConstantesTipadas_Y_ArregloDocuments_Y_Fecha()
    {
        var mappings = new List<TransformMapping>
        {
            new() { Orden = 1, CampoDestino = "fileNumber", EndpointIDOrigen = 10, NombreCampoOrigen = "personIdExternal", EsClaveConsolidacion = true },
            new() { Orden = 2, CampoDestino = "active", EndpointIDOrigen = 0, NombreCampoOrigen = "", ValorConstante = "true", Transformacion = "bool" },
            new() { Orden = 3, CampoDestino = "idOrganizationModel", EndpointIDOrigen = 0, NombreCampoOrigen = "", ValorConstante = "3", Transformacion = "int" },
            new() { Orden = 4, CampoDestino = "dateOfBirth", EndpointIDOrigen = 8, NombreCampoOrigen = "dateOfBirth", Transformacion = "sfdate_mdyyyy_iso" },
            new() { Orden = 5, CampoDestino = "number", EndpointIDOrigen = 10, NombreCampoOrigen = "nationalId", RutaDestino = "documents[]" },
            new() { Orden = 6, CampoDestino = "idType", EndpointIDOrigen = 0, NombreCampoOrigen = "", ValorConstante = "5", Transformacion = "int", RutaDestino = "documents[]" },
        };
        var grupo = new List<StagingRow>
        {
            new() { EndpointID = 10, Campos = new() { ["personIdExternal"] = "103310", ["nationalId"] = "20-07341220-0" } },
            new() { EndpointID = 8,  Campos = new() { ["dateOfBirth"] = "05/12/1956" } },
        };

        var json = EntidadJsonBuilder.ConstruirEntidad(mappings, grupo).ToJsonString();
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;

        Assert.Equal("103310", r.GetProperty("fileNumber").GetString());
        Assert.Equal(JsonValueKind.True, r.GetProperty("active").ValueKind);       // bool, no "true"
        Assert.Equal(3, r.GetProperty("idOrganizationModel").GetInt32());          // number, no "3"
        Assert.Equal("1956-05-12T00:00:00", r.GetProperty("dateOfBirth").GetString());
        var documents = r.GetProperty("documents");
        Assert.Equal(JsonValueKind.Array, documents.ValueKind);
        Assert.Equal(1, documents.GetArrayLength());
        Assert.Equal("20-07341220-0", documents[0].GetProperty("number").GetString());
        Assert.Equal(5, documents[0].GetProperty("idType").GetInt32());
    }

    // ── Guardián de arreglo: 'documents[]?documentIdentifier' ───────────────────

    /// <summary>Mappings de un alta de familiar: relative/person siempre, documents sólo si hay doc.</summary>
    private static List<TransformMapping> MappingsFamiliarConGuardian() => new()
    {
        new() { Orden = 1, CampoDestino = "name", EndpointIDOrigen = 30, NombreCampoOrigen = "firstName", RutaDestino = "person" },
        new() { Orden = 2, CampoDestino = "idEntityType", EndpointIDOrigen = 0, NombreCampoOrigen = "", ValorConstante = "1", Transformacion = "int", RutaDestino = "person" },
        new() { Orden = 3, CampoDestino = "idDocumentType", EndpointIDOrigen = 0, NombreCampoOrigen = "", ValorConstante = "1", Transformacion = "int", RutaDestino = "documents[]?documentIdentifier" },
        new() { Orden = 4, CampoDestino = "documentIdentifier", EndpointIDOrigen = 30, NombreCampoOrigen = "nationalId", RutaDestino = "documents[]?documentIdentifier", Transformacion = "digits" },
        new() { Orden = 5, CampoDestino = "mainDocument", EndpointIDOrigen = 0, NombreCampoOrigen = "", ValorConstante = "true", Transformacion = "bool", RutaDestino = "documents[]?documentIdentifier" },
    };

    [Fact]
    public void Builder_Guardian_SinDocumento_NoEmiteElArreglo()
    {
        // El familiar no tiene nationalId en SSFF: el bloque documents[] se omite ENTERO (si se
        // emitiera con documentIdentifier vacío, Visma responde 400 DocumentIdentifierIsRequired).
        var grupo = new List<StagingRow>
        {
            new() { EndpointID = 30, Campos = new() { ["firstName"] = "Marino" } },
        };

        using var doc = JsonDocument.Parse(
            EntidadJsonBuilder.ConstruirEntidad(MappingsFamiliarConGuardian(), grupo).ToJsonString());
        var r = doc.RootElement;

        Assert.Equal("Marino", r.GetProperty("person").GetProperty("name").GetString());
        Assert.Equal(1, r.GetProperty("person").GetProperty("idEntityType").GetInt32());
        Assert.False(r.TryGetProperty("documents", out _));
    }

    [Fact]
    public void Builder_Guardian_ConDocumento_EmiteElArregloCompleto()
    {
        var grupo = new List<StagingRow>
        {
            new() { EndpointID = 30, Campos = new() { ["firstName"] = "Marino", ["nationalId"] = "30-12345678-9" } },
        };

        using var doc = JsonDocument.Parse(
            EntidadJsonBuilder.ConstruirEntidad(MappingsFamiliarConGuardian(), grupo).ToJsonString());
        var documents = doc.RootElement.GetProperty("documents");

        Assert.Equal(1, documents.GetArrayLength());
        Assert.Equal("30123456789", documents[0].GetProperty("documentIdentifier").GetString()); // digits
        Assert.Equal(1, documents[0].GetProperty("idDocumentType").GetInt32());
        Assert.True(documents[0].GetProperty("mainDocument").GetBoolean());
    }

    // ── Tipo de documento traducido desde el origen (cardType) ────────────────────

    /// <summary>El tipo de documento se traduce del <c>cardType</c> que manda el origen en vez de
    /// una constante: el destino usa 1=DNI y 10=CUIL (5 es Pasaporte), y su patrón de número es
    /// distinto por tipo, así que el identificador conserva los guiones del CUIL.</summary>
    private static List<TransformMapping> MappingsDocumentoTraducido() => new()
    {
        new() { Orden = 1, CampoDestino = "idType", EndpointIDOrigen = 48, NombreCampoOrigen = "cardType", Transformacion = "map:DNI=1,cuil=10", RutaDestino = "documents[]" },
        new() { Orden = 2, CampoDestino = "number", EndpointIDOrigen = 48, NombreCampoOrigen = "nationalId", Transformacion = "digits_dash", RutaDestino = "documents[]", EsClaveConsolidacion = true },
    };

    [Theory]
    [InlineData("DNI", "23.445.567", 1, "23445567")]
    [InlineData("cuil", "20-07341220-0", 10, "20-07341220-0")]
    public void Builder_TraduceTipoDeDocumento_SegunCardType(string cardType, string nationalId, int idType, string number)
    {
        var grupo = new List<StagingRow>
        {
            new() { EndpointID = 48, Campos = new() { ["cardType"] = cardType, ["nationalId"] = nationalId } },
        };

        using var doc = JsonDocument.Parse(
            EntidadJsonBuilder.ConstruirEntidad(MappingsDocumentoTraducido(), grupo).ToJsonString());
        var d = doc.RootElement.GetProperty("documents")[0];

        Assert.Equal(idType, d.GetProperty("idType").GetInt32());   // map emite number, no texto
        Assert.Equal(number, d.GetProperty("number").GetString());
    }

    // ── Value-lookup con default por clave vacía (maritalStatus) ────────────────

    /// <summary>El estado civil se traduce del código SSFF (10819=Soltero→8, 10820=Casado→2) y,
    /// cuando SSFF no informa el dato (null), el par de clave vacía <c>,=1</c> lo manda a SIN DATOS.</summary>
    private static List<TransformMapping> MappingsMaritalStatus(string spec) => new()
    {
        new() { Orden = 1, CampoDestino = "idMaritalStatus", EndpointIDOrigen = 47, NombreCampoOrigen = "maritalStatus", Transformacion = spec },
    };

    [Theory]
    [InlineData("10819", 8)]
    [InlineData("10820", 2)]
    public void Builder_TraduceMaritalStatus_SegunCodigoSsff(string maritalStatus, int esperado)
    {
        var grupo = new List<StagingRow>
        {
            new() { EndpointID = 47, Campos = new() { ["maritalStatus"] = maritalStatus } },
        };

        using var doc = JsonDocument.Parse(
            EntidadJsonBuilder.ConstruirEntidad(MappingsMaritalStatus("map:10819=8,10820=2,=1"), grupo).ToJsonString());

        Assert.Equal(esperado, doc.RootElement.GetProperty("idMaritalStatus").GetInt32());
    }

    [Fact]
    public void Builder_MaritalStatusNulo_ConClaveVacia_UsaDefaultSinDatos()
    {
        // SSFF no informa maritalStatus (null en staging): el par ',=1' lo resuelve a SIN DATOS.
        var grupo = new List<StagingRow>
        {
            new() { EndpointID = 47, Campos = new() { ["maritalStatus"] = null } },
        };

        using var doc = JsonDocument.Parse(
            EntidadJsonBuilder.ConstruirEntidad(MappingsMaritalStatus("map:10819=8,10820=2,=1"), grupo).ToJsonString());

        Assert.Equal(1, doc.RootElement.GetProperty("idMaritalStatus").GetInt32());
    }

    [Fact]
    public void Builder_MaritalStatusNulo_SinClaveVacia_QuedaNulo()
    {
        // Retrocompatibilidad: si el spec no declara clave vacía, el origen nulo sigue emitiendo null.
        var grupo = new List<StagingRow>
        {
            new() { EndpointID = 47, Campos = new() { ["maritalStatus"] = null } },
        };

        using var doc = JsonDocument.Parse(
            EntidadJsonBuilder.ConstruirEntidad(MappingsMaritalStatus("map:10819=8,10820=2"), grupo).ToJsonString());

        Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("idMaritalStatus").ValueKind);
    }

    // ───────────────── ReconcileTransform end-to-end (repo real) ─────────────────

    private const string Esquema = """
CREATE TABLE Config_InterfaceVariables (InterfaceVariableID INTEGER PRIMARY KEY, InterfaceID INTEGER NOT NULL, Nombre TEXT COLLATE NOCASE, EndpointIDOrigen INTEGER, CampoOrigen TEXT, CampoFiltro TEXT, ParametroCorrelacion TEXT, TipoDato TEXT DEFAULT 'INTEGER', EndpointIDFallback INTEGER, CampoCorrelacionFallback TEXT, RutaRespuestaFallback TEXT, EsActivo INTEGER DEFAULT 1);
CREATE TABLE Log_ExecutionBatches (LoteID INTEGER PRIMARY KEY, InterfaceID INTEGER);
INSERT INTO Log_ExecutionBatches VALUES (1,1);
CREATE TABLE Config_EndpointHeaders (HeaderID INTEGER PRIMARY KEY, EndpointID INTEGER, HeaderNombre TEXT, HeaderValor TEXT, EsDinamico INTEGER, EsActivo INTEGER);
CREATE TABLE Config_EndpointParams (ParamID INTEGER PRIMARY KEY, EndpointID INTEGER, NombreParametro TEXT, ValorParametro TEXT, EsDinamico INTEGER, EsActivo INTEGER);
CREATE TABLE Config_EndpointColumnMappings (MappingID INTEGER PRIMARY KEY, EndpointID INTEGER, RutaJSON TEXT, NombreColumna TEXT, TipoDato TEXT, EsClave INTEGER, Orden INTEGER, EsActivo INTEGER);
CREATE TABLE Config_Interfaces (InterfaceID INTEGER PRIMARY KEY AUTOINCREMENT, NombreInterface TEXT NOT NULL);
CREATE TABLE Config_Endpoints (EndpointID INTEGER PRIMARY KEY AUTOINCREMENT, SistemaOrigen TEXT NOT NULL, NombreEndpoint TEXT NOT NULL, URL_Base TEXT NOT NULL DEFAULT 'http://x', RutaEndpoint TEXT NOT NULL DEFAULT '/y', MetodoHTTP TEXT NOT NULL DEFAULT 'GET', TablaStagingDestino TEXT NOT NULL DEFAULT 'Staging_GenericData', EsActivo INTEGER NOT NULL DEFAULT 1,
AuthID INTEGER, SinApi INTEGER DEFAULT 0, Tratar404ComoFallida INTEGER NOT NULL DEFAULT 0, TipoBody TEXT DEFAULT 'NONE', BodyTemplate TEXT, TenantCode TEXT,
SoportaPaginacion INTEGER DEFAULT 0, TipoPaginacion TEXT, JSONPath_PaginaActual TEXT, JSONPath_TotalPaginas TEXT,
JSONPath_TotalRegistros TEXT, JSONPath_EsUltimaPagina TEXT, JSONPath_CursorSiguiente TEXT, NombreParamPagina TEXT,
NombreParamTamano TEXT, TamanoPagina INTEGER, JSONPath_NodosDatos TEXT DEFAULT '$.data', PaginaInicial INTEGER DEFAULT 1,
CheckpointHabilitado INTEGER DEFAULT 0, CheckpointCampo TEXT, CheckpointTipo TEXT, CheckpointOperador TEXT);
CREATE TABLE Config_FieldMappings (MappingID INTEGER PRIMARY KEY AUTOINCREMENT, EndpointID INTEGER NOT NULL, JSON_Path TEXT NOT NULL, ColumnaStaging TEXT NOT NULL, TipoDato TEXT NOT NULL DEFAULT 'TEXT', NombreCampoDestino TEXT NOT NULL, EsClaveNegocio INTEGER NOT NULL DEFAULT 0, EsActivo INTEGER NOT NULL DEFAULT 1);
CREATE TABLE Config_TransformMappings (TransformMappingID INTEGER PRIMARY KEY AUTOINCREMENT, InterfaceID INTEGER NOT NULL, CampoDestino TEXT NOT NULL, EndpointIDOrigen INTEGER NOT NULL DEFAULT 0, NombreCampoOrigen TEXT NOT NULL DEFAULT '', EsClaveConsolidacion INTEGER NOT NULL DEFAULT 0, EsObligatorio INTEGER NOT NULL DEFAULT 0, ExigirEquivalencia INTEGER NOT NULL DEFAULT 0, TratamientoVacio TEXT NOT NULL DEFAULT 'LEGACY', RutaDestino TEXT NULL, Orden INTEGER NOT NULL DEFAULT 0, EsActivo INTEGER NOT NULL DEFAULT 1, ValorConstante TEXT NULL, Transformacion TEXT NULL, ReconciliacionID INTEGER NULL, EndpointID_Destino INTEGER NULL);
CREATE TABLE Config_Reconciliaciones (ReconciliacionID INTEGER PRIMARY KEY AUTOINCREMENT, InterfaceID INTEGER NOT NULL, Nombre TEXT NOT NULL, EndpointID_Derecha INTEGER NOT NULL, EndpointsIzquierda TEXT NULL, CampoClave_Izquierda TEXT NOT NULL, Normalizacion_Izquierda TEXT NULL, CampoPreferencia_Izquierda TEXT NULL, ValorPreferencia_Izquierda TEXT NULL, CampoClave_Derecha TEXT NOT NULL, Normalizacion_Derecha TEXT NULL, PoliticaNullClave TEXT NOT NULL DEFAULT 'CUARENTENA', EsActivo INTEGER NOT NULL DEFAULT 1);
CREATE TABLE Config_ReconciliacionAcciones (AccionID INTEGER PRIMARY KEY AUTOINCREMENT, ReconciliacionID INTEGER NOT NULL, Codigo TEXT NOT NULL, Accion TEXT NOT NULL, EndpointID_Destino INTEGER NULL, EsActivo INTEGER NOT NULL DEFAULT 1);
CREATE TABLE Config_ReconciliacionCampos (CampoID INTEGER PRIMARY KEY AUTOINCREMENT, ReconciliacionID INTEGER NOT NULL, CampoIzquierda TEXT NOT NULL, CampoDerecha TEXT NOT NULL, Normalizacion TEXT NULL, EsActivo INTEGER NOT NULL DEFAULT 1);
CREATE TABLE Staging_GenericData (StagingID INTEGER PRIMARY KEY AUTOINCREMENT, EndpointID INTEGER NOT NULL, LoteID INTEGER NOT NULL, TenantId TEXT NULL, TipoNovedad TEXT NULL, Value001 TEXT NULL, Value002 TEXT NULL, Value003 TEXT NULL, Value004 TEXT NULL, Value005 TEXT NULL, Value006 TEXT NULL);
CREATE TABLE Outbound_PayloadQueue (OutboundID INTEGER PRIMARY KEY AUTOINCREMENT, LoteID INTEGER NOT NULL, InterfaceID INTEGER NOT NULL, EndpointID_Destino INTEGER NOT NULL, PayloadJSON TEXT NOT NULL, Estado TEXT NOT NULL DEFAULT 'PENDIENTE', Intentos INTEGER NOT NULL DEFAULT 0, HTTP_StatusCode INTEGER NULL, RespuestaDestino TEXT NULL, DetalleError TEXT NULL, FechaCreacion TEXT NOT NULL DEFAULT (datetime('now')), FechaEnvio TEXT NULL, PathVariables TEXT NULL, MotivoBloqueo TEXT NULL, FechaBloqueo TEXT NULL);
CREATE TABLE Log_ExecutionSteps (StepID INTEGER PRIMARY KEY AUTOINCREMENT, LoteID INTEGER NOT NULL, PasoNumero INTEGER NOT NULL, NombrePaso TEXT NOT NULL, EstadoPaso TEXT NOT NULL DEFAULT 'INICIADO', FechaInicio TEXT NOT NULL DEFAULT (datetime('now')), FechaFin TEXT NULL, Duracion_Ms INTEGER NULL, RegistrosAfectados INTEGER NULL, HTTP_StatusCode INTEGER NULL, ContextoPayload TEXT NULL, DetalleError TEXT NULL, FechaCreacion TEXT NOT NULL DEFAULT (datetime('now')), RegistrosRecibidos INTEGER NULL, RegistrosNuevos INTEGER NULL, RegistrosModificados INTEGER NULL, RegistrosSinCambios INTEGER NULL, RegistrosEntrada INTEGER NULL, RegistrosSalida INTEGER NULL, RegistrosDescartados INTEGER NULL, BloqueosValidacion INTEGER NULL);
CREATE TABLE Log_ReconciliacionDetalle (DetalleID INTEGER PRIMARY KEY AUTOINCREMENT, LoteID INTEGER NOT NULL, InterfaceID INTEGER NOT NULL, ReconciliacionID INTEGER NOT NULL, ClaveNegocio TEXT NULL, ClaveNormalizada TEXT NULL, Codigo TEXT NOT NULL, Accion TEXT NOT NULL, EndpointID_Destino INTEGER NULL, Motivo TEXT NULL, FechaCreacion TEXT NOT NULL DEFAULT (datetime('now')));
""";

    [Fact]
    public async Task ReconcileTransform_Clasifica_y_Enruta()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            Seed(dbPath);
            var repo = NewRepo(dbPath);
            var tx = new ReconcileTransform(repo, NullLogger<ReconcileTransform>.Instance);
            var ctx = new IntegrationContext { LoteID = 1, InterfaceID = 1, TenantPaso = "3710" };

            var result = await tx.ExecuteAsync(ctx, endpointIdDestino: null, CancellationToken.None);

            Assert.True(result.Exitoso, result.DetalleError);
            Assert.Equal(4, result.RegistrosEntrada);   // P1,P2,P3,P4
            Assert.Equal(1, result.RegistrosSalida);    // solo C1 encolado

            var payloads = LeerPayloads(dbPath);
            Assert.Single(payloads);
            Assert.Equal(21, payloads[0].Destino);

            using var doc = JsonDocument.Parse(payloads[0].Json);
            var r = doc.RootElement;
            Assert.Equal("P2", r.GetProperty("fileNumber").GetString());
            Assert.Equal("55-6666667-7", r.GetProperty("documents")[0].GetProperty("number").GetString());
            Assert.Equal(5, r.GetProperty("documents")[0].GetProperty("idType").GetInt32());
            Assert.Equal(JsonValueKind.True, r.GetProperty("active").ValueKind);
            Assert.Equal("2025-11-03T00:00:00", r.GetProperty("dateOfBirth").GetString());
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task ReconcileTransform_PreferenciaEligeFilaPrimary()
    {
        // P1 tiene dos filas ep10: isPrimary=false (77777777) y isPrimary=true (11-2223334-4).
        // Visma tiene '1122233344'. Si elige la primary → clave 1122233344 → C2 (no se encola).
        // Si eligiera la otra (77777777) → C1 (se encolaría). La matriz no tiene C2→enqueue,
        // así que la ausencia de payload prueba que ganó la fila preferida.
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            Seed(dbPath);
            var repo = NewRepo(dbPath);
            var tx = new ReconcileTransform(repo, NullLogger<ReconcileTransform>.Instance);
            var ctx = new IntegrationContext { LoteID = 1, InterfaceID = 1, TenantPaso = "3710" };
            await tx.ExecuteAsync(ctx, null, CancellationToken.None);

            var payloads = LeerPayloads(dbPath);
            // El único encolado es P2 (C1). P1 queda C2 porque la preferencia eligió la fila
            // isPrimary=true (clave 1122233344), que sí está en Visma.
            var p = Assert.Single(payloads);
            Assert.Equal(21, p.Destino);
            using var doc = JsonDocument.Parse(p.Json);
            Assert.Equal("P2", doc.RootElement.GetProperty("fileNumber").GetString());
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    // ───────────── Persistencia de la config de transform (UI → repo → Engine) ─────────────

    [Fact]
    public async Task SaveTransformMappings_Preserva_ConstantesYTransformaciones()
    {
        // Regresión: el guardado de /transforms hace DELETE+INSERT. Si no reescribe
        // ValorConstante/Transformacion, editar cualquier interfaz sembrada por SQL
        // destruye silenciosamente sus constantes tipadas y sus conversiones de fecha.
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            Seed(dbPath);
            var repo = NewRepo(dbPath);

            await repo.SaveTransformMappingsAsync(1, new List<TransformMapping>
            {
                new() { CampoDestino = "fileNumber", EndpointIDOrigen = 10, NombreCampoOrigen = "personIdExternal", EsClaveConsolidacion = true, Orden = 1 },
                new() { CampoDestino = "active", EndpointIDOrigen = 0, NombreCampoOrigen = "", ValorConstante = "true", Transformacion = "bool", Orden = 2 },
                new() { CampoDestino = "dateOfBirth", EndpointIDOrigen = 8, NombreCampoOrigen = "dateOfBirth", Transformacion = "sfdate_mdyyyy_iso", Orden = 3 },
            });

            var leidos = await repo.GetTransformMappingsAsync(1);

            var constante = Assert.Single(leidos, m => m.CampoDestino == "active");
            Assert.Equal("true", constante.ValorConstante);
            Assert.Equal("bool", constante.Transformacion);

            var fecha = Assert.Single(leidos, m => m.CampoDestino == "dateOfBirth");
            Assert.Null(fecha.ValorConstante);
            Assert.Equal("sfdate_mdyyyy_iso", fecha.Transformacion);

            var clave = Assert.Single(leidos, m => m.CampoDestino == "fileNumber");
            Assert.True(clave.EsClaveConsolidacion);
            Assert.Null(clave.ValorConstante);
            Assert.Null(clave.Transformacion);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task SaveTransformMappings_Preserva_Etiquetado_por_Reconciliacion_Y_Destino()
    {
        // Regresión: /transforms hace DELETE+INSERT al guardar. Si no reescribe
        // ReconciliacionID/EndpointID_Destino, editar una interface con varias reconciliaciones
        // (IF_LEGAJO) destruye en silencio el payload por entidad y por destino, y el transform
        // se queda sin mappings que aplicar.
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            SeedCuerposPorDestino(dbPath);
            var repo = NewRepo(dbPath);

            var originales = await repo.GetTransformMappingsAsync(1, 1);
            Assert.NotEmpty(originales);
            await repo.SaveTransformMappingsAsync(1, originales);

            var leidos = await repo.GetTransformMappingsAsync(1, 1);
            Assert.Equal(originales.Count, leidos.Count);

            Assert.Null(Assert.Single(leidos, m => m.CampoDestino == "id").EndpointID_Destino);
            Assert.Equal(21, Assert.Single(leidos, m => m.CampoDestino == "number").EndpointID_Destino);
            Assert.Equal(22, Assert.Single(leidos, m => m.CampoDestino == "documentIdentifier").EndpointID_Destino);
            Assert.All(leidos, m => Assert.Equal(1, m.ReconciliacionID));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    // ─────────── Embudo del transform: que la página cierre la cuenta ───────────

    [Fact]
    public async Task ReconcileTransform_Reporta_Desglose_Y_Cierra_El_Embudo()
    {
        // El Monitor solo tiene columnas de Entrada/Salida/Descartados; sin el desglose la
        // diferencia entre lo que entró y lo que salió quedaba invisible (había que leer el
        // log del Engine). El handler ahora reporta C1/C3/C2 + el resumen por clase.
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            Seed(dbPath);   // P1→C2, P2→C1, P3→C5, P4→C7 (sin Filtro → nada descartado)
            var repo = NewRepo(dbPath);
            var tx = new ReconcileTransform(repo, NullLogger<ReconcileTransform>.Instance);
            var ctx = new IntegrationContext { LoteID = 1, InterfaceID = 1, TenantPaso = "3710" };

            var r = await tx.ExecuteAsync(ctx, endpointIdDestino: null, CancellationToken.None);

            Assert.True(r.Exitoso, r.DetalleError);
            Assert.Equal(4, r.RegistrosEntrada);
            Assert.Equal(1, r.RegistrosSalida);        // P2 encolado
            Assert.Equal(0, r.RegistrosDescartados);   // sin Filtro
            Assert.Equal(1, r.RegistrosNuevos);        // C1 entregado a alta (P2)
            Assert.Equal(0, r.RegistrosModificados);   // no hay C3 en este staging
            Assert.Equal(1, r.RegistrosSinCambios);    // P1 (C2 SKIP): entró y no se entregó

            // Invariante: todo lo que entró tiene destino contable (2 van a cuarentena: C5, C7).
            Assert.Equal(
                4, (r.RegistrosSalida ?? 0) + (r.RegistrosDescartados ?? 0)
                     + (r.RegistrosSinCambios ?? 0) + 2);

            Assert.NotNull(r.ResumenPaso);
            Assert.Contains("[C1:1, C2:1, C5:1, C7:1]", r.ResumenPaso);
            Assert.Contains("cuarentena 2", r.ResumenPaso);
            Assert.Contains("C4(no-tocar) 0", r.ResumenPaso);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task FinalizarPaso_AnexaResumen_Sin_Pisar_El_Contexto_Y_Persiste_El_Desglose()
    {
        // El cierre del paso escribe sobre la fila que abrió IniciarPasoAsync. Si el UPDATE
        // asignara ContextoPayload a secas, el "Handler: …; EndpointID destino: …" original
        // desaparecería de la página; y si no escribiera el desglose, el embudo no cierra.
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            Seed(dbPath);
            var log = new ExecutionLogger(NewRepo(dbPath));

            var stepID = await log.IniciarPasoAsync(
                1, 60, "TRANSFORM_Reconcile", "Handler: Reconcile; EndpointID destino: 21");
            await log.FinalizarPasoAsync(
                stepID, "EXITO", registrosAfectados: 1,
                entrada: 4, salida: 1, descartados: 0,
                nuevos: 1, modificados: 0, sinCambios: 1,
                resumen: "[C1:1, C2:1] encolados 1; omitidas 1; cuarentena 2; C4(no-tocar) 0");

            var fila = LeerStep(dbPath, stepID);
            Assert.Equal(
                "Handler: Reconcile; EndpointID destino: 21 | [C1:1, C2:1] encolados 1; omitidas 1; cuarentena 2; C4(no-tocar) 0",
                fila.Contexto);
            Assert.Equal(1, fila.Nuevos);
            Assert.Equal(0, fila.Modificados);
            Assert.Equal(1, fila.SinCambios);
            Assert.Equal(4, fila.Entrada);
            Assert.Equal("EXITO", fila.Estado);

            // Un cierre sin resumen ni desglose (otros handlers / salida) no toca el contexto.
            var step2 = await log.IniciarPasoAsync(1, 70, "OUTBOUND_DISPATCH", "EndpointID destino: 21");
            await log.FinalizarPasoAsync(step2, "EXITO", registrosAfectados: 1);
            var fila2 = LeerStep(dbPath, step2);
            Assert.Equal("EndpointID destino: 21", fila2.Contexto);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    // ─────── Guarda del lado derecho vacío (clase C6) ───────
    //
    // Un destino sin claves útiles da la misma foto estén realmente vacías (tenant nuevo) o
    // se haya leído mal (JSONPath roto, API degradada). Sin guarda, cada entidad izquierda
    // clasifica C1 y la interface encolaría una avalancha de altas que el destino rechaza.

    [Fact]
    public async Task ReconcileTransform_DerechaVacia_SinAccionC6_Falla_Y_NoEncolaNada()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            Seed(dbPath);
            using (var conn = Open(dbPath))
                Exec(conn, "DELETE FROM Staging_GenericData WHERE EndpointID=16;"); // Visma = 0 filas

            var repo = NewRepo(dbPath);
            var tx = new ReconcileTransform(repo, NullLogger<ReconcileTransform>.Instance);
            var ctx = new IntegrationContext { LoteID = 1, InterfaceID = 1, TenantPaso = "3710" };

            var r = await tx.ExecuteAsync(ctx, endpointIdDestino: null, CancellationToken.None);

            Assert.False(r.Exitoso);
            Assert.Contains("no aportó ninguna clave", r.DetalleError);
            Assert.Contains("C6", r.DetalleError);            // dice qué acción hay que configurar
            Assert.Empty(LeerPayloads(dbPath));               // y no encoló ni una sola alta
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task ReconcileTransform_DerechaVacia_ConAccionC6Enqueue_HaceLaAltaInicial()
    {
        // El escape hatch tiene que funcionar: un tenant nuevo se carga TODO por decisión
        // explícita del operador, no porque el motor no pudiera leer el destino.
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            Seed(dbPath);
            using (var conn = Open(dbPath))
            {
                Exec(conn, "DELETE FROM Staging_GenericData WHERE EndpointID=16;");
                Exec(conn, @"INSERT INTO Config_ReconciliacionAcciones
                                 (ReconciliacionID, Codigo, Accion, EndpointID_Destino)
                             VALUES (1,'C6','ENQUEUE',21);");
            }

            var repo = NewRepo(dbPath);
            var tx = new ReconcileTransform(repo, NullLogger<ReconcileTransform>.Instance);
            var ctx = new IntegrationContext { LoteID = 1, InterfaceID = 1, TenantPaso = "3710" };

            var r = await tx.ExecuteAsync(ctx, endpointIdDestino: null, CancellationToken.None);

            Assert.True(r.Exitoso, r.DetalleError);
            Assert.Equal(4, r.RegistrosEntrada);
            Assert.Equal(3, r.RegistrosSalida);     // P1, P2, P4 (P3 tiene clave nula → C5)
            Assert.Equal(3, r.RegistrosNuevos);     // C6 encolado cuenta como novedad

            var payloads = LeerPayloads(dbPath);
            Assert.Equal(3, payloads.Count);
            Assert.All(payloads, p => Assert.Equal(21, p.Destino));
            var fileNumbers = payloads.Select(p =>
                JsonDocument.Parse(p.Json).RootElement.GetProperty("fileNumber").GetString()!).ToHashSet();
            Assert.Equal(new[] { "P1", "P2", "P4" }.ToHashSet(), fileNumbers);

            // El embudo cierra: lo único que no salió es la clave nula, que va a cuarentena.
            Assert.Contains("[C5:1, C6:3]", r.ResumenPaso);
            Assert.Contains("cuarentena 1", r.ResumenPaso);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task ReconcileTransform_DerechaVacia_ConAccionC6Cuarentena_NoEncolaPeroNoFalla()
    {
        // C6 también puede configurarse para estacionar los candidatos: el paso queda EXITO
        // (no es un error del motor, es una decisión) y el desglose lo muestra en el Monitor.
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            Seed(dbPath);
            using (var conn = Open(dbPath))
            {
                Exec(conn, "DELETE FROM Staging_GenericData WHERE EndpointID=16;");
                Exec(conn, @"INSERT INTO Config_ReconciliacionAcciones
                                 (ReconciliacionID, Codigo, Accion) VALUES (1,'C6','CUARENTENA');");
            }

            var repo = NewRepo(dbPath);
            var tx = new ReconcileTransform(repo, NullLogger<ReconcileTransform>.Instance);
            var ctx = new IntegrationContext { LoteID = 1, InterfaceID = 1, TenantPaso = "3710" };

            var r = await tx.ExecuteAsync(ctx, endpointIdDestino: null, CancellationToken.None);

            Assert.True(r.Exitoso, r.DetalleError);
            Assert.Equal(4, r.RegistrosEntrada);
            Assert.Equal(0, r.RegistrosSalida);
            Assert.Equal(0, r.RegistrosNuevos);
            Assert.Empty(LeerPayloads(dbPath));
            Assert.Contains("cuarentena 4", r.ResumenPaso);   // 3 C6 + 1 C5
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    // ─────── Varias reconciliaciones en UNA sola interface (Empleado + Domicilio) ───────
    //
    // La mejora permite que Config_InterfaceSteps.ReconciliacionID apunte a la reconciliación
    // de cada paso. Cada reconciliación acota su IZQUIERDA (EndpointsIzquierda) y su payload
    // (Config_TransformMappings etiquetados), así que Empleado y Domicilio no se contaminan.

    [Fact]
    public async Task Reconcile_MultiEmpleado_SoloEntidadEmpleado_AAlta21()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            SeedMulti(dbPath);
            var repo = NewRepo(dbPath);
            var tx = new ReconcileTransform(repo, NullLogger<ReconcileTransform>.Instance);
            // ctx.ReconciliacionID=1 → 'Empleado' (izq ep8/10, der ep16, alta ep21).
            var ctx = new IntegrationContext { LoteID = 1, InterfaceID = 1, TenantPaso = "3710", ReconciliacionID = 1 };

            var r = await tx.ExecuteAsync(ctx, endpointIdDestino: null, CancellationToken.None);

            Assert.True(r.Exitoso, r.DetalleError);
            Assert.Equal(2, r.RegistrosEntrada);   // E1, E2 (solo ep8/10; ignora el domicilio ep11)
            Assert.Equal(1, r.RegistrosSalida);    // E2 ausente en Visma → C1
            Assert.Equal(1, r.RegistrosNuevos);

            var p = Assert.Single(LeerPayloads(dbPath));
            Assert.Equal(21, p.Destino);           // y va a ALTA EMPLEADO, no a domicilio
            using var doc = JsonDocument.Parse(p.Json);
            Assert.Equal("E2", doc.RootElement.GetProperty("fileNumber").GetString());
            Assert.True(doc.RootElement.TryGetProperty("documents", out _));  // cuerpo de empleado
            // El token de reconciliación queda fijado en el resumen del paso: el Monitor lo
            // usa para acotar el ledger a este paso y no repetir todas las entidades del lote.
            Assert.Contains("rec=1", r.ResumenPaso);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Reconcile_MultiDomicilio_SoloEntidadDomicilio_AAlta22()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            SeedMulti(dbPath);
            var repo = NewRepo(dbPath);
            var tx = new ReconcileTransform(repo, NullLogger<ReconcileTransform>.Instance);
            // ctx.ReconciliacionID=2 → 'Domicilio' (izq ep11, der ep17, alta ep22).
            var ctx = new IntegrationContext { LoteID = 1, InterfaceID = 1, TenantPaso = "3710", ReconciliacionID = 2 };

            var r = await tx.ExecuteAsync(ctx, endpointIdDestino: null, CancellationToken.None);

            Assert.True(r.Exitoso, r.DetalleError);
            Assert.Equal(2, r.RegistrosEntrada);   // E1, E2 (solo ep11; ignora el empleado ep8/10)
            Assert.Equal(1, r.RegistrosSalida);    // domicilio de E2 ausente → C1
            Assert.Equal(1, r.RegistrosNuevos);

            var p = Assert.Single(LeerPayloads(dbPath));
            Assert.Equal(22, p.Destino);           // y va a ALTA DOMICILIO
            using var doc = JsonDocument.Parse(p.Json);
            Assert.Equal("E2", doc.RootElement.GetProperty("fileNumber").GetString());
            Assert.Equal("Calle B", doc.RootElement.GetProperty("street").GetString());
            // Aislamiento del payload: el cuerpo de domicilio NO trae el bloque documents del empleado.
            Assert.False(doc.RootElement.TryGetProperty("documents", out _));
            // Token de reconciliación del paso de Domicilio (distinto del de Empleado).
            Assert.Contains("rec=2", r.ResumenPaso);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Reconcile_ScopeMappings_IncluyeCompartidosYRespetaEtiqueta()
    {
        // Regresión del scoping de Config_TransformMappings por reconciliación: con un id se
        // obtienen los mapeos etiquetados a ESA reconciliación (más los compartidos NULL); un
        // mapeo etiquetado a otra reconciliación queda excluido.
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            SeedMulti(dbPath);
            var repo = NewRepo(dbPath);

            var rec1 = await repo.GetTransformMappingsAsync(1, 1);
            var rec2 = await repo.GetTransformMappingsAsync(1, 2);

            Assert.Contains(rec1, m => m.CampoDestino == "number");      // documents[] del empleado
            Assert.DoesNotContain(rec1, m => m.CampoDestino == "street"); // street es del domicilio
            Assert.Contains(rec2, m => m.CampoDestino == "street");
            Assert.DoesNotContain(rec2, m => m.CampoDestino == "number");
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Reconcile_FallbackActiva_SinReconciliacionIDEnPaso_SigueIgual()
    {
        // Retrocompatibilidad: ctx sin ReconciliacionID usa GetReconciliacionActivaAsync y, con
        // los mapeos sin etiquetar (ReconciliacionID NULL), el scoping los devuelve todos → la
        // interface de una sola reconciliación (semilla clásica) funciona como antes de la mejora.
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            Seed(dbPath);
            var repo = NewRepo(dbPath);
            var tx = new ReconcileTransform(repo, NullLogger<ReconcileTransform>.Instance);
            var ctx = new IntegrationContext { LoteID = 1, InterfaceID = 1, TenantPaso = "3710" }; // ReconciliacionID null

            var r = await tx.ExecuteAsync(ctx, endpointIdDestino: null, CancellationToken.None);

            Assert.True(r.Exitoso, r.DetalleError);
            var p = Assert.Single(LeerPayloads(dbPath));
            Assert.Equal(21, p.Destino);
            using var doc = JsonDocument.Parse(p.Json);
            Assert.Equal("P2", doc.RootElement.GetProperty("fileNumber").GetString());
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    // ─────── Ledger por entidad: una fila con el código, acción y motivo ───────
    //
    // El Monitor solo veía los contadores agregados del paso ([C1:1, C2:1, ...]). El ledger
    // agrega una fila por entidad procesada para que el usuario vea cuál fue alta, cuál
    // sin-cambio, cuál descartada, y por qué. El Motor clasifica C1..C7 + FILTRO (descartadas)
    // + C4 (derecha huérfana), y persiste el resultado con su motivo legible.

    [Fact]
    public async Task ReconcileTransform_EscribeDetallePorEntidad()
    {
        // Seed: P1→C2 (SKIP), P2→C1 (ENQUEUE 21), P3→C5 (CUARENTENA), P4→C7 (CUARENTENA).
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            Seed(dbPath);
            var repo = NewRepo(dbPath);
            var tx = new ReconcileTransform(repo, NullLogger<ReconcileTransform>.Instance);
            var ctx = new IntegrationContext { LoteID = 1, InterfaceID = 1, TenantPaso = "3710" };

            var r = await tx.ExecuteAsync(ctx, endpointIdDestino: null, CancellationToken.None);
            Assert.True(r.Exitoso, r.DetalleError);

            // ctx.ReconciliacionID null → cae a la reconciliación activa única (Seed: Id=1);
            // el token refleja la que EFECTIVAMENTE corrió, no la declarada en el paso.
            Assert.Contains("rec=1", r.ResumenPaso);

            var ledger = await repo.GetReconciliacionDetalleAsync(1);

            // Una fila por entidad izquierda; C4 no aplica en Seed (derecha no tiene huérfanas).
            Assert.Equal(4, ledger.Count);

            // P1 → nacionalId '11-2223334-4' → normalized '1122233344' → C2 SKIP (sin campos comp).
            var p1 = Assert.Single(ledger, d => d.Codigo == "C2");
            Assert.Equal("1122233344", p1.ClaveNormalizada);
            Assert.Equal("11-2223334-4", p1.ClaveNegocio);
            Assert.Equal("SKIP", p1.Accion);
            Assert.Contains("sin campos comparados", p1.Motivo);

            // P2 → '55-6666667-7' → '5566666677' (dígitos crudos) → C1 ENQUEUE destino 21
            // (no existe en Visma).
            var p2 = Assert.Single(ledger, d => d.Codigo == "C1");
            Assert.Equal("5566666677", p2.ClaveNormalizada);
            Assert.Equal("55-6666667-7", p2.ClaveNegocio);
            Assert.Equal("ENQUEUE", p2.Accion);
            Assert.Equal(21, p2.EndpointID_Destino);
            Assert.Equal("no existe en el destino", p2.Motivo);

            // P3 → clave '' → normalizada '' → C5 (clasificación) con CUARENTENA (acción).
            var p3 = Assert.Single(ledger, d => d.Codigo == "C5");
            Assert.Equal("CUARENTENA", p3.Accion);
            Assert.Equal("clave nula tras normalizar", p3.Motivo);

            // P4 → '8899900011' → dos filas derechas coinciden → C7 ambiguo → CUARENTENA.
            var p4 = Assert.Single(ledger, d => d.Codigo == "C7");
            Assert.Equal("8899900011", p4.ClaveNormalizada);
            Assert.Equal("CUARENTENA", p4.Accion);
            Assert.Equal("coincide con varias filas del destino (ambiguo)", p4.Motivo);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task ReconcileTransform_Detalle_RegistraC4()
    {
        // Añadimos un document en Visma que no matchea ninguna izquierda → debe aparecer
        // como fila C4 en el ledger (existe en destino, no reportado por el origen).
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            Seed(dbPath);
            using (var conn = Open(dbPath))
                Visma(conn, "9999999999");

            var repo = NewRepo(dbPath);
            var tx = new ReconcileTransform(repo, NullLogger<ReconcileTransform>.Instance);
            var ctx = new IntegrationContext { LoteID = 1, InterfaceID = 1, TenantPaso = "3710" };
            var r = await tx.ExecuteAsync(ctx, endpointIdDestino: null, CancellationToken.None);
            Assert.True(r.Exitoso, r.DetalleError);

            var ledger = await repo.GetReconciliacionDetalleAsync(1);
            var c4 = Assert.Single(ledger, d => d.Codigo == "C4");
            Assert.Equal("9999999999", c4.ClaveNormalizada);
            Assert.Equal("9999999999", c4.ClaveNegocio);
            Assert.Equal("NO-TOCAR", c4.Accion);
            Assert.Equal("existe en el destino, no reportado por el origen", c4.Motivo);
            // El contador agregado sigue informando C4=1 (no se reemplaza, se complementa).
            Assert.Contains("C4(no-tocar) 1", r.ResumenPaso);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task ReconcileTransform_Detalle_RegistraFiltro()
    {
        // Filtro del paso que descarta todo: las cuatro quedan como FILTRO/DESCARTADO y no se
        // encola ninguna. El ledger tiene que contar también a las descartadas para que
        // Entrada = Salida + Descartados + no-entregados cierre la cuenta a nivel de entidad.
        //
        // Nota: al descartarse toda la izquierda, 'clavesIzquierda' queda vacío y las dos
        // claves derechas (1122233344 y 8899900011 del Seed) se reportan además como C4, así
        // que el total del ledger es 4 FILTRO + 2 C4 = 6. Se filtra por Codigo para aislar
        // la aserción del filtro.
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            Seed(dbPath);
            var repo = NewRepo(dbPath);
            var tx = new ReconcileTransform(repo, NullLogger<ReconcileTransform>.Instance);
            var ctx = new IntegrationContext
            {
                LoteID = 1, InterfaceID = 1, TenantPaso = "3710",
                FiltroPaso = "personIdExternal=NOEXISTE",
            };

            var r = await tx.ExecuteAsync(ctx, endpointIdDestino: null, CancellationToken.None);
            Assert.True(r.Exitoso, r.DetalleError);
            Assert.Equal(0, r.RegistrosSalida);
            Assert.Equal(4, r.RegistrosDescartados);

            var ledger = await repo.GetReconciliacionDetalleAsync(1);
            var filtradas = ledger.Where(d => d.Codigo == "FILTRO").ToList();
            Assert.Equal(4, filtradas.Count);
            Assert.All(filtradas, d =>
            {
                Assert.Equal("DESCARTADO", d.Accion);
                Assert.Equal("no cumple el filtro del paso", d.Motivo);
            });
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task ReconcileTransform_Detalle_C3_MotivoListaCampoDiferente()
    {
        // Con un Config_ReconciliacionCampos activo (dateOfBirth vs birthDate) y una Visma
        // con valor distinto para P1, P1 pasa de C2 a C3 y el motivo debe nombrar el campo
        // que disparó la diferencia.
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            Seed(dbPath);
            using (var conn = Open(dbPath))
            {
                Exec(conn, "INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, NombreCampoDestino) VALUES (16,'$.birthDate','Value002','birthDate');");
                Exec(conn, "INSERT INTO Config_ReconciliacionCampos (ReconciliacionID, CampoIzquierda, CampoDerecha) VALUES (1,'dateOfBirth','birthDate');");
                // La Visma que matchea a P1 (1122233344) recibe un birthDate distinto al
                // dateOfBirth del lado SAP (05/12/1956) → C3 sobre la clave '1122233344'.
                Exec(conn, "UPDATE Staging_GenericData SET Value002='1900-01-01' WHERE EndpointID=16 AND Value001='1122233344';");
                // P1 ya no es C2 (SKIP), así que hay que habilitar C3→UPDATE a un destino nuevo.
                Exec(conn, "INSERT INTO Config_ReconciliacionAcciones (ReconciliacionID, Codigo, Accion, EndpointID_Destino) VALUES (1,'C3','ENQUEUE',21);");
            }

            var repo = NewRepo(dbPath);
            var tx = new ReconcileTransform(repo, NullLogger<ReconcileTransform>.Instance);
            var ctx = new IntegrationContext { LoteID = 1, InterfaceID = 1, TenantPaso = "3710" };
            await tx.ExecuteAsync(ctx, endpointIdDestino: null, CancellationToken.None);

            var ledger = await repo.GetReconciliacionDetalleAsync(1);
            var c3 = Assert.Single(ledger, d => d.Codigo == "C3");
            Assert.Equal("1122233344", c3.ClaveNormalizada);
            Assert.Equal("11-2223334-4", c3.ClaveNegocio);  // raw de la fila preferida (isPrimary=true)
            Assert.Equal("ENQUEUE", c3.Accion);
            Assert.Equal(21, c3.EndpointID_Destino);
            Assert.Contains("difiere en:", c3.Motivo);
            Assert.Contains("dateOfBirth", c3.Motivo);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    // ───── Familiares: Visma relatives GET no expone DNI, se correlaciona por firstName ─────
    //
    // Escenario UAT real (empleado 103310 MAX POWERS, idEmployee Visma 2196). El shape del
    // GET /api/employees/{id}/relatives no trae el documento de los hijos, así que la
    // reconciliación cambia CampoClave a firstName ↔ physicalPerson.name (normalización
    // upper). Kevin y Denise están en ambos lados con el mismo lastName → C2 SKIP. Si Visma
    // trajera un tercero no reportado por SSFF, aparece como C4 en el ledger.

    [Fact]
    public async Task Familiares_DerechaVismaRelatives_Clasifica_C2()
    {
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            SeedFamiliares(dbPath);
            var repo = NewRepo(dbPath);
            var tx = new ReconcileTransform(repo, NullLogger<ReconcileTransform>.Instance);
            var ctx = new IntegrationContext
            {
                LoteID = 1, InterfaceID = 1, TenantPaso = "3710", ReconciliacionID = 2,
            };

            var r = await tx.ExecuteAsync(ctx, endpointIdDestino: null, CancellationToken.None);
            Assert.True(r.Exitoso, r.DetalleError);
            Assert.Equal(2, r.RegistrosEntrada);      // Kevin + Denise (solo izquierda)
            Assert.Equal(0, r.RegistrosSalida);       // C2 no encola
            Assert.Empty(LeerPayloads(dbPath));

            var ledger = await repo.GetReconciliacionDetalleAsync(1);
            Assert.Equal(3, ledger.Count);             // 2×C2 + 1×C4

            var kevin = Assert.Single(ledger, d => d.Codigo == "C2" && d.ClaveNormalizada == "KEVIN");
            Assert.Equal("Kevin", kevin.ClaveNegocio);
            Assert.Equal("SKIP", kevin.Accion);
            Assert.Contains("coincide en 1 campo(s) comparado(s)", kevin.Motivo);

            var denise = Assert.Single(ledger, d => d.Codigo == "C2" && d.ClaveNormalizada == "DENISE");
            Assert.Equal("Denise", denise.ClaveNegocio);
            Assert.Equal("SKIP", denise.Accion);

            var c4 = Assert.Single(ledger, d => d.Codigo == "C4");
            Assert.Equal("OTRO", c4.ClaveNormalizada);
            Assert.Equal("Otro", c4.ClaveNegocio);
            Assert.Equal("NO-TOCAR", c4.Accion);
            Assert.Contains("C4(no-tocar) 1", r.ResumenPaso);
            Assert.Contains("[C2:2]", r.ResumenPaso);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Familiares_DerechaConLastNameDistinto_Clasifica_C3_Omitida()
    {
        // Regresión del path C3 con la nueva clave por nombre: cambiar el lastName en la foto
        // Visma de Denise (izq 'Power' / der 'Powers') dispara C3 sobre esa entidad, Kevin
        // sigue C2. Como la matriz deja C3 EsActivo=0 y sin destino, el ledger la registra
        // con Accion=OMITIDA y no se encola payload (el pipeline live queda protegido hasta
        // tener el endpoint PUT de relatives confirmado).
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            SeedFamiliares(dbPath);
            using (var conn = Open(dbPath))
                Exec(conn, "UPDATE Staging_GenericData SET Value002='Powers' WHERE EndpointID=31 AND Value001='Denise';");

            var repo = NewRepo(dbPath);
            var tx = new ReconcileTransform(repo, NullLogger<ReconcileTransform>.Instance);
            var ctx = new IntegrationContext
            {
                LoteID = 1, InterfaceID = 1, TenantPaso = "3710", ReconciliacionID = 2,
            };

            var r = await tx.ExecuteAsync(ctx, endpointIdDestino: null, CancellationToken.None);
            Assert.True(r.Exitoso, r.DetalleError);
            Assert.Equal(0, r.RegistrosSalida);
            Assert.Equal(0, r.RegistrosModificados);

            var ledger = await repo.GetReconciliacionDetalleAsync(1);
            var c3 = Assert.Single(ledger, d => d.Codigo == "C3");
            Assert.Equal("DENISE", c3.ClaveNormalizada);
            Assert.Equal("Denise", c3.ClaveNegocio);
            Assert.Equal("OMITIDA", c3.Accion);
            Assert.Contains("sin acción configurada para C3", c3.Motivo);

            var c2 = Assert.Single(ledger, d => d.Codigo == "C2");
            Assert.Equal("KEVIN", c2.ClaveNormalizada);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    // ───────────── Clave compuesta (CampoClave_Izquierda con ';') ─────────────

    [Fact]
    public async Task ClaveCompuesta_HomonimosConApellidoDistinto_ClasificaCorrecta()
    {
        // Kevin/Power y Kevin/Sanchez comparten firstName → con la clave simple anterior
        // consolidarían una sola entidad (o la derecha ambigua dispararía C7). Con la
        // compuesta 'firstName;lastName' son dos EntityKeys distintos: 'KEVIN||POWER'
        // matchea → C2 SKIP; 'KEVIN||SANCHEZ' no matchea → C1 ENQUEUE ep33.
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            SeedFamiliaresCompuesta(dbPath);
            using (var conn = Open(dbPath))
            {
                Exec(conn, "INSERT INTO Staging_GenericData (EndpointID,LoteID,TenantId,Value001,Value002) VALUES (30,1,'3710','Kevin','Power');");
                Exec(conn, "INSERT INTO Staging_GenericData (EndpointID,LoteID,TenantId,Value001,Value002) VALUES (30,1,'3710','Kevin','Sanchez');");
                Exec(conn, "INSERT INTO Staging_GenericData (EndpointID,LoteID,TenantId,Value001,Value002) VALUES (31,1,'3710','Kevin','Power');");
            }

            var repo = NewRepo(dbPath);
            var tx = new ReconcileTransform(repo, NullLogger<ReconcileTransform>.Instance);
            var ctx = new IntegrationContext
            {
                LoteID = 1, InterfaceID = 1, TenantPaso = "3710", ReconciliacionID = 2,
            };
            var r = await tx.ExecuteAsync(ctx, endpointIdDestino: null, CancellationToken.None);
            Assert.True(r.Exitoso, r.DetalleError);
            Assert.Equal(2, r.RegistrosEntrada);
            Assert.Equal(1, r.RegistrosSalida);

            var ledger = await repo.GetReconciliacionDetalleAsync(1);

            var c2 = Assert.Single(ledger, d => d.Codigo == "C2");
            Assert.Equal("KEVIN||POWER", c2.ClaveNormalizada);
            Assert.Equal("Kevin / Power", c2.ClaveNegocio);
            Assert.Equal("SKIP", c2.Accion);

            var c1 = Assert.Single(ledger, d => d.Codigo == "C1");
            Assert.Equal("KEVIN||SANCHEZ", c1.ClaveNormalizada);
            Assert.Equal("Kevin / Sanchez", c1.ClaveNegocio);
            Assert.Equal("ENQUEUE", c1.Accion);

            var p = Assert.Single(LeerPayloads(dbPath));
            Assert.Equal(33, p.Destino);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task ClaveCompuesta_NormalizacionAplicadaPorParte()
    {
        // La normalización 'upper' se aplica sobre cada parte individual ANTES de unir
        // con '||'. Izquierda 'kevin'+'power' vs derecha 'KEVIN'+'POWER' → ambos resuelven
        // al mismo EntityKey 'KEVIN||POWER' → C2 SKIP.
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            SeedFamiliaresCompuesta(dbPath);
            using (var conn = Open(dbPath))
            {
                Exec(conn, "INSERT INTO Staging_GenericData (EndpointID,LoteID,TenantId,Value001,Value002) VALUES (30,1,'3710','kevin','power');");
                Exec(conn, "INSERT INTO Staging_GenericData (EndpointID,LoteID,TenantId,Value001,Value002) VALUES (31,1,'3710','KEVIN','POWER');");
            }

            var repo = NewRepo(dbPath);
            var tx = new ReconcileTransform(repo, NullLogger<ReconcileTransform>.Instance);
            var ctx = new IntegrationContext
            {
                LoteID = 1, InterfaceID = 1, TenantPaso = "3710", ReconciliacionID = 2,
            };
            var r = await tx.ExecuteAsync(ctx, endpointIdDestino: null, CancellationToken.None);
            Assert.True(r.Exitoso, r.DetalleError);
            Assert.Equal(0, r.RegistrosSalida);

            var ledger = await repo.GetReconciliacionDetalleAsync(1);
            var c2 = Assert.Single(ledger, d => d.Codigo == "C2");
            Assert.Equal("KEVIN||POWER", c2.ClaveNormalizada);
            // El ledger conserva el valor crudo de la izquierda (sin normalizar), mostrando
            // que el match se dio a pesar de la diferencia de casing.
            Assert.Equal("kevin / power", c2.ClaveNegocio);
            Assert.Empty(LeerPayloads(dbPath));
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task ClaveCompuesta_CampoClaveSimple_BackwardCompat()
    {
        // Regresión: sin ';' en CampoClave_Izquierda → Split da una lista de un elemento,
        // ClaveCompuestaDe normaliza esa única parte y devuelve el mismo string que antes
        // (sin '||' en ClaveNormalizada ni ' / ' en ClaveNegocio). Comportamiento idéntico
        // a SeedFamiliares (clave simple 'firstName').
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            SeedFamiliares(dbPath);
            var repo = NewRepo(dbPath);
            var tx = new ReconcileTransform(repo, NullLogger<ReconcileTransform>.Instance);
            var ctx = new IntegrationContext
            {
                LoteID = 1, InterfaceID = 1, TenantPaso = "3710", ReconciliacionID = 2,
            };
            var r = await tx.ExecuteAsync(ctx, endpointIdDestino: null, CancellationToken.None);
            Assert.True(r.Exitoso, r.DetalleError);

            var ledger = await repo.GetReconciliacionDetalleAsync(1);
            var kevin = Assert.Single(ledger, d => d.Codigo == "C2" && d.ClaveNormalizada == "KEVIN");
            Assert.Equal("Kevin", kevin.ClaveNegocio);
            Assert.DoesNotContain("||", kevin.ClaveNormalizada!);
            Assert.DoesNotContain(" / ", kevin.ClaveNegocio!);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task ClaveCompuesta_RawClaveParaLedger()
    {
        // El ledger debe mostrar la clave cruda con ' / ' entre partes (no '||', que es
        // el separador interno de la clave normalizada). Es el string que el usuario ve
        // en https://localhost:53020/logs/<lote> en la sección 'RECONCILIACIÓN · ENTIDAD
        // POR ENTIDAD'.
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            SeedFamiliaresCompuesta(dbPath);
            using (var conn = Open(dbPath))
            {
                Exec(conn, "INSERT INTO Staging_GenericData (EndpointID,LoteID,TenantId,Value001,Value002) VALUES (30,1,'3710','Kevin','Power');");
                Exec(conn, "INSERT INTO Staging_GenericData (EndpointID,LoteID,TenantId,Value001,Value002) VALUES (31,1,'3710','Kevin','Power');");
            }

            var repo = NewRepo(dbPath);
            var tx = new ReconcileTransform(repo, NullLogger<ReconcileTransform>.Instance);
            var ctx = new IntegrationContext
            {
                LoteID = 1, InterfaceID = 1, TenantPaso = "3710", ReconciliacionID = 2,
            };
            await tx.ExecuteAsync(ctx, endpointIdDestino: null, CancellationToken.None);

            var ledger = await repo.GetReconciliacionDetalleAsync(1);
            var c2 = Assert.Single(ledger, d => d.Codigo == "C2");
            Assert.Equal("Kevin / Power", c2.ClaveNegocio);
            Assert.Equal("KEVIN||POWER", c2.ClaveNormalizada);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    // ──────── Cuerpo por destino (B1) + enriquecido desde la derecha (B2) ────────

    [Fact]
    public async Task ReconcileTransform_CuerpoPorDestino_Y_EnriqueceDesdeDerecha()
    {
        // Alta (ep21) y modificación (ep22) del MISMO dominio piden claves distintas en Visma
        // (documents[].number/idType vs documents[].documentIdentifier/id): las mappings se
        // filtran por EndpointID_Destino. El 'id' del documento solo existe en el snapshot
        // (ep16), así que una mapping que lee de la derecha lo toma ahí: C3 lo obtiene y C1
        // (sin match en el destino) queda en null.
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            SeedCuerposPorDestino(dbPath);
            var repo = NewRepo(dbPath);
            var tx = new ReconcileTransform(repo, NullLogger<ReconcileTransform>.Instance);
            var ctx = new IntegrationContext
            {
                LoteID = 1, InterfaceID = 1, TenantPaso = "3710",
                Parametros = new Dictionary<string, string> { ["empleado"] = "103310" },
            };

            var result = await tx.ExecuteAsync(ctx, endpointIdDestino: null, CancellationToken.None);
            Assert.True(result.Exitoso, result.DetalleError);

            var payloads = LeerPayloads(dbPath);
            Assert.Equal(2, payloads.Count);

            // C1 → alta: cuerpo basic-employees, sin id de destino y sin variables de ruta.
            var alta = payloads.Single(p => p.Destino == 21);
            Assert.Null(alta.PathVariables);
            using (var doc = JsonDocument.Parse(alta.Json))
            {
                var d = doc.RootElement.GetProperty("documents")[0];
                Assert.Equal("55-6666667-7", d.GetProperty("number").GetString());
                Assert.Equal(5, d.GetProperty("idType").GetInt32());
                Assert.False(d.TryGetProperty("documentIdentifier", out _));
                Assert.Equal(JsonValueKind.Null, d.GetProperty("id").ValueKind);
            }

            // C3 → update: cuerpo employee-mediator/entity-documents con el id interno del destino.
            var upd = payloads.Single(p => p.Destino == 22);
            using (var doc = JsonDocument.Parse(upd.Json))
            {
                var d = doc.RootElement.GetProperty("documents")[0];
                Assert.Equal("20-1111111-1", d.GetProperty("documentIdentifier").GetString());
                Assert.Equal(1944, d.GetProperty("id").GetInt32());   // viene del snapshot derecho
                Assert.False(d.TryGetProperty("number", out _));
                Assert.False(d.TryGetProperty("idType", out _));
            }
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task ReconcileTransform_DerivaIdPersonEIdEmployee_Separados_Y_ConVariablesDeRuta()
    {
        // SSFF no conoce ningún id interno de Visma y el contrato de entity-documents usa dos
        // DISTINTOS (idEntity=persona, idEmployee=empleado). Cada token se deriva del snapshot
        // filtrando por fileNumber = legajo de corrida, y los usados se publican como variables
        // de ruta para los destinos que llevan el id en el path.
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            SeedCuerposPorDestino(dbPath);
            var repo = NewRepo(dbPath);
            var tx = new ReconcileTransform(repo, NullLogger<ReconcileTransform>.Instance);
            var ctx = new IntegrationContext
            {
                LoteID = 1, InterfaceID = 1, TenantPaso = "3710",
                Parametros = new Dictionary<string, string> { ["empleado"] = "103310" },
            };

            var result = await tx.ExecuteAsync(ctx, null, CancellationToken.None);
            Assert.True(result.Exitoso, result.DetalleError);

            var upd = Assert.Single(LeerPayloads(dbPath), p => p.Destino == 22);
            using var doc = JsonDocument.Parse(upd.Json);
            var r = doc.RootElement;
            Assert.Equal(2196, r.GetProperty("idEntity").GetInt32());    // {{idPerson}}
            Assert.Equal(2197, r.GetProperty("idEmployee").GetInt32());  // {{idEmployee}}
            Assert.DoesNotContain("{{", upd.Json);   // ningún token quedó sin resolver

            // Sólo se publican los tokens efectivamente usados en este body.
            using var vars = JsonDocument.Parse(upd.PathVariables!);
            Assert.Equal("2196", vars.RootElement.GetProperty("idPerson").GetString());
            Assert.Equal("2197", vars.RootElement.GetProperty("idEmployee").GetString());
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    [Fact]
    public async Task ReconcileTransform_LegajoAmbiguo_BloqueaEntidad_SinEntregarContraIdDuplicado()
    {
        // Dos filas del snapshot con el mismo fileNumber → la derivación daría '2196,2197'.
        // Se exige exactamente un id: mejor fallar alto que entregar contra el empleado equivocado.
        var dbPath = TestDb.NewTempDbPath();
        try
        {
            SeedCuerposPorDestino(dbPath);
            using (var conn = Open(dbPath))
                Exec(conn, "INSERT INTO Staging_GenericData (EndpointID,LoteID,TenantId,Value001,Value002,Value003,Value004,Value005,Value006) " +
                           "VALUES (16,1,'3710','9999',NULL,NULL,'103310',2198,2198);");

            var repo = NewRepo(dbPath);
            var tx = new ReconcileTransform(repo, NullLogger<ReconcileTransform>.Instance);
            var ctx = new IntegrationContext
            {
                LoteID = 1, InterfaceID = 1, TenantPaso = "3710",
                Parametros = new Dictionary<string, string> { ["empleado"] = "103310" },
            };

            var result = await tx.ExecuteAsync(ctx, null, CancellationToken.None);

            Assert.True(result.Exitoso, result.DetalleError);
            Assert.Equal(1, result.BloqueosValidacion);
            Assert.Contains("snapshot ambiguo", result.DetalleError);
            // Nada encolado contra el destino que usa los ids (el de alta no los referencia).
            Assert.DoesNotContain(LeerPayloads(dbPath), p => p.Destino == 22);
        }
        finally { TestDb.CleanupDb(dbPath); }
    }

    // ───────────────────────────────── helpers ─────────────────────────────────

    private static SqliteRepository NewRepo(string dbPath) =>
        new(new SqliteConnectionStringBuilder
        {
            DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString());

    private static SqliteConnection Open(string dbPath)
    {
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = dbPath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false,
        }.ToString());
        conn.Open();
        return conn;
    }

    private sealed record Payload(int Destino, string Json, string? PathVariables);

    private static List<Payload> LeerPayloads(string dbPath)
    {
        using var conn = Open(dbPath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT EndpointID_Destino, PayloadJSON, PathVariables FROM Outbound_PayloadQueue ORDER BY OutboundID;";
        using var rdr = cmd.ExecuteReader();
        var list = new List<Payload>();
        while (rdr.Read())
            list.Add(new Payload(rdr.GetInt32(0), rdr.GetString(1), rdr.IsDBNull(2) ? null : rdr.GetString(2)));
        return list;
    }

    private sealed record PasoLog(string? Contexto, string Estado, int? Nuevos, int? Modificados,
                                 int? SinCambios, int? Entrada);

    private static PasoLog LeerStep(string dbPath, long stepID)
    {
        using var conn = Open(dbPath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            @"SELECT ContextoPayload, EstadoPaso, RegistrosNuevos, RegistrosModificados,
                     RegistrosSinCambios, RegistrosEntrada
              FROM Log_ExecutionSteps WHERE StepID=$id;";
        cmd.Parameters.AddWithValue("$id", stepID);
        using var rdr = cmd.ExecuteReader();
        Assert.True(rdr.Read(), $"no existe el step {stepID}");
        return new PasoLog(
            rdr.IsDBNull(0) ? null : rdr.GetString(0),
            rdr.GetString(1),
            rdr.IsDBNull(2) ? null : rdr.GetInt32(2),
            rdr.IsDBNull(3) ? null : rdr.GetInt32(3),
            rdr.IsDBNull(4) ? null : rdr.GetInt32(4),
            rdr.IsDBNull(5) ? null : rdr.GetInt32(5));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Obligatorios_BloqueanSoloEntidadInvalida_ConservandoClasificacion(bool simulacion, bool derechaVacia)
    {
        var path = TestDb.NewTempDbPath();
        try
        {
            Seed(path);
            using (var conn = Open(path))
            {
                Exec(conn, "DELETE FROM Staging_GenericData WHERE EndpointID<>16 AND Value001 NOT IN ('P2','P3');");
                Exec(conn, "UPDATE Config_Reconciliaciones SET CampoClave_Izquierda='personIdExternal', Normalizacion_Izquierda='trim';");
                Exec(conn, "UPDATE Config_TransformMappings SET EsObligatorio=1, EndpointID_Destino=21 WHERE CampoDestino IN ('number','dateOfBirth','active');");
                Exec(conn, "UPDATE Config_TransformMappings SET Transformacion='digits' WHERE CampoDestino='number';");
                if (derechaVacia)
                {
                    Exec(conn, "DELETE FROM Staging_GenericData WHERE EndpointID=16;");
                    Exec(conn, "INSERT INTO Config_ReconciliacionAcciones (ReconciliacionID,Codigo,Accion,EndpointID_Destino) VALUES (1,'C6','ENQUEUE',21);");
                }
            }
            var repo = NewRepo(path);
            var ctx = new IntegrationContext { LoteID=1, InterfaceID=1, TenantPaso="3710",
                Parametros = new Dictionary<string, string> { ["dryRun"] = simulacion ? "true" : "false" } };
            var result = await new ReconcileTransform(repo, NullLogger<ReconcileTransform>.Instance).ExecuteAsync(ctx, null);
            Assert.True(result.Exitoso, result.DetalleError);
            Assert.Equal(1, result.BloqueosValidacion);
            Assert.Equal(1, result.RegistrosSalida);
            Assert.True(ctx.HuboErroresValidacion);
            Assert.NotNull(ctx.MotivoDependencia(1));
            Assert.Single(LeerPayloads(path));
            var bloqueado = Assert.Single(await repo.GetReconciliacionDetalleAsync(1), d => d.Accion == "BLOQUEADA");
            Assert.Equal(derechaVacia ? "C6" : "C1", bloqueado.Codigo);
            Assert.Contains("number: OBLIGATORIO_VACIO", bloqueado.Motivo);
        }
        finally { TestDb.CleanupDb(path); }
    }

    [Theory]
    [InlineData("digits", "C2")]
    [InlineData(null, "C3")]
    public async Task Comparacion_NormalizacionSimetrica_NoConfundeFormatoConCambio(string? token, string codigo)
    {
        var path = TestDb.NewTempDbPath();
        try
        {
            Seed(path);
            using (var conn = Open(path))
                Exec(conn, "INSERT INTO Config_ReconciliacionCampos (ReconciliacionID,CampoIzquierda,CampoDerecha,Normalizacion) VALUES (1,'nationalId','document',$n);", ("$n", (object?)token ?? DBNull.Value));
            var repo = NewRepo(path);
            var ctx = new IntegrationContext { LoteID=1, InterfaceID=1, TenantPaso="3710", FiltroPaso="personIdExternal=P1" };
            var result = await new ReconcileTransform(repo, NullLogger<ReconcileTransform>.Instance).ExecuteAsync(ctx, null);
            Assert.True(result.Exitoso, result.DetalleError);
            Assert.Contains(await repo.GetReconciliacionDetalleAsync(1), d => d.Codigo == codigo);
        }
        finally { TestDb.CleanupDb(path); }
    }

    private static void Seed(string dbPath)
    {
        using var conn = Open(dbPath);
        Exec(conn, Esquema);

        // Interfaces y endpoints (8=PerPersonal SAP, 10=PerNationalId SAP, 16=Visma, 21=alta).
        Exec(conn, "INSERT INTO Config_Interfaces (InterfaceID, NombreInterface) VALUES (1,'IFACE');");
        foreach (var (id, nombre) in new[] { (8, "PerPersonal"), (10, "PerNationalId"), (16, "VismaConsulta"), (21, "Alta") })
            Exec(conn, "INSERT INTO Config_Endpoints (EndpointID, SistemaOrigen, NombreEndpoint) VALUES ($i,'S',$n);",
                ("$i", id), ("$n", nombre));

        // Field mappings por endpoint.
        Exec(conn, "INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, NombreCampoDestino) VALUES (10,'$.personIdExternal','Value001','personIdExternal');");
        Exec(conn, "INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, NombreCampoDestino) VALUES (10,'$.nationalId','Value002','nationalId');");
        Exec(conn, "INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, NombreCampoDestino) VALUES (10,'$.isPrimary','Value003','isPrimary');");
        Exec(conn, "INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, NombreCampoDestino) VALUES (8,'$.personIdExternal','Value001','personIdExternal');");
        Exec(conn, "INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, NombreCampoDestino) VALUES (8,'$.dateOfBirth','Value002','dateOfBirth');");
        Exec(conn, "INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, NombreCampoDestino) VALUES (16,'$.document','Value001','document');");

        // Transform mappings (entidad IZQUIERDA = body del alta).
        Exec(conn, "INSERT INTO Config_TransformMappings (InterfaceID, CampoDestino, EndpointIDOrigen, NombreCampoOrigen, EsClaveConsolidacion, Orden) VALUES (1,'fileNumber',10,'personIdExternal',1,1);");
        Exec(conn, "INSERT INTO Config_TransformMappings (InterfaceID, CampoDestino, EndpointIDOrigen, NombreCampoOrigen, ValorConstante, Transformacion, Orden) VALUES (1,'active',0,'','true','bool',2);");
        Exec(conn, "INSERT INTO Config_TransformMappings (InterfaceID, CampoDestino, EndpointIDOrigen, NombreCampoOrigen, Transformacion, Orden) VALUES (1,'dateOfBirth',8,'dateOfBirth','sfdate_mdyyyy_iso',3);");
        Exec(conn, "INSERT INTO Config_TransformMappings (InterfaceID, CampoDestino, EndpointIDOrigen, NombreCampoOrigen, RutaDestino, Orden) VALUES (1,'number',10,'nationalId','documents[]',4);");
        Exec(conn, "INSERT INTO Config_TransformMappings (InterfaceID, CampoDestino, EndpointIDOrigen, NombreCampoOrigen, ValorConstante, Transformacion, RutaDestino, Orden) VALUES (1,'idType',0,'','5','int','documents[]',5);");

        // Reconciliación + matriz de acciones.
        Exec(conn, @"INSERT INTO Config_Reconciliaciones
            (InterfaceID, Nombre, EndpointID_Derecha, CampoClave_Izquierda, Normalizacion_Izquierda,
             CampoPreferencia_Izquierda, ValorPreferencia_Izquierda, CampoClave_Derecha, Normalizacion_Derecha)
            VALUES (1,'SAP->Visma',16,'nationalId','digits','isPrimary','true','document','digits');");
        Exec(conn, "INSERT INTO Config_ReconciliacionAcciones (ReconciliacionID, Codigo, Accion, EndpointID_Destino) VALUES (1,'C1','ENQUEUE',21);");
        Exec(conn, "INSERT INTO Config_ReconciliacionAcciones (ReconciliacionID, Codigo, Accion) VALUES (1,'C2','SKIP');");
        Exec(conn, "INSERT INTO Config_ReconciliacionAcciones (ReconciliacionID, Codigo, Accion) VALUES (1,'C5','CUARENTENA');");
        Exec(conn, "INSERT INTO Config_ReconciliacionAcciones (ReconciliacionID, Codigo, Accion) VALUES (1,'C7','CUARENTENA');");
        // Sin Config_ReconciliacionCampos → todo match es C2.

        // Staging (lote 1). ep10: Value001 personIdExternal, Value002 nationalId, Value003 isPrimary.
        Staging(conn, 10, "P1", "77777777", "false");
        Staging(conn, 10, "P1", "11-2223334-4", "true");     // preferida → clave 1122233344
        Staging(conn, 8, "P1", "05/12/1956", null);
        Staging(conn, 10, "P2", "55-6666667-7", "true");     // dígitos 5566666677 → C1
        Staging(conn, 8, "P2", "11/03/2025", null);
        Staging(conn, 10, "P3", "", "true");                 // clave vacía → C5
        Staging(conn, 10, "P4", "8899900011", "true");       // digits 8899900011 → ambiguo (C7)
        // Visma (ep16, tenant 3710): Value001 document.
        Visma(conn, "1122233344");    // match P1 → C2
        Visma(conn, "8899900011");    // match P4 (dos filas con el mismo dígito) → C7
        Visma(conn, "88-9990001-1");  // digits 8899900011 → segunda ocurrencia
    }

    // Semilla con DOS reconciliaciones en la misma interfaz (1): Empleado (izq ep8/10 → der ep16,
    // alta ep21) y Domicilio (izq ep11 → der ep17, alta ep22). Mapeos etiquetados por reconciliación.
    private static void SeedMulti(string dbPath)
    {
        using var conn = Open(dbPath);
        Exec(conn, Esquema);

        Exec(conn, "INSERT INTO Config_Interfaces (InterfaceID, NombreInterface) VALUES (1,'IFACE');");
        foreach (var (id, nombre) in new[] {
            (8, "PerPersonal"), (10, "PerNationalId"), (16, "VismaEmpleados"),
            (11, "PerAddress"), (17, "VismaDomicilios"), (21, "AltaEmpleado"), (22, "AltaDomicilio") })
            Exec(conn, "INSERT INTO Config_Endpoints (EndpointID, SistemaOrigen, NombreEndpoint) VALUES ($i,'S',$n);",
                ("$i", id), ("$n", nombre));

        // Field mappings (resuelven ValueNNN -> NombreCampoDestino al leer el staging).
        Fm(conn, 10, "personIdExternal", "Value001");
        Fm(conn, 10, "nationalId", "Value002");
        Fm(conn, 10, "isPrimary", "Value003");
        Fm(conn, 8, "personIdExternal", "Value001");
        Fm(conn, 8, "dateOfBirth", "Value002");
        Fm(conn, 11, "personIdExternal", "Value001");
        Fm(conn, 11, "street", "Value002");
        Fm(conn, 16, "document", "Value001");
        Fm(conn, 17, "fileNumber", "Value001");

        // Transform mappings ETIQUETADOS por reconciliación (payload distinto por entidad).
        Exec(conn, @"INSERT INTO Config_TransformMappings
            (InterfaceID, ReconciliacionID, CampoDestino, EndpointIDOrigen, NombreCampoOrigen, EsClaveConsolidacion, RutaDestino, Orden)
            VALUES
            (1,1,'fileNumber',10,'personIdExternal',1,NULL,1),
            (1,1,'number',10,'nationalId',0,'documents[]',2),
            (1,2,'fileNumber',11,'personIdExternal',1,NULL,1),
            (1,2,'street',11,'street',0,NULL,2);");

        // Dos reconciliaciones activas en la interfaz 1.
        Exec(conn, @"INSERT INTO Config_Reconciliaciones
            (ReconciliacionID, InterfaceID, Nombre, EndpointID_Derecha, EndpointsIzquierda,
             CampoClave_Izquierda, Normalizacion_Izquierda, CampoClave_Derecha, Normalizacion_Derecha)
            VALUES
            (1,1,'Empleado',16,'8,10','nationalId','digits','document','digits'),
            (2,1,'Domicilio',17,'11','personIdExternal',NULL,'fileNumber',NULL);");
        Exec(conn, @"INSERT INTO Config_ReconciliacionAcciones (ReconciliacionID, Codigo, Accion, EndpointID_Destino)
            VALUES (1,'C1','ENQUEUE',21),(2,'C1','ENQUEUE',22);");

        // Staging (lote 1): empleado E1 (ya en Visma) y E2 (alta). Domicilio E1 (ya en Visma) y E2 (alta).
        Exec(conn, "INSERT INTO Staging_GenericData (EndpointID,LoteID,Value001,Value002,Value003) VALUES (10,1,'E1','20-1111111-1','true');");
        Exec(conn, "INSERT INTO Staging_GenericData (EndpointID,LoteID,Value001,Value002,Value003) VALUES (10,1,'E2','20-2222222-2','true');");
        Exec(conn, "INSERT INTO Staging_GenericData (EndpointID,LoteID,Value001,Value002) VALUES (8,1,'E1','05/12/1956');");
        Exec(conn, "INSERT INTO Staging_GenericData (EndpointID,LoteID,Value001,Value002) VALUES (11,1,'E1','Calle A');");
        Exec(conn, "INSERT INTO Staging_GenericData (EndpointID,LoteID,Value001,Value002) VALUES (11,1,'E2','Calle B');");
        // Visma empleados (ep16) solo trae a E1; Visma domicilios (ep17) solo el domicilio de E1.
        Exec(conn, "INSERT INTO Staging_GenericData (EndpointID,LoteID,TenantId,Value001) VALUES (16,1,'3710','2011111111');");
        Exec(conn, "INSERT INTO Staging_GenericData (EndpointID,LoteID,TenantId,Value001) VALUES (17,1,'3710','E1');");
    }

    // Semilla del escenario Familiares tal como queda configurado en el entorno real:
    // ReconciliacionID=2, EndpointID_Derecha=31, EndpointsIzquierda='30'. Las claves
    // se comparan por firstName↔name (upper) porque la respuesta Visma no expone DNI.
    private static void SeedFamiliares(string dbPath)
    {
        using var conn = Open(dbPath);
        Exec(conn, Esquema);

        Exec(conn, "INSERT INTO Config_Interfaces (InterfaceID, NombreInterface) VALUES (1,'IF_FAMILIARES');");
        foreach (var (id, nombre) in new[] { (30, "SSFF PerPersonRelationship"), (31, "Visma relatives"), (33, "Alta Familia") })
            Exec(conn, "INSERT INTO Config_Endpoints (EndpointID, SistemaOrigen, NombreEndpoint) VALUES ($i,'S',$n);",
                ("$i", id), ("$n", nombre));

        // ep30 izq: Value001=firstName (clave), Value002=lastName (comparación).
        Exec(conn, "INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, NombreCampoDestino) VALUES (30,'$.firstName','Value001','firstName');");
        Exec(conn, "INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, NombreCampoDestino) VALUES (30,'$.lastName','Value002','lastName');");
        // ep31 der: Value001=name (clave), Value002=lastName (comparación).
        Exec(conn, "INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, NombreCampoDestino) VALUES (31,'$.physicalPerson.name','Value001','name');");
        Exec(conn, "INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, NombreCampoDestino) VALUES (31,'$.physicalPerson.lastName','Value002','lastName');");

        // Transform mapping mínimo: agrupar la izquierda por firstName (EsClaveConsolidacion=1).
        Exec(conn, "INSERT INTO Config_TransformMappings (InterfaceID, ReconciliacionID, CampoDestino, EndpointIDOrigen, NombreCampoOrigen, EsClaveConsolidacion, Orden) VALUES (1,2,'name',30,'firstName',1,1);");

        Exec(conn, @"INSERT INTO Config_Reconciliaciones
            (ReconciliacionID, InterfaceID, Nombre, EndpointID_Derecha, EndpointsIzquierda,
             CampoClave_Izquierda, Normalizacion_Izquierda, CampoClave_Derecha, Normalizacion_Derecha)
            VALUES (2,1,'SAP->Visma Familiares',31,'30','firstName','upper','name','upper');");
        // C1→ep33 alta; C2 SKIP; C3 explícitamente deshabilitada (sin destino) → OMITIDA.
        Exec(conn, "INSERT INTO Config_ReconciliacionAcciones (ReconciliacionID, Codigo, Accion, EndpointID_Destino) VALUES (2,'C1','ENQUEUE',33);");
        Exec(conn, "INSERT INTO Config_ReconciliacionAcciones (ReconciliacionID, Codigo, Accion) VALUES (2,'C2','SKIP');");
        Exec(conn, "INSERT INTO Config_ReconciliacionAcciones (ReconciliacionID, Codigo, Accion, EsActivo) VALUES (2,'C3','ENQUEUE',0);");

        // Campo comparado: lastName ↔ lastName.
        Exec(conn, "INSERT INTO Config_ReconciliacionCampos (ReconciliacionID, CampoIzquierda, CampoDerecha) VALUES (2,'lastName','lastName');");

        // Staging izquierda: Kevin + Denise con lastName='Power'.
        Exec(conn, "INSERT INTO Staging_GenericData (EndpointID, LoteID, TenantId, Value001, Value002) VALUES (30,1,'3710','Kevin','Power');");
        Exec(conn, "INSERT INTO Staging_GenericData (EndpointID, LoteID, TenantId, Value001, Value002) VALUES (30,1,'3710','Denise','Power');");
        // Staging derecha (Visma snapshot): Kevin/Power, Denise/Power coinciden; Otro/Power huérfana → C4.
        Exec(conn, "INSERT INTO Staging_GenericData (EndpointID, LoteID, TenantId, Value001, Value002) VALUES (31,1,'3710','Kevin','Power');");
        Exec(conn, "INSERT INTO Staging_GenericData (EndpointID, LoteID, TenantId, Value001, Value002) VALUES (31,1,'3710','Denise','Power');");
        Exec(conn, "INSERT INTO Staging_GenericData (EndpointID, LoteID, TenantId, Value001, Value002) VALUES (31,1,'3710','Otro','Power');");
    }

    // Variante con clave compuesta 'firstName;lastName' ↔ 'name;lastName' (upper por parte).
    // Acá la consolidación IZQUIERDA usa DOS transform mappings con EsClaveConsolidacion=1
    // (firstName + lastName), así Kevin/Power y Kevin/Sanchez quedan en grupos distintos.
    // Sin staging pre-cargado: los tests insertan las filas que necesitan.
    private static void SeedFamiliaresCompuesta(string dbPath)
    {
        using var conn = Open(dbPath);
        Exec(conn, Esquema);

        Exec(conn, "INSERT INTO Config_Interfaces (InterfaceID, NombreInterface) VALUES (1,'IF_FAMILIARES');");
        foreach (var (id, nombre) in new[] { (30, "SSFF PerPersonRelationship"), (31, "Visma relatives"), (33, "Alta Familia") })
            Exec(conn, "INSERT INTO Config_Endpoints (EndpointID, SistemaOrigen, NombreEndpoint) VALUES ($i,'S',$n);",
                ("$i", id), ("$n", nombre));

        Fm(conn, 30, "firstName", "Value001");
        Fm(conn, 30, "lastName",  "Value002");
        Fm(conn, 31, "name",      "Value001");
        Fm(conn, 31, "lastName",  "Value002");

        Exec(conn, @"INSERT INTO Config_TransformMappings
            (InterfaceID, ReconciliacionID, CampoDestino, EndpointIDOrigen, NombreCampoOrigen, EsClaveConsolidacion, Orden)
            VALUES
            (1,2,'name',30,'firstName',1,1),
            (1,2,'lastName',30,'lastName',1,2);");

        Exec(conn, @"INSERT INTO Config_Reconciliaciones
            (ReconciliacionID, InterfaceID, Nombre, EndpointID_Derecha, EndpointsIzquierda,
             CampoClave_Izquierda, Normalizacion_Izquierda, CampoClave_Derecha, Normalizacion_Derecha)
            VALUES (2,1,'SAP->Visma Familiares',31,'30','firstName;lastName','upper','name;lastName','upper');");
        Exec(conn, "INSERT INTO Config_ReconciliacionAcciones (ReconciliacionID, Codigo, Accion, EndpointID_Destino) VALUES (2,'C1','ENQUEUE',33);");
        Exec(conn, "INSERT INTO Config_ReconciliacionAcciones (ReconciliacionID, Codigo, Accion) VALUES (2,'C2','SKIP');");
        // C3 cableada pero inactiva: sin Config_ReconciliacionCampos activos todo match = C2.
        Exec(conn, "INSERT INTO Config_ReconciliacionAcciones (ReconciliacionID, Codigo, Accion, EsActivo) VALUES (2,'C3','ENQUEUE',0);");
    }

    /// <summary>
    /// Una sola reconciliación 'Empleado' con DOS destinos de escritura (21 alta / 22 update),
    /// mappings etiquetadas por EndpointID_Destino, una mapping que lee el id interno del snapshot
    /// derecho (ep16) y dos tokens de id Visma en el cuerpo del update.
    /// </summary>
    private static void SeedCuerposPorDestino(string dbPath)
    {
        using var conn = Open(dbPath);
        Exec(conn, Esquema);

        Exec(conn, "INSERT INTO Config_Interfaces (InterfaceID, NombreInterface) VALUES (1,'IF_LEGAJO');");
        foreach (var (id, nombre) in new[] {
            (8, "PerPersonal"), (10, "PerNationalId"), (16, "VismaSnapshot"),
            (21, "AltaEmpleado"), (22, "UpdateEmpleado") })
            Exec(conn, "INSERT INTO Config_Endpoints (EndpointID, SistemaOrigen, NombreEndpoint) VALUES ($i,'S',$n);",
                ("$i", id), ("$n", nombre));

        Fm(conn, 10, "personIdExternal", "Value001");
        Fm(conn, 10, "nationalId",       "Value002");
        Fm(conn, 8,  "personIdExternal", "Value001");
        Fm(conn, 8,  "calle",            "Value002");
        // El snapshot derecho aporta clave, un campo comparable y los ids internos Visma.
        // idPerson (2196) e idEmployee (2197) se ponen DISTINTOS a propósito: la config no
        // debe depender de que en algún tenant coincidan.
        Fm(conn, 16, "document",   "Value001");
        Fm(conn, 16, "calle",      "Value002");
        Fm(conn, 16, "docId",      "Value003");
        Fm(conn, 16, "fileNumber", "Value004");
        Fm(conn, 16, "idPerson",   "Value005");
        Fm(conn, 16, "IdEmployee", "Value006");
        Exec(conn, """
            INSERT INTO Config_InterfaceVariables (InterfaceID,Nombre,EndpointIDOrigen,CampoOrigen,CampoFiltro,ParametroCorrelacion)
            VALUES (1,'idPerson',16,'idPerson','fileNumber','empleado'),(1,'idEmployee',16,'IdEmployee','fileNumber','empleado');
            """);

        Exec(conn, @"INSERT INTO Config_TransformMappings
            (InterfaceID, ReconciliacionID, EndpointID_Destino, CampoDestino, EndpointIDOrigen,
             NombreCampoOrigen, EsClaveConsolidacion, ValorConstante, RutaDestino, Transformacion, Orden)
            VALUES
            -- compartidas: agrupamiento por legajo + id interno leído del destino
            (1,1,NULL,'fileNumber',10,'personIdExternal',1,NULL,NULL,NULL,1),
            (1,1,NULL,'id',16,'docId',0,NULL,'documents[]','int',2),
            -- cuerpo de ALTA (basic-employees)
            (1,1,21,'number',10,'nationalId',0,NULL,'documents[]',NULL,3),
            (1,1,21,'idType',0,'',0,'5','documents[]','int',4),
            -- cuerpo de MODIFICACIÓN (entity-documents / employee-mediator)
            (1,1,22,'documentIdentifier',10,'nationalId',0,NULL,'documents[]',NULL,5),
            (1,1,22,'idEntity',0,'',0,'{{idPerson}}',NULL,'int',6),
            (1,1,22,'idEmployee',0,'',0,'{{idEmployee}}',NULL,'int',7);");

        Exec(conn, @"INSERT INTO Config_Reconciliaciones
            (ReconciliacionID, InterfaceID, Nombre, EndpointID_Derecha, EndpointsIzquierda,
             CampoClave_Izquierda, Normalizacion_Izquierda, CampoClave_Derecha, Normalizacion_Derecha)
            VALUES (1,1,'Empleado',16,'8,10','nationalId','digits','document','digits');");
        Exec(conn, @"INSERT INTO Config_ReconciliacionAcciones (ReconciliacionID, Codigo, Accion, EndpointID_Destino)
            VALUES (1,'C1','ENQUEUE',21),(1,'C3','ENQUEUE',22);");
        Exec(conn, "INSERT INTO Config_ReconciliacionCampos (ReconciliacionID, CampoIzquierda, CampoDerecha) VALUES (1,'calle','calle');");

        // 103310 existe en Visma con otra calle → C3; 103311 no existe → C1.
        Exec(conn, "INSERT INTO Staging_GenericData (EndpointID,LoteID,Value001,Value002) VALUES (10,1,'103310','20-1111111-1');");
        Exec(conn, "INSERT INTO Staging_GenericData (EndpointID,LoteID,Value001,Value002) VALUES (10,1,'103311','55-6666667-7');");
        Exec(conn, "INSERT INTO Staging_GenericData (EndpointID,LoteID,Value001,Value002) VALUES (8,1,'103310','Alsina');");
        Exec(conn, "INSERT INTO Staging_GenericData (EndpointID,LoteID,Value001,Value002) VALUES (8,1,'103311','Berro');");
        Exec(conn, "INSERT INTO Staging_GenericData (EndpointID,LoteID,TenantId,Value001,Value002,Value003,Value004,Value005,Value006) " +
                   "VALUES (16,1,'3710','2011111111','Sarmiento',1944,'103310',2196,2197);");
    }

    private static void Fm(SqliteConnection conn, int ep, string campo, string col)
        => Exec(conn, "INSERT INTO Config_FieldMappings (EndpointID, JSON_Path, ColumnaStaging, NombreCampoDestino) VALUES ($e,$j,$c,$f);",
            ("$e", ep), ("$j", "$." + campo), ("$c", col), ("$f", campo));

    private static void Staging(SqliteConnection conn, int ep, string personId, string value2, string? value3)
    {
        if (ep == 10)
            Exec(conn, "INSERT INTO Staging_GenericData (EndpointID, LoteID, Value001, Value002, Value003) VALUES (10,1,$p,$n,$i);",
                ("$p", personId), ("$n", (object?)value2 ?? DBNull.Value), ("$i", (object?)value3 ?? DBNull.Value));
        else // ep8: Value001 personId, Value002 dateOfBirth
            Exec(conn, "INSERT INTO Staging_GenericData (EndpointID, LoteID, Value001, Value002) VALUES (8,1,$p,$d);",
                ("$p", personId), ("$d", (object?)value2 ?? DBNull.Value));
    }

    private static void Visma(SqliteConnection conn, string document)
        => Exec(conn, "INSERT INTO Staging_GenericData (EndpointID, LoteID, TenantId, Value001) VALUES (16,1,'3710',$d);",
            ("$d", document));

    private static void Exec(SqliteConnection conn, string sql, params (string Name, object Value)[] ps)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        cmd.ExecuteNonQuery();
    }
}
