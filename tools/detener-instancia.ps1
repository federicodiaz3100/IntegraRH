# Parada local explícita. -SoloConsultar y -WhatIf no detienen procesos.
# Solo reconoce DLLs con ruta absoluta o apphosts de ESTA copia del repositorio.
[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'High')]
param(
    [ValidateSet('aislado', 'principal')][string]$Entorno = 'aislado',
    [switch]$SoloConsultar
)

function Get-DllsInstancia {
    param([string]$Repo, [string]$Entorno)
    if ($Entorno -eq 'aislado') {
        Join-Path $Repo 'deploy\engine-alta\IntegraRH.Engine.dll'
        Join-Path $Repo 'deploy\web-alta\IntegraRH.Web.dll'
    } elseif ($Entorno -eq 'principal') {
        Join-Path $Repo 'src\IntegraRH.Engine\bin\Debug\net8.0\IntegraRH.Engine.dll'
        Join-Path $Repo 'src\IntegraRH.Web\bin\Debug\net8.0\IntegraRH.Web.dll'
    } else {
        throw 'Entorno no admitido.'
    }
}

function Test-ProcesoInstancia {
    param($Proceso, [string[]]$Dlls)
    if ($Proceso.Name -ieq 'dotnet.exe') {
        $tokens = @([regex]::Matches([string]$Proceso.CommandLine, '"[^"]*"|\S+'))
        if ($tokens.Count -lt 2) { return $false }
        # Solo el argumento de aplicación; una ruta mencionada como dato no acredita identidad.
        $ruta = $tokens[1].Value.Trim('"').Replace('/', '\')
        return $Dlls -icontains $ruta
    }
    if ($Proceso.Name -in @('IntegraRH.Engine.exe', 'IntegraRH.Web.exe')) {
        $ruta = ([string]$Proceso.ExecutablePath).Replace('/', '\')
        return @($Dlls | ForEach-Object { [IO.Path]::ChangeExtension($_, '.exe') }) -icontains $ruta
    }
    return $false
}

function Stop-InstanciaLocal {
    [CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'High')]
    param([string]$Repo, [string]$Entorno, [switch]$SoloConsultar)

    $dlls = @(Get-DllsInstancia -Repo $Repo -Entorno $Entorno)
    $procesos = @(Get-CimInstance Win32_Process -ErrorAction Stop |
        Where-Object { Test-ProcesoInstancia -Proceso $_ -Dlls $dlls })
    if ($procesos.Count -eq 0) {
        Write-Host "[$Entorno] No hay procesos identificables mediante rutas absolutas de este repositorio."
        return
    }
    foreach ($proceso in $procesos) {
        if ($SoloConsultar) {
            [pscustomobject]@{ Entorno = $Entorno; ProcessId = $proceso.ProcessId; Nombre = $proceso.Name }
            continue
        }
        if (-not $PSCmdlet.ShouldProcess("$Entorno, PID $($proceso.ProcessId)", 'Detener por la fuerza; puede interrumpir una ejecución')) {
            continue
        }
        # Revalidación después de la confirmación: no reutilizar un PID de otro proceso.
        $actual = Get-CimInstance Win32_Process -Filter "ProcessId=$($proceso.ProcessId)" -ErrorAction Stop
        if (-not $actual) { continue }
        if ($actual.CreationDate -ne $proceso.CreationDate -or
            $actual.CommandLine -cne $proceso.CommandLine -or
            -not (Test-ProcesoInstancia -Proceso $actual -Dlls $dlls)) {
            throw "Cambió la identidad del PID $($proceso.ProcessId); no se detuvo."
        }
        $handle = Get-Process -Id $actual.ProcessId -ErrorAction Stop
        try {
            if ([Math]::Abs(($handle.StartTime - $actual.CreationDate).TotalMilliseconds) -ge 1) {
                throw "Cambió la fecha de inicio del PID $($actual.ProcessId); no se detuvo."
            }
            Stop-Process -InputObject $handle -Force -ErrorAction Stop
            Wait-Process -InputObject $handle -Timeout 15 -ErrorAction Stop
            Write-Host "[$Entorno] Detenido PID $($actual.ProcessId)."
        } finally {
            $handle.Dispose()
        }
    }
}

# Dot-sourcing solo carga funciones para las pruebas; no consulta ni detiene procesos.
if ($MyInvocation.InvocationName -ne '.') {
    $ErrorActionPreference = 'Stop'
    try {
        $repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
        Stop-InstanciaLocal -Repo $repo -Entorno $Entorno -SoloConsultar:$SoloConsultar
    } catch {
        Write-Error $_ -ErrorAction Continue
        exit 1
    }
}
