# Script para lanzar Engine y Web manualmente en 2 ventanas separadas

Write-Host "=== Lanzador de IntegraRH (Fase 2 Test) ===" -ForegroundColor Cyan
Write-Host ""

# Verificar si ya hay procesos
$dotnetProcs = Get-Process -Name dotnet -ErrorAction SilentlyContinue | Measure-Object
if ($dotnetProcs.Count -gt 0) {
    Write-Host "⚠️  Ya hay $($dotnetProcs.Count) procesos dotnet corriendo." -ForegroundColor Yellow
    Write-Host "Deteniéndolos..." -ForegroundColor Yellow
    Get-Process -Name dotnet -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 3
}

$enginePath = "c:\Proyectos\IntegraRH\deploy\engine-alta"
$webPath = "c:\Proyectos\IntegraRH\deploy\web-aislada"

# Verificar que existen
if (!(Test-Path "$enginePath\IntegraRH.Engine.exe")) {
    Write-Host "❌ Engine no encontrado en $enginePath" -ForegroundColor Red
    exit 1
}
if (!(Test-Path "$webPath\IntegraRH.Web.exe")) {
    Write-Host "❌ Web no encontrado en $webPath" -ForegroundColor Red
    exit 1
}

Write-Host "✓ Archivos verificados" -ForegroundColor Green
Write-Host ""

# Lanzar Engine en nueva ventana
Write-Host "🚀 Lanzando ENGINE en nueva ventana..." -ForegroundColor Cyan
Start-Process -FilePath "powershell" -ArgumentList "-NoExit -Command `"cd '$enginePath'; .\IntegraRH.Engine.exe`""

# Esperar un poco
Start-Sleep -Seconds 5

# Lanzar Web en nueva ventana
Write-Host "🚀 Lanzando WEB en nueva ventana..." -ForegroundColor Cyan
Start-Process -FilePath "powershell" -ArgumentList "-NoExit -Command `"cd '$webPath'; .\IntegraRH.Web.exe`""

Write-Host ""
Write-Host "✓ Ambos procesos lanzados" -ForegroundColor Green
Write-Host ""
Write-Host "Esperar 30-60 segundos a que arranquen completamente, luego:" -ForegroundColor Yellow
Write-Host "  → https://localhost:53020/diagnostico" -ForegroundColor Cyan
Write-Host ""
Write-Host "Para detener: Close-Process -Name dotnet -Force" -ForegroundColor Gray
