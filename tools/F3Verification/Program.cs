using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;
using IntegraRH.Data.Migrations;
using IntegraRH.Data.Repositories;
using IntegraRH.Data.Security;
using IntegraRH.Engine.Auth;
using IntegraRH.Engine.Orchestration;

// Ensayo F3 exclusivamente sobre copia. No instancia hosts, dispatcher, scheduler ni orquestador.
// --capturar permite únicamente autenticación y nueve GET de nacionalidades. --verificar no usa red.
if (args.Length < 2 || args[1] is not ("--capturar" or "--verificar"))
    throw new ArgumentException("Uso: <repositorio> --capturar | <repositorio> --verificar <copia> <lote>");
var root = Path.GetFullPath(args[0]);
var source = Path.Combine(root, "deploy", "engine-alta", "integrarh-alta-test.db");
var fuenteAntes = HashArchivo(source);
SqlCipherProvider.Init();
var capturar = args[1] == "--capturar";
if ((!capturar && args.Length != 4) || (capturar && args.Length != 2)) throw new ArgumentException("Argumentos inesperados.");
var directory = capturar ? Path.Combine(root, "sandbox", "f3-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff")) : Path.GetDirectoryName(Path.GetFullPath(args[2]))!;
var path = capturar ? Path.Combine(directory, "ensayo.db") : Path.GetFullPath(args[2]);
Exigir(directory.StartsWith(Path.Combine(root, "sandbox", "f3-"), StringComparison.OrdinalIgnoreCase) && Path.GetFileName(path) == "ensayo.db", "La copia debe estar en sandbox/f3-*/ensayo.db.");
if (capturar) Directory.CreateDirectory(directory);
using var db = new SqliteConnection(Cs(path, capturar ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite));
db.Open();
if (capturar)
{
    using var original = new SqliteConnection(Cs(source, SqliteOpenMode.ReadOnly));
    original.Open(); original.BackupDatabase(db);
}
Console.WriteLine("Copia de ensayo: " + path);
var repo = new SqliteRepository(Cs(path, SqliteOpenMode.ReadWrite));
await repo.EnsureVariablesSchemaAsync();
long lote;
if (capturar)
{
    var epID = db.Query<int>("SELECT EndpointID FROM Config_Endpoints WHERE RutaEndpoint='/api/nationalities' AND EsActivo=1").Single();
    var paso = db.Query<ConfigInterfaceStep>("SELECT s.* FROM Config_InterfaceSteps s JOIN Config_Interfaces i USING(InterfaceID) WHERE i.NombreInterface='CATALOGO Maestros generales (Visma)' AND s.EndpointID_Inbound=@epID AND s.TipoPaso='INBOUND_API' AND s.EsActivo=1", new { epID }).Single();
    var ep = (await repo.GetEndpointAsync(epID))!;
    Exigir(ep.MetodoHTTP == "GET" && !ep.SinApi && ep.PaginaInicial == 0 && ep.TamanoPagina == 25 && ep.SoportaPaginacion && ep.TipoPaginacionRaw == "PAGE_NUMBER" && ep.AuthID.HasValue, "Configuración de captura inesperada.");
    Exigir(!string.IsNullOrWhiteSpace(paso.TenantId), "Falta tenant del maestro.");
    var uri = new Uri(ep.URL_Base.TrimEnd('/') + ep.RutaEndpoint);
    Exigir(uri.Scheme == "https" && uri.Host == "apim.vismalatam.com" && uri.AbsolutePath == "/geolocation/api/nationalities", "Destino de lectura fuera de alcance.");
    var auth = (await repo.GetAuthAsync(ep.AuthID!.Value))!;
    var authUri = new Uri(auth.AuthURL!);
    Exigir(authUri.Scheme == "https" && authUri.Host == "apim.vismalatam.com" && auth.MetodoHTTP == "POST", "Autenticación fuera de alcance.");
    var logger = new ExecutionLogger(repo);
    lote = await logger.IniciarLoteAsync(paso.InterfaceID, "Ensayo F3: solo nacionalidades", ep.SistemaOrigen, epID);
    await repo.SetLoteModoEjecucionAsync(lote, "SIMULACIÓN");
    var ctx = new IntegrationContext { LoteID=lote, InterfaceID=paso.InterfaceID, TenantPaso=paso.TenantId, Parametros=new Dictionary<string,string> { ["dryRun"]="true" } };
    using var clients = new AuthSolo(authUri);
    var factory = new AuthProviderFactory(clients, logger, repo, new AuthLocks());
    using var transporte = new NacionalidadesSolo(uri, paso.TenantId!, auth.GetParam("TenantHeader") ?? "X-Tenant-Id", directory);
    var engine = new PaginationEngine(repo, logger, transporte, factory, NullLogger<PaginationEngine>.Instance);
    IngestResult resultado;
    try { resultado = await engine.IngestAsync(ctx, epID, paso.TenantId, false); }
    catch
    {
        await logger.FinalizarLoteAsync(lote, "FALLIDO", mensajeError:"Captura F3 abortada; revisar configuración y transporte sin exponer credenciales.");
        throw new InvalidOperationException("La captura F3 falló; no se aplica la migración.");
    }
    if (resultado.TieneErrores || resultado.PaginasOK != 9 || resultado.TotalReportadoApi != transporte.Total || transporte.Paginas != 9)
    {
        await logger.FinalizarLoteAsync(lote, "FALLIDO", mensajeError: "Captura F3 incompleta; no se aplica la migración.");
        throw new InvalidOperationException("Captura incompleta; no se migra.");
    }
    await logger.FinalizarLoteAsync(lote, "COMPLETADO", resultado.TotalRegistros, auditoria:resultado.Auditoria);
    Console.WriteLine($"Captura SIMULACIÓN: lote {lote}; páginas 0–8; {transporte.Total} identidades únicas. Sin otros maestros ni envíos.");
}
else lote = long.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture);

