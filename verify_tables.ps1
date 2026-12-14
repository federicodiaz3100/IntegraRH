# Verificar si las tablas y lotes existen
$dbPath = "C:\Proyectos\IntegraRH\deploy\integrarh.db"

# Verificar con PRAGMA
$queries = @(
    'PRAGMA table_info(Log_ExecutionSteps);',
    'SELECT COUNT(*) FROM Log_ExecutionSteps WHERE LoteID IN (857, 858);',
    'SELECT DISTINCT LoteID FROM Log_ExecutionSteps WHERE LoteID IN (857, 858) LIMIT 10;',
    'SELECT COUNT(*) FROM Log_ErrorDiagnostico WHERE LoteID IN (857, 858);',
    'SELECT * FROM Log_ExecutionSteps WHERE LoteID = 857 LIMIT 1;'
)

foreach ($sql in $queries) {
    Write-Host ""
    Write-Host "SQL: $sql" -ForegroundColor Cyan
    & sqlite3 "$dbPath" "$sql"
}
