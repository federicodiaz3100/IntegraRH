<#
.SYNOPSIS
    Produce un archivo secrets.enc en formato IRSEC1 (AES-256-GCM + PBKDF2-HMAC-SHA256) compatible
    con IntegraRH.Data.Security.SecretsInjector. Utilidad del PROVEEDOR: se corre en la máquina del
    proveedor para empaquetar las credenciales que luego se inyectan (una sola vez) en el primer
    arranque de la instalación del cliente (Camino 2 del diseño de cifrado).

.DESCRIPTION
    Toma un JSON PLANO indexado por SistemaOrigen, por ejemplo:

        {
          "SAP_SF_SBX":     { "Password": "...", "ApiSecret": "..." },
          "GeoVictoria_CL": { "ClientSecret": "...", "params": { "RefreshToken": "..." } }
        }

    Lo envuelve en el sobre que espera el injector ({ "version": 1, "secrets": <json-plano> }), lo
    cifra con AES-256-GCM usando una clave derivada de la passphrase vía PBKDF2-HMAC-SHA256
    (200.000 iteraciones, 32 bytes) y escribe el binario IRSEC1:

        Offset  Campo            Bytes
        0       Magic "IRSEC1"   6
        6       Versión formato  1   (=1)
        7       Salt (PBKDF2)    16
        23      Nonce (GCM)      12
        39      Tag (GCM)        16
        55      Ciphertext       resto

    La passphrase NO se guarda en ningún lado: viaja por un canal separado hacia el operador que
    instala en el cliente, que la expone como INTEGRARH_SECRETS_PASSPHRASE durante la provisión.

.PARAMETER InputJsonPath
    Ruta al JSON plano de entrada (indexado por SistemaOrigen). Alternativa a -InputJson.

.PARAMETER InputJson
    JSON plano de entrada como string. Alternativa a -InputJsonPath.

.PARAMETER OutputPath
    Ruta de salida del secrets.enc. Default: .\secrets.enc en el directorio actual.

.PARAMETER Passphrase
    Passphrase para derivar la clave. Si no se pasa, se solicita de forma segura por consola.

.EXAMPLE
    .\make-secrets.ps1 -InputJsonPath .\creds.json -OutputPath .\secrets.enc
    (pide la passphrase de forma interactiva)

.EXAMPLE
    .\make-secrets.ps1 -InputJson '{"SAP_SF_SBX":{"Password":"p"}}' -Passphrase 'mi-passphrase-larga'

.NOTES
    Requiere PowerShell con .NET que exponga System.Security.Cryptography.AesGcm (PowerShell 7+ /
    .NET 6+). Debe correrse en una máquina con esa plataforma.
#>
[CmdletBinding(DefaultParameterSetName = 'FromFile')]
param(
    [Parameter(ParameterSetName = 'FromFile', Mandatory = $true)]
    [string]$InputJsonPath,

    [Parameter(ParameterSetName = 'FromString', Mandatory = $true)]
    [string]$InputJson,

    [string]$OutputPath = (Join-Path (Get-Location) 'secrets.enc'),

    [string]$Passphrase
)

$ErrorActionPreference = 'Stop'

# Constantes del formato IRSEC1 (deben coincidir con SecretsInjector).
$Magic           = [System.Text.Encoding]::ASCII.GetBytes('IRSEC1')  # 6 bytes
$FormatVersion   = [byte]1
$SaltLen         = 16
$NonceLen        = 12
$TagLen          = 16
$Pbkdf2Iters     = 200000
$KeyLen          = 32   # AES-256

# AesGcm es necesario (PowerShell 7+/.NET 6+).
if (-not ('System.Security.Cryptography.AesGcm' -as [type])) {
    throw "Esta plataforma no expone System.Security.Cryptography.AesGcm. Usá PowerShell 7+ (.NET 6+)."
}