var iface = db.QuerySingle<int>("SELECT InterfaceID FROM Config_Interfaces WHERE NombreInterface='IF_LEGAJO'");
var recon = db.QuerySingle<int>("SELECT ReconciliacionID FROM Config_Reconciliaciones WHERE InterfaceID=@iface AND Nombre='LEGAJO Empleado'", new { iface });
var maxEq = db.ExecuteScalar<long>("SELECT COALESCE(MAX(EquivalenciaID),0) FROM Config_CodigoEquivalencias");
var invariantes = Firma(db, parcial:true);
var fkAntes = Fk(db);
var primera = await F3LegajoMigration.AplicarAsync(db, lote);
Exigir(invariantes == Firma(db, parcial:true), "Cambió información fuera de alcance.");
var completa = Firma(db, parcial:false);
var segunda = await F3LegajoMigration.AplicarAsync(db, lote);
Exigir(primera == segunda && completa == Firma(db, parcial:false), "La migración no es idempotente.");
Exigir(db.ExecuteScalar<string>("PRAGMA integrity_check") == "ok", "Falló integrity_check.");
var nuevosFk = Fk(db).Except(fkAntes).Count();
Exigir(nuevosFk == 0, "Aparecieron errores nuevos de claves foráneas.");
Exigir(fuenteAntes == HashArchivo(source), "La base fuente cambió durante el ensayo.");
db.Close(); // Cerrar SQLite antes de calcular la huella estable del archivo resultante.
var informe = new { copia=path, lote, primera.InterfaceID, primera.ReconciliacionID, primera.TenantId, primera.Nacionalidades,
    migraciones=2, idempotencia=true, invariantes=true, integrity_check="ok", erroresFkPrevios=fkAntes.Count, erroresFkNuevos=nuevosFk,
    fuenteSinCambios=true, fuenteSha256=fuenteAntes, copiaSha256=HashArchivo(path), modo="SIMULACIÓN", envios=0 };
await File.WriteAllTextAsync(Path.Combine(directory, "resultado.json"), JsonSerializer.Serialize(informe, new JsonSerializerOptions { WriteIndented=true }));
Console.WriteLine(JsonSerializer.Serialize(informe));

