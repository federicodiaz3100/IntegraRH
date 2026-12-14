# Verificar schema de Log_ExecutionSteps y lotes 857, 858
using namespace System.Data.SQLite;

$dbPath = "C:\Proyectos\IntegraRH\deploy\integrarh.db"
$connStr = "Data Source=$dbPath;Version=3;"

$conn = New-Object SQLiteConnection($connStr)
$conn.Open()

Write-Host "=== SCHEMA: Log_ExecutionSteps ===" -ForegroundColor Green
$cmd = $conn.CreateCommand()
$cmd.CommandText = "PRAGMA table_info(Log_ExecutionSteps);"
$reader = $cmd.ExecuteReader()
while ($reader.Read()) {
    Write-Host "  Col: $($reader[1]) | Type: $($reader[2])"
}
$reader.Close()

Write-Host ""
Write-Host "=== LOTES 857, 858 EN Log_ExecutionSteps ===" -ForegroundColor Green
$cmd = $conn.CreateCommand()
$cmd.CommandText = "SELECT COUNT(*) as cnt FROM Log_ExecutionSteps WHERE LoteID IN (857, 858);"
$cnt = $cmd.ExecuteScalar()
Write-Host "  Total registros: $cnt"

Write-Host ""
Write-Host "=== ESTADOS EN Log_ExecutionSteps PARA LOTES 857, 858 ===" -ForegroundColor Green
$cmd = $conn.CreateCommand()
# Intentar con columna 'Estado' primero
$cmd.CommandText = "SELECT DISTINCT LoteID, Estado FROM Log_ExecutionSteps WHERE LoteID IN (857, 858) LIMIT 10;"
try {
    $reader = $cmd.ExecuteReader()
    while ($reader.Read()) {
        Write-Host "  LoteID: $($reader[0]) | Estado: $($reader[1])"
    }
    $reader.Close()
} catch {
    Write-Host "  Error con columna 'Estado': $($_.Exception.Message)" -ForegroundColor Yellow
    Write-Host "  Intentando con 'EstadoPaso'..." -ForegroundColor Yellow
    $cmd.CommandText = "SELECT DISTINCT LoteID, EstadoPaso FROM Log_ExecutionSteps WHERE LoteID IN (857, 858) LIMIT 10;"
    $reader = $cmd.ExecuteReader()
    while ($reader.Read()) {
        Write-Host "  LoteID: $($reader[0]) | EstadoPaso: $($reader[1])"
    }
    $reader.Close()
}

Write-Host ""
Write-Host "=== SCHEMA: Log_BatchExecution ===" -ForegroundColor Green
$cmd = $conn.CreateCommand()
$cmd.CommandText = "PRAGMA table_info(Log_BatchExecution);"
try {
    $reader = $cmd.ExecuteReader()
    while ($reader.Read()) {
        Write-Host "  Col: $($reader[1]) | Type: $($reader[2])"
    }
    $reader.Close()
} catch {
    Write-Host "  Tabla no encontrada: $($_.Exception.Message)" -ForegroundColor Yellow
}

Write-Host ""
Write-Host "=== LOTES 857, 858 EN Log_ErrorDiagnostico ===" -ForegroundColor Green
$cmd = $conn.CreateCommand()
$cmd.CommandText = "SELECT COUNT(*) as cnt FROM Log_ErrorDiagnostico WHERE LoteID IN (857, 858);"
$cnt = $cmd.ExecuteScalar()
Write-Host "  Total registros: $cnt"

$conn.Close()