# ── 1. Cargar y validar el JSON plano de entrada ──────────────────────────────────────────────────
if ($PSCmdlet.ParameterSetName -eq 'FromFile') {
    if (-not (Test-Path -LiteralPath $InputJsonPath)) {
        throw "No existe el archivo de entrada: $InputJsonPath"
    }
    $InputJson = Get-Content -LiteralPath $InputJsonPath -Raw
}

try {
    $parsed = $InputJson | ConvertFrom-Json
} catch {
    throw "El JSON de entrada no es válido: $($_.Exception.Message)"
}
if ($null -eq $parsed) {
    throw "El JSON de entrada está vacío."
}

# ── 2. Envolver en el sobre que espera el injector: { version:1, secrets:<entrada> } ───────────────
$envelope = [ordered]@{
    version = 1
    secrets = $parsed
}
$plaintextJson = $envelope | ConvertTo-Json -Depth 20 -Compress
$plaintext     = [System.Text.Encoding]::UTF8.GetBytes($plaintextJson)

# ── 3. Resolver la passphrase ──────────────────────────────────────────────────────────────────────
if ([string]::IsNullOrWhiteSpace($Passphrase)) {
    $secure = Read-Host -AsSecureString 'Passphrase para cifrar el secrets'
    $bstr   = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    try   { $Passphrase = [System.Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) }
    finally { [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
}
if ([string]::IsNullOrWhiteSpace($Passphrase)) {
    throw "La passphrase no puede estar vacía."
}
if ($Passphrase.Length -lt 12) {
    Write-Warning "La passphrase tiene menos de 12 caracteres; se recomienda una más larga."
}

# ── 4. Derivar clave (PBKDF2) y cifrar (AES-256-GCM) ───────────────────────────────────────────────
$salt  = [byte[]]::new($SaltLen)
$nonce = [byte[]]::new($NonceLen)
[System.Security.Cryptography.RandomNumberGenerator]::Fill($salt)
[System.Security.Cryptography.RandomNumberGenerator]::Fill($nonce)

$passBytes = [System.Text.Encoding]::UTF8.GetBytes($Passphrase)
$key = [System.Security.Cryptography.Rfc2898DeriveBytes]::Pbkdf2(
    $passBytes, $salt, $Pbkdf2Iters,
    [System.Security.Cryptography.HashAlgorithmName]::SHA256, $KeyLen)

$cipher = [byte[]]::new($plaintext.Length)
$tag    = [byte[]]::new($TagLen)

# El ctor AesGcm(byte[]) está obsoleto en .NET 8 (CA5401 / SYSLIB0053); usar el ctor con tagSizeInBytes.
$aes = [System.Security.Cryptography.AesGcm]::new($key, $TagLen)
try {
    $aes.Encrypt($nonce, $plaintext, $cipher, $tag)
} finally {
    $aes.Dispose()
    [Array]::Clear($key, 0, $key.Length)
    [Array]::Clear($passBytes, 0, $passBytes.Length)
    [Array]::Clear($plaintext, 0, $plaintext.Length)
}

# ── 5. Ensamblar el archivo IRSEC1 y escribirlo ────────────────────────────────────────────────────
$ms = [System.IO.MemoryStream]::new()
try {
    $ms.Write($Magic, 0, $Magic.Length)
    $ms.WriteByte($FormatVersion)
    $ms.Write($salt, 0, $salt.Length)
    $ms.Write($nonce, 0, $nonce.Length)
    $ms.Write($tag, 0, $tag.Length)
    $ms.Write($cipher, 0, $cipher.Length)
    [System.IO.File]::WriteAllBytes($OutputPath, $ms.ToArray())
} finally {
    $ms.Dispose()
}

Write-Host "secrets.enc generado en: $OutputPath ($((Get-Item -LiteralPath $OutputPath).Length) bytes)."
Write-Host "Entregá la passphrase por un canal SEPARADO; el instalador la expone como INTEGRARH_SECRETS_PASSPHRASE."
