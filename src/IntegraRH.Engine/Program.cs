using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.EventLog;
using IntegraRH.Data;
using IntegraRH.Data.Security;
using IntegraRH.Engine;

// ============================================================================
// IntegraRH Engine - Entry Point
// ============================================================================

var builder = Host.CreateApplicationBuilder(args);

// ── Configurar como Windows Service (en producción) ───────────────────────────
builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "IntegraRH Engine";
});

// ── Logging ───────────────────────────────────────────────────────────────────
builder.Logging.ClearProviders();
builder.Logging.AddConsole();

// Agregar logging a archivo usando FileLoggerProvider simple
var logsPath = Path.Combine(AppContext.BaseDirectory, "logs");
if (!Directory.Exists(logsPath))
    Directory.CreateDirectory(logsPath);

var logFilePath = Path.Combine(logsPath, "engine.log");

// Usar SimpleFileLogger (implementación custom si no existe AddFile)
builder.Logging.AddProvider(new FileLoggerProvider(logFilePath));

// EventLog solo existe en Windows. El Engine se distribuye como Windows Service;
// el guard OperatingSystem.IsWindows() garantiza en runtime que este bloque solo
// corre en Windows, por lo que es seguro.
// CA1416 se suprime puntualmente: el analizador no propaga el guard de plataforma
// al interior del closure de Configure<>, dando un falso positivo. La seguridad
// real la da el if externo.
if (OperatingSystem.IsWindows())
{
    builder.Logging.AddEventLog();
#pragma warning disable CA1416 // Validate platform compatibility (guarded by OperatingSystem.IsWindows)
    builder.Services.Configure<EventLogSettings>(settings => settings.SourceName = "IntegraRH");
#pragma warning restore CA1416
}

// ── Base de datos SQLite ──────────────────────────────────────────────────────
// La ruta del .db es relativa al directorio del ejecutable
// En producción queda junto al .exe
// En desarrollo apunta a la carpeta del proyecto
// La ruta configurada puede ser relativa; se resuelve a ABSOLUTA contra el directorio del
// binario (AppContext.BaseDirectory), no contra el working directory del proceso (que puede
// variar según desde dónde se lance). Esto evita "unable to open database file" (SQLite err 14).
var dbPathConfig = builder.Configuration["IntegraRH:DatabasePath"] ?? "integrarh.db";
var dbPath = Path.GetFullPath(dbPathConfig, AppContext.BaseDirectory);

// ── Cifrado en reposo (SQLCipher) ─────────────────────────────────────────────
// Flag IntegraRH:CifradoEnReposo (bool, default true):
//   true  → corre el bootstrapper: cifra en el primer arranque, DPAPI/key.dat, inyecta secrets.
//           Es el modo de DISTRIBUCIÓN al cliente (protección en reposo).
//   false → saltea el cifrado y abre la base en TEXTO PLANO (connection string simple).
//           Pensado para el entorno de DESARROLLO, donde la base es local y controlada.
//           Se setea en appsettings.Development.json. NUNCA usar false en el cliente.
var cifradoEnReposo = builder.Configuration.GetValue<bool?>("IntegraRH:CifradoEnReposo") ?? true;

if (cifradoEnReposo)
{
    // El bootstrap de la base cifrada corre ANTES de builder.Build(), así que no hay DI de ILogger:
    // se crea un LoggerFactory mínimo. El Engine ya configura AddEventLog con el source "IntegraRH";
    // acá se reutiliza ese mismo source SOLO si ya existe (crear un source por primera vez requiere
    // admin, lo que bajo cuenta de servicio sin privilegios lanzaría). Si no existe → solo consola.
    using var bootLoggerFactory = LoggerFactory.Create(b =>
    {
        b.AddConsole();
        if (OperatingSystem.IsWindows())
        {
            try
            {
                if (System.Diagnostics.EventLog.SourceExists("IntegraRH"))
#pragma warning disable CA1416 // Validate platform compatibility (guarded by OperatingSystem.IsWindows)
                    b.AddEventLog(o => o.SourceName = "IntegraRH");
#pragma warning restore CA1416
            }
            catch { /* sin privilegios para consultar el EventLog: queda solo-consola */ }
        }
    });

    var bootLogger = bootLoggerFactory.CreateLogger("Bootstrap");

    // Resuelve la passphrase (DPAPI + key.dat), cifra en el primer arranque, inyecta secrets y
    // devuelve el connection string ya listo (con Password=, sin Cache=Shared) para AddIntegraRHData.
    // El bootstrapper valida Windows antes de resolver la passphrase con DPAPI.
    var bootstrap = new EncryptedDatabaseBootstrapper(
            dbPath, AppContext.BaseDirectory,
            new DpapiPassphraseStore(AppContext.BaseDirectory, bootLogger), bootLogger)
        .Prepare();

    builder.Services.AddIntegraRHData(bootstrap.ConnectionString);
}
else
{
    // DESARROLLO: base en texto plano, sin cifrado. No se genera key.dat ni se migra.
    builder.Services.AddIntegraRHData($"Data Source={dbPath}");
}

