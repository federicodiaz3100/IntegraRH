# export_to_sqlite.ps1
# Exporta la configuracion desde INTEGRARH_DEV (SQL Server) hacia integrarh-dev.db (SQLite)
# Requiere: sqlite3.exe en PATH o en C:\sqlite\

param(
    [string]$SqlServer   = ".",
    [string]$SqlDatabase = "INTEGRARH_DEV",
    [string]$DbPath      = "c:\Scripts\Kiro\IntegraRH\src\IntegraRH.Engine\integrarh-dev.db"
)

[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

# Buscar sqlite3.exe
$sqlite3 = Get-Command sqlite3 -ErrorAction SilentlyContinue
if (-not $sqlite3) {
    $sqlite3 = Get-Command "C:\sqlite\sqlite3.exe" -ErrorAction SilentlyContinue
}
if (-not $sqlite3) {
    Write-Error "sqlite3.exe no encontrado. Descargalo desde https://sqlite.org/download.html y agrega su carpeta al PATH."
    exit 1
}

Write-Host "Usando sqlite3: $($sqlite3.Source)"
Write-Host "Destino: $DbPath"

# Eliminar .db anterior si existe
if (Test-Path $DbPath) { Remove-Item $DbPath -Force }

# Crear schema
$schema = Get-Content "c:\Scripts\Kiro\IntegraRH\database\schema_sqlite.sql" -Raw
$schema | & $sqlite3.Source $DbPath
Write-Host "Schema creado."

# Conectar a SQL Server y exportar datos
$conn = New-Object System.Data.SqlClient.SqlConnection(
    "Server=$SqlServer;Database=$SqlDatabase;Integrated Security=true;")
$conn.Open()

function Export-Table {
    param([string]$Table, [string]$Columns)
    $cmd = $conn.CreateCommand()
    $cmd.CommandText = "SELECT $Columns FROM $Table"
    $da  = New-Object System.Data.SqlClient.SqlDataAdapter($cmd)
    $ds  = New-Object System.Data.DataSet
    $da.Fill($ds) | Out-Null
    return $ds.Tables[0]
}

function Escape-Sql([string]$v) {
    if ($v -eq $null -or $v -eq [DBNull]::Value) { return "NULL" }
    return "'" + $v.ToString().Replace("'","''") + "'"
}

# Tablas a exportar con sus columnas
$exports = @{
    "Config_Authentication" = @{
        cols = "AuthID,SistemaOrigen,TipoAuth,AuthURL,MetodoHTTP,ApiKey,ApiSecret,Username,Password,CompanyId,ClientId,OAuthGrantType,JSON_Path_Token,TokenActual,FechaExpiracionToken,EsActivo"
    }
    "Config_AuthParams" = @{
        cols = "AuthParamID,AuthID,ParamNombre,ParamValor,EsSensible,EsActivo"
    }
    "Config_Endpoints" = @{
        cols = "EndpointID,SistemaOrigen,AuthID,NombreEndpoint,URL_Base,RutaEndpoint,MetodoHTTP,TablaStagingDestino,TipoBody,BodyTemplate,TenantCode,SoportaPaginacion,TipoPaginacion,JSONPath_PaginaActual,JSONPath_TotalPaginas,JSONPath_TotalRegistros,JSONPath_EsUltimaPagina,JSONPath_CursorSiguiente,NombreParamPagina,NombreParamTamano,TamanoPagina,JSONPath_NodosDatos,PaginaInicial,EsActivo"
    }
    "Config_EndpointHeaders" = @{
        cols = "HeaderID,EndpointID,HeaderNombre,HeaderValor,EsDinamico,EsActivo"
    }
    "Config_EndpointParams" = @{
        cols = "ParamID,EndpointID,NombreParametro,ValorParametro,EsDinamico,EsActivo"
    }
    "Config_FieldMappings" = @{
        cols = "MappingID,EndpointID,JSON_Path,ColumnaStaging,TipoDato,NombreCampoDestino,EsActivo"
    }
    "Config_Interfaces" = @{
        cols = "InterfaceID,NombreInterface,Descripcion,TipoUnidadTiempo,IntervaloTiempo,EsActivo"
    }
    "Config_InterfaceSteps" = @{
        cols = "StepID,InterfaceID,OrdenPaso,TipoPaso,EndpointID_Inbound,EndpointID_Outbound,TransformHandler,EsActivo"
    }
}

$insertLines = @()
$insertLines += "PRAGMA foreign_keys = OFF;"
$insertLines += "BEGIN TRANSACTION;"

foreach ($table in $exports.Keys) {
    $info = $exports[$table]
    $rows = Export-Table -Table $table -Columns $info.cols
    $colList = $info.cols

    Write-Host "Exportando $table ($($rows.Rows.Count) filas)..."

    foreach ($row in $rows.Rows) {
        $vals = $info.cols.Split(',') | ForEach-Object {
            $col = $_.Trim()
            $v   = $row[$col]
            if ($v -eq $null -or $v -is [DBNull]) { "NULL" }
            elseif ($v -is [bool])   { if ($v) { "1" } else { "0" } }
            elseif ($v -is [int] -or $v -is [long] -or $v -is [double]) { $v.ToString() }
            elseif ($v -is [DateTime]) { "'" + $v.ToString("yyyy-MM-dd HH:mm:ss") + "'" }
            else { "'" + $v.ToString().Replace("'","''") + "'" }
        }
        $insertLines += "INSERT OR IGNORE INTO $table ($colList) VALUES ($($vals -join ','));"
    }
}

$insertLines += "COMMIT;"
$insertLines += "PRAGMA foreign_keys = ON;"

# Escribir a archivo temporal y ejecutar con sqlite3
$sqlFile = [System.IO.Path]::GetTempFileName() + ".sql"
$insertLines | Set-Content $sqlFile -Encoding UTF8
& $sqlite3.Source $DbPath ".read $sqlFile"
Remove-Item $sqlFile -Force

$conn.Close()

# Verificacion
Write-Host ""
Write-Host "=== Verificacion del .db exportado ==="
$verify = @(
    "SELECT 'Auth' AS T, COUNT(*) AS N FROM Config_Authentication",
    "SELECT 'Endpoints' AS T, COUNT(*) AS N FROM Config_Endpoints",
    "SELECT 'Interfaces' AS T, COUNT(*) AS N FROM Config_Interfaces",
    "SELECT 'FieldMappings' AS T, COUNT(*) AS N FROM Config_FieldMappings"
)
foreach ($q in $verify) {
    $out = & $sqlite3.Source $DbPath $q
    Write-Host "  $out"
}

Write-Host ""
Write-Host "Exportacion completa: $DbPath"
