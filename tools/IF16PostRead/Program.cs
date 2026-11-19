using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;
using IntegraRH.Data.Repositories;
using IntegraRH.Data.Security;
using IntegraRH.Engine.Orchestration;

// Operador acotado de configuración IF16. Nunca instancia HTTP, hosts, scheduler ni dispatcher.
// Los datos sintéticos y lotes de prueba se escriben exclusivamente en la copia de ensayo.
if (args.Length < 2 || args[1] is not ("--ensayar" or "--aplicar"))
    throw new ArgumentException("Uso: <repositorio> --ensayar | <repositorio> --aplicar <directorio-ensayo>");
const string PostName = "LEGAJO Visma Snapshot Posterior";
var root = Path.GetFullPath(args[0]);
var apply = args[1] == "--aplicar";
Check(args.Length == (apply ? 3 : 2), "Argumentos inesperados.");
var source = Path.Combine(root, "deploy", "engine-alta", "integrarh-alta-test.db");
var directory = apply ? Path.GetFullPath(args[2]) : Path.Combine(root, "buildcheck", "if16-postread-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff"));
Check(directory.StartsWith(Path.Combine(root, "buildcheck", "if16-postread-"), StringComparison.OrdinalIgnoreCase), "Directorio de evidencia fuera del alcance.");
var backup = Path.Combine(directory, "base-anterior.db");
var trial = Path.Combine(directory, "ensayo.db");
var manifest = Path.Combine(directory, "resultado.json");
var binary = Sha(typeof(Program).Assembly.Location);
SqlCipherProvider.Init();
if (!apply)
{
    Check(!Directory.Exists(directory), "El directorio ya existe; no se sobrescribe.");
    Directory.CreateDirectory(directory);
    using (var original = Open(source, SqliteOpenMode.ReadOnly))
    {
        Idle(original);
        using var saved = Open(backup, SqliteOpenMode.ReadWriteCreate);
        original.BackupDatabase(saved);
    }
    string before;
    using (var saved = Open(backup, SqliteOpenMode.ReadOnly))
    {
        Idle(saved);
        before = Signature(saved);
        using var copy = Open(trial, SqliteOpenMode.ReadWriteCreate);
        saved.BackupDatabase(copy);
    }
    Result result;
    string after;
    using (var copy = Open(trial, SqliteOpenMode.ReadWrite))
    {
        result = Configure(copy, before);
        after = Signature(copy);
        Check(Configure(copy, after) == result && Signature(copy) == after, "La configuración no es idempotente.");
    }
    var tests = await VerifyVariables(trial, result);
    using (var original = Open(source, SqliteOpenMode.ReadOnly))
        Check(Signature(original) == before, "La fuente cambió durante el ensayo. No aplicar este candidato.");
    var state = new Evidence("VERIFICADO", before, after, Sha(backup), binary, result, tests);
    File.WriteAllText(manifest, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Ensayo verificado: {tests} comprobaciones; idempotencia e invariantes correctas. Cero llamadas HTTP.");
    Console.WriteLine("Evidencia local: " + directory);
}
else
{
    var state = JsonSerializer.Deserialize<Evidence>(File.ReadAllText(manifest))!;
    Check(state.Phase == "VERIFICADO", "El ensayo no está disponible para aplicar; no se repite la operación.");
    Check(state.Binary == binary && state.BackupSha == Sha(backup), "Cambió el operador o el respaldo verificado.");
    using var original = Open(source, SqliteOpenMode.ReadWrite);
    var result = Configure(original, state.Before, state.After);
    Check(result == state.Configuration, "Los identificadores difieren del ensayo.");
    File.WriteAllText(manifest, JsonSerializer.Serialize(state with { Phase = "APLICADO" }, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Aplicado IF16: endpoint posterior {result.PostEndpoint}, paso 9 (ID {result.PostStep}), 24 pasos y tres variables.");
    Console.WriteLine("Agenda, activación, parámetros, datos históricos y cola preservados. Sin ejecuciones ni HTTP.");
}

Result Configure(SqliteConnection db, string expected, string? expectedAfter = null)
{
    using var tx = db.BeginTransaction(deferred: false);
    Idle(db, tx);
    Check(Signature(db, tx) == expected, "La base cambió respecto del respaldo; se cancela sin modificar.");
    Check(db.ExecuteScalar<string>("SELECT NombreInterface FROM Config_Interfaces WHERE InterfaceID=16", transaction: tx) == "IF_LEGAJO", "La interfaz 16 no es IF_LEGAJO.");
    var originalSteps = Rows(db, "SELECT * FROM Config_InterfaceSteps WHERE InterfaceID=16 ORDER BY OrdenPaso", tx);
    var initial = originalSteps.Single(r => Number(r, "OrdenPaso") == 1);
    var pre = Number(initial, "EndpointID_Inbound");
    Check(Text(initial, "TipoPaso") == "INBOUND_API" && Number(initial, "ModoIncremental") == 0, "Lectura inicial inesperada.");
    var tenant = Text(initial, "TenantId");
    Check(!string.IsNullOrWhiteSpace(tenant), "Falta tenant inicial.");
    var employee = originalSteps.Single(r => Number(r, "OrdenPaso") == 6);
    var recon = Number(employee, "ReconciliacionID");
    Check(Text(employee, "TipoPaso") == "CONSOLIDATE_TRANSFORM" && Text(employee, "TransformHandler") == "Reconcile", "Paso de empleado inesperado.");
    Check(originalSteps.Where(r => Number(r, "OrdenPaso") is 7 or 8).All(r => Text(r, "TipoPaso") == "OUTBOUND_API" && Text(r, "TenantId") == tenant), "Salidas de empleado inesperadas.");
    var update = Number(originalSteps.Single(r => Number(r, "OrdenPaso") == 8), "EndpointID_Outbound");
    var mapping = db.QuerySingle<int>("SELECT TransformMappingID FROM Config_TransformMappings WHERE InterfaceID=16 AND EsActivo=1 AND ReconciliacionID=@recon AND EndpointID_Destino=@update AND CampoDestino='id' AND RutaDestino='person'", new { recon, update }, tx);
    var existing = db.Query<int>("SELECT EndpointID FROM Config_Endpoints WHERE NombreEndpoint=@name", new { name = PostName }, tx).ToList();
    Check(existing.Count <= 1, "Hay endpoints posteriores ambiguos.");
    if (existing.Count == 1)
    {
        var post = existing.Single();
        var step = originalSteps.Single(r => Number(r, "EndpointID_Inbound") == post);
        var ready = new Result(pre, post, Number(step, "StepID"), mapping, recon, tenant);
        Validate(db, tx, ready);
        tx.Commit();
        return ready;
    }
    Check(originalSteps.Count == 23 && originalSteps.Select(r => Number(r, "OrdenPaso")).SequenceEqual(Enumerable.Range(1, 23)), "El baseline no tiene los 23 pasos esperados.");
    Check(originalSteps.All(r => Number(r, "EsActivo") == 1), "Hay pasos deshabilitados; revisar antes de adaptar.");
    Check(originalSteps.Where(r => Number(r, "OrdenPaso") >= 9).All(r => Number(r, "RequiereReconciliacionID") == recon), "Las dependencias del baseline difieren.");
    var variables = db.Query<ConfigInterfaceVariable>("SELECT * FROM Config_InterfaceVariables WHERE InterfaceID=16", transaction: tx).ToList();
    Check(variables.Count == 2 && variables.All(v => v.EsActivo && v.EndpointIDOrigen == pre && v.CampoFiltro == "fileNumber" && v.ParametroCorrelacion == "empleado" && v.TipoDato == "INTEGER"), "Variables F3 fuera del baseline.");
    Check(variables.Single(v => v.Nombre == "idPerson").CampoOrigen == "idPerson" && variables.Single(v => v.Nombre == "idEmployee").CampoOrigen == "IdEmployee", "Campos de identidad inesperados.");
    var person = variables.Single(v => v.Nombre == "idPerson");
    Check(person.EndpointIDFallback == Number(originalSteps.Single(r => Number(r, "OrdenPaso") == 7), "EndpointID_Outbound") && person.CampoCorrelacionFallback == "fileNumber" && person.RutaRespuestaFallback == "$" && variables.Single(v => v.Nombre == "idEmployee").EndpointIDFallback is null, "Fallback F3 fuera del baseline.");
    Check(db.ExecuteScalar<string>("SELECT ValorConstante FROM Config_TransformMappings WHERE TransformMappingID=@mapping", new { mapping }, tx) == "{{idPerson}}", "El mapping de modificación difiere del baseline.");
    var endpoint = Rows(db, "SELECT * FROM Config_Endpoints WHERE EndpointID=@pre", tx, new { pre }).Single();
    Check(Text(endpoint, "RutaEndpoint") == "/api/search-engines/employees" && Text(endpoint, "MetodoHTTP") == "GET" && Text(endpoint, "TablaStagingDestino") == "Staging_GenericData" && Number(endpoint, "CheckpointHabilitado") == 0 && Number(endpoint, "EsActivo") == 1, "Snapshot de Visma inesperado.");
    Check(new[] { "BodyTemplate", "PreRequestScript", "PostRequestScript" }.All(c => Text(endpoint, c).Length == 0), "El endpoint tiene personalizaciones que requieren revisión.");
    Check(db.ExecuteScalar<int>("SELECT COUNT(*) FROM Config_EndpointColumnMappings WHERE EndpointID=@pre", new { pre }, tx) == 0, "Hay mappings de columnas no previstos.");
    var fk = ForeignKeys(db, tx);
    var unaffected = Signature(db, tx, new Result(pre, 0, 0, mapping, recon, tenant));
    var postId = Clone(db, tx, "Config_Endpoints", "EndpointID", endpoint, new() { ["NombreEndpoint"] = PostName });
    foreach (var (table, pk) in new[] { ("Config_FieldMappings", "MappingID"), ("Config_EndpointHeaders", "HeaderID"), ("Config_EndpointParams", "ParamID") })
        foreach (var row in Rows(db, $"SELECT * FROM {Quote(table)} WHERE EndpointID=@pre ORDER BY {Quote(pk)}", tx, new { pre }))
            Clone(db, tx, table, pk, row, new() { ["EndpointID"] = postId });
    // Se conservan StepID y las asociaciones de reconciliación; solo se desplaza el orden.
    foreach (var row in originalSteps.Where(r => Number(r, "OrdenPaso") >= 9).Reverse())
        db.Execute("UPDATE Config_InterfaceSteps SET OrdenPaso=OrdenPaso+1 WHERE StepID=@id", new { id = Number(row, "StepID") }, tx);
    var postStep = Clone(db, tx, "Config_InterfaceSteps", "StepID", initial, new()
    {
        ["OrdenPaso"] = 9, ["EndpointID_Inbound"] = postId, ["RequiereReconciliacionID"] = recon
    });
    db.Execute("""
        INSERT INTO Config_InterfaceVariables (InterfaceID,Nombre,EndpointIDOrigen,CampoOrigen,CampoFiltro,ParametroCorrelacion,TipoDato,EsActivo)
        VALUES (16,'idPersonInicial',@pre,'idPerson','fileNumber','empleado','INTEGER',1);
        UPDATE Config_InterfaceVariables SET EndpointIDOrigen=@postId,EndpointIDFallback=NULL,
            CampoCorrelacionFallback=NULL,RutaRespuestaFallback=NULL
        WHERE InterfaceID=16 AND Nombre IN ('idPerson','idEmployee');
        UPDATE Config_TransformMappings SET ValorConstante='{{var:idPersonInicial}}' WHERE TransformMappingID=@mapping;
        """, new { pre, postId, mapping }, tx);
    var result = new Result(pre, postId, postStep, mapping, recon, tenant);
    Validate(db, tx, result);
    Check(Signature(db, tx, result) == unaffected, "Se alteró información ajena al alcance.");
    var shifted = Rows(db, "SELECT * FROM Config_InterfaceSteps WHERE InterfaceID=16 ORDER BY OrdenPaso", tx);
    foreach (var row in originalSteps)
    {
        var expectedRow = new Dictionary<string, object?>(row);
        if (Number(row, "OrdenPaso") >= 9) expectedRow["OrdenPaso"] = (long)(Number(row, "OrdenPaso") + 1);
        Check(Canonical(expectedRow) == Canonical(shifted.Single(r => Number(r, "StepID") == Number(row, "StepID"))), "Cambió un paso fuera de su orden.");
    }
    Check(!ForeignKeys(db, tx).Except(fk).Any(), "Se introdujeron inconsistencias referenciales.");
    Check(db.ExecuteScalar<string>("PRAGMA integrity_check", transaction: tx) == "ok", "Falló integridad.");
    if (expectedAfter is not null) Check(Signature(db, tx) == expectedAfter, "El resultado difiere del ensayo; se revierte.");
    tx.Commit();
    return result;
}

void Validate(SqliteConnection db, SqliteTransaction tx, Result result)
{
    var steps = db.Query<ConfigInterfaceStep>("SELECT *, TipoPaso AS TipoPasoRaw FROM Config_InterfaceSteps WHERE InterfaceID=16 ORDER BY OrdenPaso", transaction: tx).ToList();
    Check(steps.Count == 24 && steps.Select(s => s.OrdenPaso).SequenceEqual(Enumerable.Range(1, 24)), "Orden final inválido.");
    ConfigInterfaceStep.ValidarDependencias(steps);
    Check(steps[0].EndpointID_Inbound == result.PreEndpoint && steps[8].EndpointID_Inbound == result.PostEndpoint && steps[8].RequiereReconciliacionID == result.Reconciliation && !steps[8].ModoIncremental, "Lecturas inicial/posterior inválidas.");
    Check(steps.Count(s => s.EndpointID_Inbound == result.PostEndpoint) == 1, "El snapshot posterior se lee más de una vez.");
    var variables = db.Query<ConfigInterfaceVariable>("SELECT * FROM Config_InterfaceVariables WHERE InterfaceID=16", transaction: tx).ToList();
    Check(variables.Count == 3, "Deben quedar exactamente tres variables.");
    foreach (var v in variables)
    {
        v.Validar();
        var isPre = v.Nombre == "idPersonInicial";
        Check(isPre || v.Nombre is "idPerson" or "idEmployee", "Nombre de variable inesperado.");
        Check(v.EsActivo && v.EndpointIDOrigen == (isPre ? result.PreEndpoint : result.PostEndpoint) && v.CampoOrigen == (v.Nombre == "idEmployee" ? "IdEmployee" : "idPerson") && v.CampoFiltro == "fileNumber" && v.ParametroCorrelacion == "empleado" && v.TipoDato == "INTEGER" && v.EndpointIDFallback is null && v.CampoCorrelacionFallback is null && v.RutaRespuestaFallback is null, "Variable no vinculada al snapshot esperado.");
    }
    Check(db.ExecuteScalar<string>("SELECT ValorConstante FROM Config_TransformMappings WHERE TransformMappingID=@id", new { id = result.UpdateMapping }, tx) == "{{var:idPersonInicial}}", "La modificación debe usar el ID inicial.");
    foreach (var (table, pk) in new[] { ("Config_Endpoints", "EndpointID"), ("Config_FieldMappings", "MappingID"), ("Config_EndpointHeaders", "HeaderID"), ("Config_EndpointParams", "ParamID") })
    {
        string Shape(int id) => string.Join("\n", Rows(db, $"SELECT * FROM {Quote(table)} WHERE EndpointID=@id ORDER BY {Quote(pk)}", tx, new { id }).Select(row =>
        {
            row.Remove(pk); row.Remove("EndpointID");
            if (table == "Config_Endpoints") row.Remove("NombreEndpoint");
            return Canonical(row);
        }));
        Check(Shape(result.PreEndpoint) == Shape(result.PostEndpoint), "El clon no conserva el contrato del endpoint: " + table);
    }
}

async Task<int> VerifyVariables(string path, Result config)
{
    Check(Path.GetFullPath(path) == trial && Path.GetFullPath(path) != source, "Las pruebas solo aceptan la copia de ensayo.");
    using var db = Open(path, SqliteOpenMode.ReadWrite);
    var repo = new SqliteRepository(Cs(path, SqliteOpenMode.ReadWrite));
    var checks = 0;
    long Batch() => db.ExecuteScalar<long>("INSERT INTO Log_ExecutionBatches (InterfaceID,SistemaOrigen,NombreInterface,Estado,ModoEjecucion) VALUES (16,'PRUEBA LOCAL','IF16 postlectura sin HTTP','COMPLETADO','SIMULACIÓN'); SELECT last_insert_rowid();");
    IntegrationContext Context(long batch, bool dry = false) => new() { InterfaceID = 16, LoteID = batch, TenantPaso = config.Tenant, Parametros = new Dictionary<string,string> { ["empleado"] = "PRUEBA_POSTREAD", ["dryRun"] = dry ? "true" : "false" } };
    async Task Insert(int ep, long batch, string person, string employee, string? tenant = null) => await repo.InsertStagingAsync(ep, batch, JsonSerializer.Serialize(new[] { new { fileNumber = "PRUEBA_POSTREAD", idPerson = person, additionalAttributes = new { IdEmployee = employee } } }), tenant ?? config.Tenant);
    async Task Value(long batch, string name, string expected)
    {
        var resolved = await new InterfaceVariableResolver(repo, Context(batch), config.Tenant).ResolverJsonAsync(JsonSerializer.Serialize(new { id = "{{var:" + name + "}}" }));
        Check(JsonDocument.Parse(resolved.Json).RootElement.GetProperty("id").GetInt64().ToString() == expected, "Valor inesperado: " + name);
        checks++;
    }
    async Task Missing(long batch, string name, bool pending, bool dry = false)
    {
        try { await new InterfaceVariableResolver(repo, Context(batch, dry), config.Tenant).ResolverUrlAsync("https://invalid.example/resource/{{var:" + name + "}}"); }
        catch (VariableNoDisponibleException ex) when (ex.Pendiente == pending) { checks++; return; }
        throw new InvalidOperationException("Se esperaba rechazo de la variable: " + name);
    }
    // Alta nueva: no hay identidad hasta que llega la lectura posterior.
    var added = Batch();
    await Missing(added, "idPerson", true, dry: true);
    await Missing(added, "idEmployee", true, dry: true);
    await Missing(added, "idPersonInicial", true);
    await Insert(config.PostEndpoint, added, "910001", "920001");
    await Value(added, "idPerson", "910001"); await Value(added, "idEmployee", "920001");
    // Empleado existente: el ID previo sirve para modificar antes de la segunda consulta.
    var existing = Batch();
    await Insert(config.PreEndpoint, existing, "910002", "920002");
    await Value(existing, "idPersonInicial", "910002");
    await Missing(existing, "idPerson", true); await Missing(existing, "idEmployee", true);
    // Los IDs diferentes son deliberados: prueban que no se recicla el snapshot anterior.
    await Insert(config.PostEndpoint, existing, "910003", "920003");
    await Value(existing, "idPerson", "910003"); await Value(existing, "idEmployee", "920003");
    await Value(existing, "idPersonInicial", "910002");
    var updateToken = db.ExecuteScalar<string>("SELECT ValorConstante FROM Config_TransformMappings WHERE TransformMappingID=@id", new { id = config.UpdateMapping });
    var updateJson = await new InterfaceVariableResolver(repo, Context(existing), config.Tenant).ResolverJsonAsync(JsonSerializer.Serialize(new { person = new { id = updateToken } }));
    Check(JsonDocument.Parse(updateJson.Json).RootElement.GetProperty("person").GetProperty("id").GetInt64() == 910002, "El payload de modificación perdió su identidad inicial.");
    checks++;
    var route = await new InterfaceVariableResolver(repo, Context(existing), config.Tenant).ResolverUrlAsync("https://invalid.example/employees/{{var:idEmployee}}/person/{{var:idPerson}}");
    Check(route == "https://invalid.example/employees/920003/person/910003", "La ruta posterior no tomó ambos IDs actualizados.");
    checks++;
    var empty = Batch();
    await Missing(empty, "idPerson", true); // No toma la fila de un lote anterior.
    await Insert(config.PostEndpoint, empty, "910004", "920004", "OTRO_TENANT_DE_PRUEBA");
    await Missing(empty, "idEmployee", true);
    var duplicate = Batch();
    await Insert(config.PostEndpoint, duplicate, "910005", "920005");
    await Insert(config.PostEndpoint, duplicate, "910005", "920005");
    await Missing(duplicate, "idPerson", false); await Missing(duplicate, "idEmployee", false);
    var invalid = Batch();
    await Insert(config.PostEndpoint, invalid, "no-es-id", "no-es-id");
    await Missing(invalid, "idPerson", false); await Missing(invalid, "idEmployee", false);
    Check(db.ExecuteScalar<int>("SELECT COUNT(*) FROM Staging_GenericData WHERE LoteID=@existing AND EndpointID=@ep", new { existing, ep = config.PreEndpoint }) == 1, "Se duplicó el snapshot inicial.");
    return checks + 1;
}

void Idle(SqliteConnection db, SqliteTransaction? tx = null)
{
    Check(db.ExecuteScalar<string>("PRAGMA integrity_check", transaction: tx) == "ok", "La base no supera integridad.");
    Check(db.ExecuteScalar<int>("SELECT COUNT(*) FROM Log_ExecutionBatches WHERE Estado='EN_PROCESO'", transaction: tx) == 0, "Hay corridas en proceso.");
    Check(db.ExecuteScalar<int>("SELECT COUNT(*) FROM Config_Interfaces WHERE EjecutandoPor IS NOT NULL OR LeaseHasta IS NOT NULL OR (ParametrosEjecucion IS NOT NULL AND (EsActivo=1 OR InterfaceID=16)) OR (EsActivo=1 AND (ProximaEjecucion IS NULL OR datetime(ProximaEjecucion)<=datetime('now','+30 minutes')))", transaction: tx) == 0, "Hay reservas, parámetros pendientes o programación inminente. Coordinar ventana.");
    Check(db.ExecuteScalar<int>("SELECT COUNT(*) FROM Outbound_PayloadQueue WHERE Estado IN ('PENDIENTE','REINTENTO','EN_PROCESO')", transaction: tx) == 0, "Hay envíos pendientes.");
}
string Signature(SqliteConnection db, SqliteTransaction? tx = null, Result? scope = null)
{
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    hash.AppendData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(db.Query("SELECT type,name,tbl_name,sql FROM sqlite_master WHERE name NOT LIKE 'sqlite_%' ORDER BY name", transaction: tx))));
    foreach (var table in db.Query<string>("SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name", transaction: tx))
    foreach (var row in Rows(db, $"SELECT * FROM {Quote(table)} ORDER BY rowid", tx))
    {
        if (scope is not null)
        {
            if (table is "Config_Endpoints" or "Config_FieldMappings" or "Config_EndpointParams" or "Config_EndpointHeaders" && scope.PostEndpoint != 0 && Number(row, "EndpointID") == scope.PostEndpoint) continue;
            if (table == "Config_InterfaceSteps" && Number(row, "InterfaceID") == 16)
            {
                if (scope.PostStep != 0 && Number(row, "StepID") == scope.PostStep) continue;
                row.Remove("OrdenPaso");
            }
            if (table == "Config_InterfaceVariables" && Number(row, "InterfaceID") == 16)
            {
                if (Text(row, "Nombre") == "idPersonInicial") continue;
                foreach (var col in new[] { "EndpointIDOrigen", "EndpointIDFallback", "CampoCorrelacionFallback", "RutaRespuestaFallback" }) row.Remove(col);
            }
            if (table == "Config_TransformMappings" && Number(row, "TransformMappingID") == scope.UpdateMapping) row.Remove("ValorConstante");
        }
        hash.AppendData(Encoding.UTF8.GetBytes(table + Canonical(row)));
    }
    return Convert.ToHexString(hash.GetHashAndReset());
}
static int Clone(SqliteConnection db, SqliteTransaction tx, string table, string pk, Dictionary<string, object?> row, Dictionary<string, object?> changes)
{
    var values = new Dictionary<string, object?>(row);
    values.Remove(pk);
    foreach (var (key, value) in changes) values[key] = value;
    var columns = values.Keys.ToArray();
    db.Execute($"INSERT INTO {Quote(table)} ({string.Join(',', columns.Select(Quote))}) VALUES ({string.Join(',', columns.Select(c => '@' + c))})", new DynamicParameters(values), tx);
    return db.ExecuteScalar<int>("SELECT last_insert_rowid()", transaction: tx);
}
static List<Dictionary<string, object?>> Rows(SqliteConnection db, string sql, SqliteTransaction? tx = null, object? args = null) => db.Query(sql, args, tx).Select(row => ((IDictionary<string, object>)row).ToDictionary(x => x.Key, x => (object?)x.Value)).ToList();
static string Canonical(Dictionary<string, object?> row) => JsonSerializer.Serialize(new SortedDictionary<string, object?>(row, StringComparer.Ordinal));
static string Text(Dictionary<string, object?> row, string key) => Convert.ToString(row.GetValueOrDefault(key)) ?? "";
static int Number(Dictionary<string, object?> row, string key) => row.TryGetValue(key, out var value) && value is not null ? Convert.ToInt32(value) : 0;
static string Quote(string name) => '"' + name.Replace("\"", "\"\"") + '"';
static HashSet<string> ForeignKeys(SqliteConnection db, SqliteTransaction tx) => db.Query("PRAGMA foreign_key_check", transaction: tx).Select(row => JsonSerializer.Serialize((object)row)).ToHashSet();
static string Cs(string path, SqliteOpenMode mode) => new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false, ForeignKeys = true, DefaultTimeout = 10 }.ToString();
static SqliteConnection Open(string path, SqliteOpenMode mode) { var db = new SqliteConnection(Cs(path, mode)); db.Open(); return db; }
static string Sha(string path) { using var file = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(file)); }
static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
record Result(int PreEndpoint, int PostEndpoint, int PostStep, int UpdateMapping, int Reconciliation, string Tenant);
record Evidence(string Phase, string Before, string After, string BackupSha, string Binary, Result Configuration, int Checks);
