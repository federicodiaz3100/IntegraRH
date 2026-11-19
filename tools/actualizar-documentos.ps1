# Regenera Word desde Markdown y verifica texto/tablas/código antes de reemplazarlo.
# No modifica fuentes ni elimina archivos. Requiere Pandoc 3.x instalado localmente.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string[]]$Fuentes,
    [string]$Pandoc = 'pandoc',
    [string]$Referencia,
    [switch]$SoloVerificar
)
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$utf8 = New-Object System.Text.UTF8Encoding($false)
[Console]::OutputEncoding = $utf8
$OutputEncoding = $utf8
$tituloIndice = ([string][char]0x00CD) + 'ndice'
if ('Índice' -cne $tituloIndice) { throw 'Guarde este script como UTF-8 con BOM para Windows PowerShell.' }

function RutaFuente([string]$ruta) {
    if (-not [IO.Path]::IsPathRooted($ruta)) { $ruta = Join-Path $repo $ruta }
    $ruta = [IO.Path]::GetFullPath($ruta)
    if (-not $ruta.StartsWith($repo + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
        [IO.Path]::GetExtension($ruta) -ne '.md' -or -not [IO.File]::Exists($ruta)) {
        throw "Fuente Markdown inexistente o fuera del repositorio: $ruta"
    }
    return $ruta
}
function EjecutarPandoc([string[]]$Argumentos) {
    $salida = & $Pandoc @Argumentos
    if ($LASTEXITCODE -ne 0) { throw "Pandoc falló (código $LASTEXITCODE). No se reemplaza el Word." }
    return ($salida -join "`n")
}
function Normalizar([string]$texto) {
    return [regex]::Replace($texto.Normalize(), '[^\p{L}\p{Nd}]', '')
}
function Verificar([string]$md, [string]$word) {
    $textoMd = EjecutarPandoc @($md, '-f', 'gfm', '-t', 'plain', '--wrap=none')
    $textoWord = EjecutarPandoc @($word, '-f', 'docx', '-t', 'plain', '--wrap=none')
    $patronIndice = '\A\s*' + [regex]::Escape($tituloIndice) + '(?:\r?\n|$)\s*'
    if (-not [regex]::IsMatch($textoWord, $patronIndice)) {
        throw "El Word no contiene el título de índice esperado: $word"
    }
    $textoWord = [regex]::Replace($textoWord, $patronIndice, '')
    $normalMd = Normalizar $textoMd
    $normalWord = Normalizar $textoWord
    if ($normalMd -cne $normalWord) {
        $indice = 0
        while ($indice -lt [Math]::Min($normalMd.Length, $normalWord.Length) -and $normalMd[$indice] -ceq $normalWord[$indice]) { $indice++ }
        throw "Texto Markdown/Word distinto en carácter normalizado $indice`: $md. Candidato: $word"
    }
    $astMd = EjecutarPandoc @($md, '-f', 'gfm', '-t', 'json')
    $astWord = EjecutarPandoc @($word, '-f', 'docx', '-t', 'json')
    foreach ($tipo in @('Table', 'CodeBlock')) {
        $patron = '"t"\s*:\s*"' + $tipo + '"'
        if ([regex]::Matches($astMd, $patron).Count -ne [regex]::Matches($astWord, $patron).Count) {
            throw "Estructura $tipo distinta: $md"
        }
    }
    Write-Host "Paridad de texto, tablas y código OK: $([IO.Path]::GetFileName($word))"
}

if (-not (Get-Command $Pandoc -ErrorAction SilentlyContinue)) {
    throw 'Pandoc no está disponible; indique -Pandoc con la ruta del ejecutable.'
}
if ($Referencia) { $Referencia = (Resolve-Path $Referencia).Path }
foreach ($fuente in $Fuentes) {
    $md = RutaFuente $fuente
    $word = [IO.Path]::ChangeExtension($md, '.docx')
    if ($SoloVerificar) { Verificar $md $word; continue }
    $marca = Get-Date -Format 'yyyyMMdd-HHmmssfff'
    $candidato = [IO.Path]::ChangeExtension($md, ".revision-$marca.docx")
    $argumentos = @($md, '-f', 'gfm', '-o', $candidato, '--toc', '--toc-depth=2', '-M', 'lang=es', '-M', "toc-title=$tituloIndice", '--fail-if-warnings')
    $plantilla = $Referencia
    if (-not $plantilla -and [IO.File]::Exists($word)) { $plantilla = $word }
    if ($plantilla) { $argumentos += "--reference-doc=$plantilla" }
    $null = EjecutarPandoc $argumentos
    Verificar $md $candidato
    if ([IO.File]::Exists($word)) { [IO.File]::Copy($word, "$word.$marca.bak", $false) }
    try {
        [IO.File]::Copy($candidato, $word, $true)
        Verificar $md $word
    } catch {
        Write-Warning "No se pudo actualizar $word. La revisión validada está en $candidato. Cierre el documento y reintente."
        throw
    }
}