// ── Motor de integración ──────────────────────────────────────────────────────
var intervalSeconds = int.Parse(
    builder.Configuration["IntegraRH:SchedulerIntervalSeconds"] ?? "30");

var tokenRefreshInterval = int.Parse(
    builder.Configuration["IntegraRH:TokenRefreshIntervalSeconds"] ?? "300");

var tokenRefreshUmbral = int.Parse(
    builder.Configuration["IntegraRH:TokenRefreshUmbralMinutos"] ?? "15");

// Paralelismo del scheduler (§10.6). Con MaxInterfacesEnParalelo = 1 el comportamiento es el
// del loop serial de siempre: una interfaz por vez.
var maxInterfacesEnParalelo = int.Parse(
    builder.Configuration["IntegraRH:MaxInterfacesEnParalelo"] ?? "1");

// Vigencia del lease de ejecución: si el Engine muere a mitad, la interfaz queda libre cuando
// el lease vence (el heartbeat la extiende mientras la corrida viva).
var leaseEjecucionSegundos = int.Parse(
    builder.Configuration["IntegraRH:LeaseEjecucionSegundos"] ?? "300");

// Switch del scheduler (default true). Con false el Engine arranca, pero no reclama ni ejecuta
// interfaces. Lo usa subir-aislado.bat para que el arranque de prueba no dispare integraciones.
var schedulerHabilitado = builder.Configuration.GetValue<bool?>("IntegraRH:SchedulerHabilitado") ?? true;

builder.Services.AddIntegraRHEngine(
    schedulerIntervalSeconds: intervalSeconds,
    tokenRefreshIntervalSeconds: tokenRefreshInterval,
    tokenRefreshUmbralMinutos: tokenRefreshUmbral,
    maxInterfacesEnParalelo: maxInterfacesEnParalelo,
    leaseEjecucionSegundos: leaseEjecucionSegundos,
    schedulerHabilitado: schedulerHabilitado);

// ── Transform handlers personalizados ────────────────────────────────────────
// Registrar aquí los ITransformStep de cada integración:
// builder.Services.AddSingleton<ITransformStep, GeoVictoriaToJsonTransform>();
// builder.Services.AddSingleton<ITransformStep, SFEmployeesSyncTransform>();

// ============================================================================
var host = builder.Build();

// ── Modo SETUP: auto-configurador de field mappings ───────────────────────────
// Uso:  IntegraRH.Engine autoconfig <endpointID> [--force] [--tenant <id>]
// Ejecuta el endpoint, infiere los campos (incluyendo anidados) y genera los
// Config_FieldMappings. No arranca el servicio: hace la tarea y termina.
if (args.Length > 0 && args[0].Equals("autoconfig", StringComparison.OrdinalIgnoreCase))
{
    await RunAutoConfigAsync(host, args);
    return;
}

// ── Modo SETUP: detección de campos SIN persistir ──────────────────────────────
// Uso:  IntegraRH.Engine fields <endpointID> [--tenant <id>] [--json]
// Llama a la API del endpoint y lista los campos descubiertos (muestreo
// multi-registro). Con --json emite un bloque parseable entre marcadores para
// que la UI de Mappings muestre la lista y el usuario elija cuáles mapear.
if (args.Length > 0 && args[0].Equals("fields", StringComparison.OrdinalIgnoreCase))
{
    await RunFieldsAsync(host, args);
    return;
}

await host.RunAsync();

