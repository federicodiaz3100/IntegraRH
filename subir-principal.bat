@echo off
setlocal
REM ============================================================
REM  IntegraRH - LEVANTAR stack PRINCIPAL (Web + Engine)
REM  Base:    src\IntegraRH.Engine\integrarh.db  (config normal, con cifrado si aplica)
REM  Web:     https://localhost:53010   (HTTP 53011)
REM  Engine:  consola en ventana aparte
REM  Uso:     doble clic, o ejecutar desde una consola.
REM  Nota:    compila la solucion una vez y luego arranca sin rebuild
REM           (evita la carrera de dos 'dotnet run' compilando a la vez).
REM ============================================================

REM Carpeta del repo = donde esta este .bat (vive en la raiz)
set "REPO=%~dp0"
cd /d "%REPO%" || exit /b 1
where dotnet >nul 2>&1
if errorlevel 1 exit /b 1

set "DOTNET_ENVIRONMENT=Development"
set "ASPNETCORE_ENVIRONMENT=Development"
set "IntegraRH__DatabasePath=%REPO%src\IntegraRH.Engine\integrarh.db"

if not exist "%IntegraRH__DatabasePath%" (
  echo [principal] ERROR: no existe la base "%IntegraRH__DatabasePath%".
  exit /b 1
)
echo [principal] AVISO: inicia el scheduler y puede ejecutar interfaces REAL.
echo [principal] Base: "%IntegraRH__DatabasePath%"
echo [principal] Compilando proyectos...
dotnet build "%REPO%IntegraRH.sln" -c Debug
if errorlevel 1 (
  echo [principal] ERROR de compilacion. Corregir antes de levantar.
  exit /b 1
)

echo [principal] Levantando Engine (ventana nueva)...
start "IntegraRH Engine (principal)" /D "%REPO%src\IntegraRH.Engine" dotnet "%REPO%src\IntegraRH.Engine\bin\Debug\net8.0\IntegraRH.Engine.dll"
if errorlevel 1 exit /b 1

echo [principal] Levantando Web en https://localhost:53010 (ventana nueva)...
start "IntegraRH Web (principal)" /D "%REPO%src\IntegraRH.Web" dotnet "%REPO%src\IntegraRH.Web\bin\Debug\net8.0\IntegraRH.Web.dll" --urls "https://localhost:53010;http://localhost:53011"
if errorlevel 1 exit /b 1

echo.
echo [principal] Inicio solicitado. Verificar ambas consolas para confirmar el arranque.
echo [principal] Para bajarlos:  bajar-principal.bat
endlocal
exit /b 0
