param([switch]$Aplicar, [switch]$Detener, [switch]$ConservarParametrosInactivos)
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$db = Join-Path $repo 'deploy\engine-alta\integrarh-alta-test.db'
$sqlite = Join-Path $repo 'sqlite3.exe'
$utf8 = New-Object System.Text.UTF8Encoding($false)

function Sql([string]$texto, [switch]$Lectura) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $sqlite
    $modo = if ($Lectura) { '-readonly' } else { '' }
    $psi.Arguments = "$modo -batch -bail -json `"$db`""
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = $utf8
    $psi.StandardErrorEncoding = $utf8
    $p = [Diagnostics.Process]::Start($psi)
    $salida = $p.StandardOutput.ReadToEndAsync()
    $errorSql = $p.StandardError.ReadToEndAsync()
    $bytes = $utf8.GetBytes($texto + "`n")
    $p.StandardInput.BaseStream.Write($bytes, 0, $bytes.Length)
    $p.StandardInput.BaseStream.Flush()
    $p.StandardInput.Close()
    $p.WaitForExit()
    $resultado = $salida.GetAwaiter().GetResult()
    $detalle = $errorSql.GetAwaiter().GetResult()
    if ($p.ExitCode -ne 0) { throw "SQLite: $detalle" }
    return $resultado
}

if (!(Test-Path -LiteralPath $db)) { throw 'No existe la base aislada esperada.' }
$procesos = @(Get-CimInstance Win32_Process | Where-Object {
    $_.CommandLine -and ($_.Name -eq 'dotnet.exe' -or $_.Name -like 'IntegraRH.*.exe') -and
    ($_.CommandLine.Contains((Join-Path $repo 'deploy\engine-alta')) -or $_.CommandLine.Contains((Join-Path $repo 'deploy\web-alta')))
})
$pendientes = if ($ConservarParametrosInactivos) { 'EsActivo=1 AND ParametrosEjecucion IS NOT NULL' } else { 'ParametrosEjecucion IS NOT NULL' }
$riesgo = Sql @"
SELECT
 (SELECT COUNT(*) FROM Log_ExecutionBatches WHERE Estado='EN_PROCESO') AS Corridas,
 (SELECT COUNT(*) FROM Config_Interfaces WHERE EjecutandoPor IS NOT NULL OR LeaseHasta IS NOT NULL OR ($pendientes)) AS ReservasOPedidos,
 (SELECT COUNT(*) FROM Config_Interfaces WHERE EsActivo=1 AND
 (ProximaEjecucion IS NULL OR datetime(ProximaEjecucion)<=datetime('now','+30 minutes'))) AS AgendaVencidaOInminente;
"@ -Lectura | ConvertFrom-Json
if ($riesgo.Corridas -or $riesgo.ReservasOPedidos -or $riesgo.AgendaVencidaOInminente) {
    throw 'Hay trabajo activo, pedido pendiente o agenda vencida/inminente. Coordinar ventana; no se modifica programación.'
}
if ($Detener) {
    if ($Aplicar) { throw 'La parada y la aplicación deben ejecutarse por separado.' }
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class ConsolaValidacionIF16 {
    [DllImport("kernel32.dll", SetLastError=true)] public static extern bool FreeConsole();
    [DllImport("kernel32.dll", SetLastError=true)] public static extern bool AttachConsole(uint id);
    [DllImport("kernel32.dll", SetLastError=true)] public static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
    [DllImport("kernel32.dll", SetLastError=true)] public static extern bool GenerateConsoleCtrlEvent(uint evento, uint grupo);
}
'@
    foreach ($proceso in ($procesos | Sort-Object CommandLine)) {
        $actual = Get-CimInstance Win32_Process -Filter "ProcessId=$($proceso.ProcessId)"
        if (!$actual) { continue }
        if ($actual.CommandLine -cne $proceso.CommandLine) { throw 'Cambió la identidad del proceso. No se detiene.' }
        $p = Get-Process -Id $proceso.ProcessId
        [ConsolaValidacionIF16]::FreeConsole() | Out-Null
        if (![ConsolaValidacionIF16]::AttachConsole($proceso.ProcessId)) { throw 'No se pudo adjuntar a la consola aislada. No se fuerza el cierre.' }
        try {
            [ConsolaValidacionIF16]::SetConsoleCtrlHandler([IntPtr]::Zero, $true) | Out-Null
            if (![ConsolaValidacionIF16]::GenerateConsoleCtrlEvent(0,0)) { throw 'No se pudo enviar Ctrl+C.' }
            if (!$p.WaitForExit(30000)) { throw 'El proceso no cerró en 30 segundos. No se fuerza el cierre.' }
        } finally {
            [ConsolaValidacionIF16]::FreeConsole() | Out-Null
        }
        Write-Output "Cierre controlado confirmado: PID $($proceso.ProcessId)."
    }
    return
}
if (!$Aplicar) {
    Write-Output "Preflight: sin trabajo activo ni agenda inminente; procesos aislados: $($procesos.Count). Base sin cambios."
    return
}
if ($procesos.Count -ne 0) { throw 'Detener Engine y Web aislados antes de aplicar.' }