// ── Helper del modo autoconfig ────────────────────────────────────────────────
static async Task RunAutoConfigAsync(IHost host, string[] args)
{
    var log = host.Services.GetRequiredService<ILogger<Program>>();

    if (args.Length < 2 || !int.TryParse(args[1], out var endpointID))
    {
        Console.WriteLine("Uso: IntegraRH.Engine autoconfig <endpointID> [--force] [--tenant <id>]");
        return;
    }

    bool force = args.Contains("--force", StringComparer.OrdinalIgnoreCase);
    string? tenant = null;
    var ti = Array.FindIndex(args, a => a.Equals("--tenant", StringComparison.OrdinalIgnoreCase));
    if (ti >= 0 && ti + 1 < args.Length) tenant = args[ti + 1];

    // Asegurar schema antes de tocar la base
    var repo = host.Services.GetRequiredService<IntegraRH.Core.Interfaces.IRepository>();
    await repo.EnsureSchemaAsync();

    var configurator = host.Services
        .GetRequiredService<IntegraRH.Engine.Orchestration.FieldMappingAutoConfigurator>();

    try
    {
        var campos = await configurator.GenerarAsync(endpointID, force, tenant);
        Console.WriteLine($"\n=== Field mappings generados para endpoint {endpointID} ({campos.Count}) ===");
        foreach (var c in campos)
            Console.WriteLine($"  {c.JsonPath}  [{c.TipoDato}]  (campo: {c.NombreCampo})");
        Console.WriteLine("\nRevisá/ajustá los mappings en Config_FieldMappings antes de ejecutar la interfaz.");
    }
    catch (Exception ex)
    {
        log.LogError(ex, "[AutoConfig] Falló: {Msg}", ex.Message);
        Console.WriteLine($"\nERROR: {ex.Message}");
    }
}

// ── Helper del modo fields ────────────────────────────────────────────────────
static async Task RunFieldsAsync(IHost host, string[] args)
{
    var log = host.Services.GetRequiredService<ILogger<Program>>();

    if (args.Length < 2 || !int.TryParse(args[1], out var endpointID))
    {
        Console.WriteLine("Uso: IntegraRH.Engine fields <endpointID> [--tenant <id>] [--json]");
        Environment.ExitCode = 1;
        return;
    }

    string? tenant = null;
    var ti = Array.FindIndex(args, a => a.Equals("--tenant", StringComparison.OrdinalIgnoreCase));
    if (ti >= 0 && ti + 1 < args.Length) tenant = args[ti + 1];
    bool json = args.Contains("--json", StringComparer.OrdinalIgnoreCase);

    var repo = host.Services.GetRequiredService<IntegraRH.Core.Interfaces.IRepository>();
    await repo.EnsureSchemaAsync();

    var configurator = host.Services
        .GetRequiredService<IntegraRH.Engine.Orchestration.FieldMappingAutoConfigurator>();

    try
    {
        var campos = await configurator.DescubrirCamposAsync(endpointID, tenant);

        if (json)
        {
            // Bloque estable entre marcadores: el log de consola (headers, Polly, etc.)
            // contamina stdout, así que la Web extrae solo lo que hay entre medias.
            var payload = System.Text.Json.JsonSerializer.Serialize(
                campos.Select(c => new { jsonPath = c.JsonPath, nombreCampo = c.NombreCampo, tipoDato = c.TipoDato }));
            Console.WriteLine("===INTEGRARH_FIELDS_JSON===");
            Console.WriteLine(payload);
            Console.WriteLine("===INTEGRARH_FIELDS_JSON_END===");
        }
        else
        {
            Console.WriteLine($"\n=== Campos descubiertos en endpoint {endpointID} ({campos.Count}) — SOLO deteccion, no se guardo nada ===");
            foreach (var c in campos)
                Console.WriteLine($"  {c.JsonPath}  [{c.TipoDato}]  (campo: {c.NombreCampo})");
        }
    }
    catch (Exception ex)
    {
        log.LogError(ex, "[Fields] Falló: {Msg}", ex.Message);
        Console.WriteLine($"\nERROR: {ex.Message}");
        Environment.ExitCode = 1;
    }
}


// ── FileLoggerProvider: implementación simple para logging a archivo ──────────
public class FileLoggerProvider : ILoggerProvider
{
    private readonly string _filePath;
    private readonly object _lock = new();

    public FileLoggerProvider(string filePath)
    {
        _filePath = filePath;
    }

    public ILogger CreateLogger(string categoryName)
    {
        return new FileLogger(_filePath, categoryName, _lock);
    }

    public void Dispose()
    {
    }
}

public class FileLogger : ILogger
{
    private readonly string _filePath;
    private readonly string _categoryName;
    private readonly object _lock;

    public FileLogger(string filePath, string categoryName, object lockObj)
    {
        _filePath = filePath;
        _categoryName = categoryName;
        _lock = lockObj;
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
            return;

        var message = formatter(state, exception);
        var logEntry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{logLevel}] [{_categoryName}] {message}";

        if (exception != null)
            logEntry += $"\n{exception}";

        lock (_lock)
        {
            try
            {
                File.AppendAllText(_filePath, logEntry + Environment.NewLine);
            }
            catch
            {
                // Si no se puede escribir al archivo, simplemente ignorar
            }
        }
    }
}