string Firma(SqliteConnection c, bool parcial)
{
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    foreach (var tabla in c.Query<string>("SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name"))
    {
        // Identificadores provienen exclusivamente del catálogo SQLite; se escapan como identificadores.
        var nombre = '"' + tabla.Replace("\"", "\"\"") + '"';
        foreach (IDictionary<string, object> fila in c.Query($"SELECT * FROM {nombre} ORDER BY rowid"))
        {
            var datos = new SortedDictionary<string, object>(fila, StringComparer.Ordinal);
            if (parcial)
            {
                if (tabla == "Config_InterfaceVariables" && Convert.ToInt32(fila["InterfaceID"]) == iface && fila["Nombre"] is "idPerson" or "idEmployee") continue;
                if (tabla == "Config_CatalogoDominios" && fila["Codigo"] is "nationality") continue;
                if (tabla == "Config_CodigoEquivalencias" && Convert.ToInt64(fila["EquivalenciaID"]) > maxEq) continue;
                if (tabla == "Config_Endpoints" && fila["NombreEndpoint"] is "LEGAJO Visma Consulta Familiares" or "LEGAJO Visma Consulta Domicilio" or "LEGAJO Visma Consulta Documento") datos.Remove("RutaEndpoint");
                if (tabla == "Config_TransformMappings" && Convert.ToInt32(fila["InterfaceID"]) == iface && Convert.ToInt32(fila["ReconciliacionID"]) == recon && fila["CampoDestino"] is "idNationality" or "idCountryOfBirth")
                    foreach (var campo in new[] { "EndpointIDOrigen", "NombreCampoOrigen", "ValorConstante", "Transformacion", "ExigirEquivalencia", "TratamientoVacio" }) datos.Remove(campo);
            }
            hash.AppendData(Encoding.UTF8.GetBytes(tabla + JsonSerializer.Serialize(datos)));
        }
    }
    return Convert.ToHexString(hash.GetHashAndReset());
}
static HashSet<string> Fk(SqliteConnection c) => c.Query("PRAGMA foreign_key_check").Select(r => JsonSerializer.Serialize((object)r)).ToHashSet();
static string Cs(string path, SqliteOpenMode mode) => new SqliteConnectionStringBuilder { DataSource=path, Mode=mode, Pooling=false }.ToString();
static string HashArchivo(string path) { using var f=File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(f)); }
static void Exigir(bool ok, string motivo) { if (!ok) throw new InvalidOperationException(motivo); }

sealed class AuthSolo(Uri permitida) : IHttpClientFactory, IDisposable
{
    readonly GuardiaAuth handler = new(permitida);
    public HttpClient CreateClient(string name) => new(handler, false) { Timeout=TimeSpan.FromSeconds(90) };
    public void Dispose() => handler.Dispose();
    sealed class GuardiaAuth(Uri destino) : DelegatingHandler(new HttpClientHandler { AllowAutoRedirect=false })
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method != HttpMethod.Post || request.RequestUri != destino) throw new InvalidOperationException("Autenticación no autorizada por el ensayo.");
            return base.SendAsync(request, ct);
        }
    }
}
sealed class NacionalidadesSolo(Uri permitida, string tenant, string headerTenant, string directory) : IHttpEngine, IDisposable
{
    readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect=false }) { Timeout=TimeSpan.FromSeconds(90) };
    readonly HashSet<int> ids = new();
    public int Paginas { get; private set; }
    public int Total { get; private set; }
    public async Task<HttpResponse> SendAsync(string url, string method, Dictionary<string,string> headers, string? body=null, CancellationToken cancellationToken=default)
    {
        var uri=new Uri(url);
        if (method != "GET" || body is not null || uri.GetLeftPart(UriPartial.Path) != permitida.GetLeftPart(UriPartial.Path) || Paginas >= 9 ||
            !headers.TryGetValue(headerTenant, out var enviado) || enviado != tenant || uri.Fragment != "") throw new InvalidOperationException("Transporte fuera del alcance F3.");
        var query=Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query);
        if (query.Count != 2 || query["pageNumber"].ToString() != Paginas.ToString() || query["pageSize"].ToString() != "25") throw new InvalidOperationException("Página fuera de secuencia.");
        using var request=new HttpRequestMessage(HttpMethod.Get,uri);
        foreach (var (nombre,valor) in headers) request.Headers.Add(nombre,valor);
        using var response=await http.SendAsync(request,cancellationToken);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Nacionalidades: HTTP {(int)response.StatusCode}.");
        var json=await response.Content.ReadAsStringAsync(cancellationToken);
        using var doc=JsonDocument.Parse(json); var data=doc.RootElement;
        var total=data.GetProperty("quantity").GetInt32();
        if (data.GetProperty("pageNumber").GetInt32()!=Paginas || data.GetProperty("pageSize").GetInt32()!=25 || total is <=200 or >225 || (Paginas>0 && Total!=total)) throw new InvalidOperationException("Metadatos inconsistentes.");
        Total=total;
        foreach(var row in data.GetProperty("paginatedList").EnumerateArray())
            if (!ids.Add(row.GetProperty("id").GetInt32())) throw new InvalidOperationException("Identidad de nacionalidad duplicada.");
        await File.WriteAllTextAsync(Path.Combine(directory,$"nacionalidades-pagina-{Paginas}.json"),json,cancellationToken);
        Paginas++;
        if (Paginas==9 && ids.Count!=Total) throw new InvalidOperationException("Cantidad de nacionalidades incompleta.");
        return new HttpResponse { StatusCode=(int)response.StatusCode,Body=json };
    }
    public void Dispose() => http.Dispose();
}