# Respaldo consistente vía SQLite; no se copian archivos WAL sueltos.
$carpeta = Join-Path $repo ('buildcheck\validacion-if16-' + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff'))
[IO.Directory]::CreateDirectory($carpeta) | Out-Null
$respaldo = (Join-Path $carpeta 'integrarh-alta-test.db').Replace('\','/')
Sql ".backup '$($respaldo.Replace("'", "''"))'" | Out-Null
$antes = Sql 'SELECT PayloadJSON,Intentos,HTTP_StatusCode,RespuestaDestino,DetalleError,FechaEnvio FROM Outbound_PayloadQueue WHERE OutboundID=1152;' -Lectura
$agendaAntes = Sql 'SELECT * FROM Config_Interfaces ORDER BY InterfaceID;' -Lectura

$columnas = @(
    @('Config_TransformMappings','EsObligatorio','INTEGER NOT NULL DEFAULT 0'),
    @('Config_InterfaceSteps','RequiereReconciliacionID','INTEGER NULL'),
    @('Config_ReconciliacionCampos','Normalizacion','TEXT NULL'),
    @('Outbound_PayloadQueue','MotivoBloqueo','TEXT NULL'),
    @('Outbound_PayloadQueue','FechaBloqueo','TEXT NULL'),
    @('Log_ExecutionSteps','BloqueosValidacion','INTEGER NULL')
)
$ddl = @()
foreach ($c in $columnas) {
    $nombres = Sql "SELECT name FROM pragma_table_info('$($c[0])');" -Lectura | ConvertFrom-Json
    if ($nombres.name -notcontains $c[1]) { $ddl += "ALTER TABLE $($c[0]) ADD COLUMN $($c[1]) $($c[2]);" }
}
$ddl += @'
CREATE TABLE IF NOT EXISTS Log_OutboundDespachos (
 DespachoID INTEGER PRIMARY KEY AUTOINCREMENT, LoteID_Ejecucion INTEGER NOT NULL, StepID INTEGER NULL,
 OutboundID INTEGER NOT NULL, LoteID_Origen INTEGER NOT NULL, EndpointID_Destino INTEGER NOT NULL,
 FechaInicio TEXT NOT NULL, FechaFin TEXT NULL, Resultado TEXT NOT NULL DEFAULT 'INICIADO',
 HTTP_StatusCode INTEGER NULL, Detalle TEXT NULL);
CREATE INDEX IF NOT EXISTS IX_Despachos_Lote ON Log_OutboundDespachos(LoteID_Ejecucion,StepID);
'@
$config = [IO.File]::ReadAllText((Join-Path $repo 'database\migrate_if16_validacion.sql'), $utf8)
# Las guardas fallan con ROLLBACK; -bail impide continuar tras un error.
Sql ("BEGIN IMMEDIATE;`n" + ($ddl -join "`n") + "`n" + $config + "`nCOMMIT;") | Out-Null
$despues = Sql 'SELECT PayloadJSON,Intentos,HTTP_StatusCode,RespuestaDestino,DetalleError,FechaEnvio FROM Outbound_PayloadQueue WHERE OutboundID=1152;' -Lectura
$agendaDespues = Sql 'SELECT * FROM Config_Interfaces ORDER BY InterfaceID;' -Lectura
if ($antes -cne $despues -or $agendaAntes -cne $agendaDespues) { throw "La comprobación posterior difiere. No reiniciar. Respaldo: $respaldo" }
Write-Output "Aplicado: validación IF16 y bloqueo 1152. Historial HTTP, payload, intentos y agenda preservados. Respaldo: $respaldo"
Sql 'SELECT Estado,Intentos,HTTP_StatusCode,MotivoBloqueo,FechaBloqueo FROM Outbound_PayloadQueue WHERE OutboundID=1152;' -Lectura
