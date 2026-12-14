param([string]$DB = "C:\Proyectos\IntegraRH\deploy\engine-alta\integrarh.db.plain.bak")

$ErrorActionPreference = "Stop"

Write-Host "=== INSPECTOR DE BD INTEGRARH (LECTURA SEGURA) ===" 
Write-Host "BD: $DB" 
Write-Host ""

if (-not (Test-Path $DB)) {
    Write-Host "ERROR: BD no encontrada"
    exit 1
}

$dllDir = "C:\Proyectos\IntegraRH\deploy\engine-alta"
Write-Host "Cargando ensamblados..."

try {
    [System.Reflection.Assembly]::LoadFrom("$dllDir\SQLitePCLRaw.core.dll") | Out-Null
    [System.Reflection.Assembly]::LoadFrom("$dllDir\SQLitePCLRaw.batteries_v2.dll") | Out-Null
    [System.Reflection.Assembly]::LoadFrom("$dllDir\Microsoft.Data.Sqlite.dll") | Out-Null
    Write-Host "[OK] DLLs cargadas"
}
catch {
    Write-Host "[ERROR] Al cargar DLLs: $_"
    exit 1
}

Write-Host ""
Write-Host "Conectando a BD..."

try {
    $cs = "Data Source=$DB;Mode=ReadOnly"
    $conn = [Microsoft.Data.Sqlite.SqliteConnection]::new($cs)
    $conn.Open()
    Write-Host "[OK] Conexion exitosa"
    Write-Host ""
    
    Write-Host "=== TABLAS ==="
    $cmd = $conn.CreateCommand()
    $cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' ORDER BY name"
    $reader = $cmd.ExecuteReader()
    
    $tables = @()
    while ($reader.Read()) {
        $tables += $reader.GetString(0)
    }
    $reader.Close()
    
    Write-Host "Total: $($tables.Count) tablas"
    Write-Host ""
    $tables | ForEach-Object { Write-Host "  $_" }
    
    Write-Host ""
    Write-Host "=== ESTADISTICAS ==="
    
    $stats = @(
        @{T="Config_Interfaces"; L="Interfaces"},
        @{T="Config_Endpoints"; L="Endpoints"},
        @{T="Config_Authentication"; L="Autenticaciones"},
        @{T="Log_ExecutionBatches"; L="Lotes"},
        @{T="Outbound_PayloadQueue"; L="Payloads en cola"}
    )
    
    foreach ($s in $stats) {
        $countCmd = $conn.CreateCommand()
        $countCmd.CommandText = "SELECT COUNT(*) FROM $($s.T)"
        try {
            $count = $countCmd.ExecuteScalar()
            Write-Host "  $($s.L): $count"
        }
        catch {}
    }
    
    $conn.Close()
    Write-Host ""
    Write-Host "[OK] Inspeccion completada"
}
catch {
    Write-Host "[ERROR] $_"
    exit 1
}
