# Pruebas sin hosts, bases ni procesos reales. Ejecutar con powershell.exe -File.
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$scriptPath = Join-Path $repo 'tools\detener-instancia.ps1'
$tokens = $null
$errores = $null
$null = [Management.Automation.Language.Parser]::ParseFile($scriptPath, [ref]$tokens, [ref]$errores)
if ($errores.Count -gt 0) { throw ($errores | Out-String) }
. $scriptPath

$script:comprobaciones = 0
function Assert-Local([bool]$Condicion, [string]$Mensaje) {
    if (-not $Condicion) { throw $Mensaje }
    $script:comprobaciones++
}
function New-Proceso([string]$Name, [string]$CommandLine, [string]$ExecutablePath = '') {
    [pscustomobject]@{
        Name = $Name; CommandLine = $CommandLine; ExecutablePath = $ExecutablePath
        ProcessId = 123; CreationDate = [datetime]'2026-01-01'
    }
}

# Raíz ficticia con espacios y caracteres de regex, distinta de la instalación real.
$raiz = 'C:\Pruebas\Integra RH [local]'
foreach ($entorno in @('aislado', 'principal')) {
    $dlls = @(Get-DllsInstancia -Repo $raiz -Entorno $entorno)
    foreach ($dll in $dlls) {
        $casos = @(
            @{ Proceso = (New-Proceso 'dotnet.exe' "dotnet `"$dll`""); Esperado = $true },
            @{ Proceso = (New-Proceso 'dotnet.exe' "`"C:\Program Files\dotnet\dotnet.exe`" `"$dll`" --urls http://localhost:1"); Esperado = $true },
            @{ Proceso = (New-Proceso 'dotnet.exe' ('dotnet "' + $dll.ToUpperInvariant().Replace('\', '/') + '"')); Esperado = $true },
            @{ Proceso = (New-Proceso 'dotnet.exe' ('dotnet "' + $dll.Replace('[local]', '[otra]') + '"')); Esperado = $false },
            @{ Proceso = (New-Proceso 'dotnet.exe' ('dotnet "' + $dll.Replace('[local]', '[local]-copia') + '"')); Esperado = $false },
            @{ Proceso = (New-Proceso 'dotnet.exe' "dotnet `"$dll.bak`""); Esperado = $false },
            @{ Proceso = (New-Proceso 'dotnet.exe' "dotnet otra.dll --dato `"$dll`""); Esperado = $false },
            @{ Proceso = (New-Proceso 'dotnet.exe' ('dotnet "' + $dll.Substring($raiz.Length + 1) + '"')); Esperado = $false },
            @{ Proceso = (New-Proceso 'dotnet.exe' ''); Esperado = $false },
            @{ Proceso = (New-Proceso 'otro.exe' "dotnet `"$dll`""); Esperado = $false },
            @{ Proceso = (New-Proceso ([IO.Path]::GetFileNameWithoutExtension($dll) + '.exe') '' ([IO.Path]::ChangeExtension($dll, '.exe'))); Esperado = $true },
            @{ Proceso = (New-Proceso ([IO.Path]::GetFileNameWithoutExtension($dll) + '.exe') '' 'C:\otra\aplicacion.exe'); Esperado = $false }
        )
        foreach ($caso in $casos) {
            Assert-Local ((Test-ProcesoInstancia $caso.Proceso $dlls) -eq $caso.Esperado) 'Identificación incorrecta de proceso.'
        }
        $otroEntorno = if ($entorno -eq 'aislado') { 'principal' } else { 'aislado' }
        Assert-Local (-not (Test-ProcesoInstancia (New-Proceso 'dotnet.exe' "dotnet `"$dll`"") @(Get-DllsInstancia $raiz $otroEntorno))) 'Se mezclaron entornos.'
    }
}

# Los dobles impiden toda interacción con procesos del equipo, aun ante regresiones.
$estadoProcesos = @{ Listado = @(); Actual = $null; Intentos = 0 }
$estadoProcesos.Listado = @(New-Proceso 'dotnet.exe' ('dotnet "' + @(Get-DllsInstancia $raiz 'aislado')[0] + '"'))
$estadoProcesos.Actual = $estadoProcesos.Listado[0]
$estadoProcesos.Intentos = 0
function Get-CimInstance { param($ClassName, $Filter, $ErrorAction)
    if ($Filter) { return $estadoProcesos.Actual }
    return $estadoProcesos.Listado
}
function Get-Process { throw 'No se permite consultar procesos reales en estas pruebas.' }
function Stop-Process { $estadoProcesos.Intentos++; throw 'No se permite detener procesos en estas pruebas.' }
function Wait-Process { throw 'No se permite esperar procesos reales en estas pruebas.' }

$consulta = @(Stop-InstanciaLocal $raiz 'aislado' -SoloConsultar)
Assert-Local ($consulta.Count -eq 1 -and $consulta[0].ProcessId -eq 123) 'Consulta incorrecta.'
Stop-InstanciaLocal $raiz 'aislado' -WhatIf
Assert-Local ($estadoProcesos.Intentos -eq 0) 'WhatIf intentó detener un proceso.'
$estadoProcesos.Actual = New-Proceso 'dotnet.exe' 'dotnet C:\otra.dll'
$fallo = $false
try { Stop-InstanciaLocal $raiz 'aislado' -Confirm:$false } catch { $fallo = $_.Exception.Message -like '*identidad*' }
Assert-Local $fallo 'No rechazó un PID cuya identidad cambió.'
$estadoProcesos.Actual = New-Proceso $estadoProcesos.Listado[0].Name $estadoProcesos.Listado[0].CommandLine
$estadoProcesos.Actual.CreationDate = [datetime]'2026-01-02'
$fallo = $false
try { Stop-InstanciaLocal $raiz 'aislado' -Confirm:$false } catch { $fallo = $_.Exception.Message -like '*identidad*' }
Assert-Local $fallo 'No rechazó un PID reutilizado con igual comando.'
$estadoProcesos.Actual = $null
Stop-InstanciaLocal $raiz 'aislado' -Confirm:$false
Assert-Local ($estadoProcesos.Intentos -eq 0) 'Intentó detener un proceso que ya terminó.'
$estadoProcesos.Listado = @()
Stop-InstanciaLocal $raiz 'aislado' -Confirm:$false
Assert-Local ($estadoProcesos.Intentos -eq 0) 'Intentó detener sin coincidencias.'
$estadoProcesos.Listado = @(New-Proceso 'dotnet.exe' ('dotnet "' + @(Get-DllsInstancia $repo 'aislado')[0] + '"'))
& $scriptPath -Entorno aislado -WhatIf
Assert-Local ($estadoProcesos.Intentos -eq 0) 'El punto de entrada no propagó WhatIf.'
$consulta = @(& $scriptPath -Entorno aislado -SoloConsultar)
Assert-Local ($consulta.Count -eq 1 -and $estadoProcesos.Intentos -eq 0) 'El punto de entrada no propagó SoloConsultar.'
function Get-CimInstance { throw 'Fallo de consulta simulado.' }
$fallo = $false
try { Stop-InstanciaLocal $raiz 'aislado' -Confirm:$false } catch { $fallo = $_.Exception.Message -eq 'Fallo de consulta simulado.' }
Assert-Local $fallo 'Se ocultó un fallo al consultar procesos.'

# Verificación estática de los accesos .bat; nunca se ejecutan desde las pruebas.
foreach ($entorno in @('aislado', 'principal')) {
    $subir = [IO.File]::ReadAllText((Join-Path $repo "subir-$entorno.bat"))
    $primero = $subir.IndexOf('start "')
    $guardaBase = $subir.IndexOf('if not exist "%IntegraRH__DatabasePath%"')
    Assert-Local ($guardaBase -ge 0 -and $primero -gt $guardaBase) 'Falta validar la base antes del arranque.'
    Assert-Local ($subir -notmatch 'dotnet run --no-build') 'El arranque debe identificar la DLL por ruta absoluta.'
    Assert-Local ($subir.Contains('puede ejecutar interfaces REAL')) 'Falta advertencia de operación real.'
    if ($entorno -eq 'aislado') {
        $guardaWeb = $subir.IndexOf('if not exist "%REPO%deploy\web-alta\IntegraRH.Web.dll"')
        Assert-Local ($guardaWeb -ge 0 -and $primero -gt $guardaWeb) 'Falta preflight de Web.'
    }
    $bajar = [IO.File]::ReadAllText((Join-Path $repo "bajar-$entorno.bat"))
    Assert-Local ($bajar.Contains('tools\detener-instancia.ps1') -and $bajar.Contains("-Entorno $entorno")) 'Parada no centralizada.'
    Assert-Local ($bajar.Contains('exit /b %RESULTADO%')) 'La parada no propaga errores.'
}
Write-Host "OK: $script:comprobaciones comprobaciones; sin hosts, bases ni procesos reales."
