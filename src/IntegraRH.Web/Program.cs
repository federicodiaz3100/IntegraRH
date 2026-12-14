using Microsoft.Extensions.Logging;
using IntegraRH.Data;
using IntegraRH.Data.Security;
using IntegraRH.Web.Components;
using Microsoft.AspNetCore.Components;

var builder = WebApplication.CreateBuilder(args);

// ── Blazor Server ─────────────────────────────────────────────────────────────
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// ── Controllers (API endpoints) ───────────────────────────────────────────────
builder.Services.AddControllers();

// ── Base de datos SQLite (compartida con el Engine) ───────────────────────────
// La ruta configurada puede ser relativa; se resuelve a ABSOLUTA contra el directorio del
// binario (AppContext.BaseDirectory), no contra el working directory del proceso (que puede
// variar según desde dónde se lance). Esto evita "unable to open database file" (SQLite err 14).
var dbPathConfig = builder.Configuration["IntegraRH:DatabasePath"] ?? "integrarh.db";
var dbPath = Path.GetFullPath(dbPathConfig, AppContext.BaseDirectory);

// ── Cifrado en reposo (SQLCipher) ─────────────────────────────────────────────
// Flag IntegraRH:CifradoEnReposo (bool, default true):
//   true  → corre el bootstrapper: abre la base cifrada (DPAPI/key.dat). Modo DISTRIBUCIÓN.
//   false → abre la base en TEXTO PLANO. Modo DESARROLLO (appsettings.Development.json).
// Debe coincidir con el flag del Engine: ambos comparten la misma base.
var cifradoEnReposo = builder.Configuration.GetValue<bool?>("IntegraRH:CifradoEnReposo") ?? true;

if (cifradoEnReposo)
{
    // El bootstrap de la base cifrada corre ANTES de builder.Build(), así que no hay DI de ILogger.
    // La Web hoy NO tiene logging configurado: este LoggerFactory de bootstrap (solo consola) es su
    // primer y único logger de arranque. Resuelve la passphrase (DPAPI + key.dat), abre la base cifrada
    // y devuelve el connection string listo (con Password=, sin Cache=Shared) para AddIntegraRHData.
    using var bootLoggerFactory = LoggerFactory.Create(b => b.AddConsole());
    var bootLogger = bootLoggerFactory.CreateLogger("Bootstrap");

    // El bootstrapper valida Windows antes de resolver la passphrase con DPAPI.
    var bootstrap = new EncryptedDatabaseBootstrapper(
            dbPath, AppContext.BaseDirectory,
            new DpapiPassphraseStore(AppContext.BaseDirectory, bootLogger), bootLogger)
        .Prepare();

    builder.Services.AddIntegraRHData(bootstrap.ConnectionString);
}
else
{
    // DESARROLLO: base en texto plano, sin cifrado.
    builder.Services.AddIntegraRHData($"Data Source={dbPath}");
}

// ── Modo de operación (Desarrollo FULL / Cliente solo-lectura) ─────────────────
builder.Services.AddSingleton<IntegraRH.Web.AppMode>();

// ── HttpClient para Blazor ──────────────────────────────────────────────────────
builder.Services.AddScoped(sp => new HttpClient { BaseAddress = new Uri(sp.GetRequiredService<NavigationManager>().BaseUri) });

// ── Blazor Bootstrap ──────────────────────────────────────────────────────────
builder.Services.AddBlazorBootstrap();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseAntiforgery();

// ── Controllers (API endpoints) ──────────────────────────────────────────────
app.MapControllers();

// ── SIMPLE DEBUG TEST ────────────────────────────────────────────────────────
app.MapGet("/test", () => "OK");

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
