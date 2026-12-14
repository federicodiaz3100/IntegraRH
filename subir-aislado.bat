@echo off
setlocal
REM ============================================================
REM  IntegraRH - LEVANTAR entorno AISLADO de prueba (Web + Engine)
REM  Ejecuta desde: C:\Proyectos\IntegraRH
REM  Levanta servicios en:
REM    - Engine: https://localhost (consola nueva)
REM    - Web:    https://localhost:53020 (consola nueva)
REM  Base de datos: .worktrees\estructuras-visma\deploy\engine-alta\IntegraRH.db
REM ============================================================

set "REPO=%~dp0.worktrees\estructuras-visma\"
cd /d "%REPO%" || exit /b 1

where dotnet >nul 2>&1
if errorlevel 1 (
  echo [aislado] ERROR: dotnet no encontrado en PATH
  exit /b 1
)

set "DOTNET_ENVIRONMENT=Development"
set "ASPNETCORE_ENVIRONMENT=Development"
set "IntegraRH__DatabasePath=%REPO%deploy\engine-alta\IntegraRH.db"
set "IntegraRH__CifradoEnReposo=false"
set "IntegraRH__SchedulerHabilitado=true"
set "IntegraRH__Entorno__Nombre=AISLADO - PRUEBA"
set "IntegraRH__Entorno__ColorAcento=#d97706"

if not exist "%REPO%deploy\engine-alta\IntegraRH.Engine.dll" (
  echo [aislado] ERROR: falta deploy\engine-alta\IntegraRH.Engine.dll
  exit /b 1
)
if not exist "%REPO%deploy\web-alta\IntegraRH.Web.dll" (
  echo [aislado] ERROR: falta deploy\web-alta\IntegraRH.Web.dll
  exit /b 1
)
if not exist "%IntegraRH__DatabasePath%" (
  echo [aislado] ERROR: no existe la base "%IntegraRH__DatabasePath%"
  exit /b 1
)

echo [aislado] Base: "%IntegraRH__DatabasePath%"
echo [aislado] Levantando Engine aislado (ventana nueva)...
start "IntegraRH Engine (aislado)" /D "%REPO%deploy\engine-alta" dotnet "%REPO%deploy\engine-alta\IntegraRH.Engine.dll"
if errorlevel 1 exit /b 1

echo [aislado] Levantando Web aislado en https://localhost:53020 (ventana nueva)...
start "IntegraRH Web (aislado)" /D "%REPO%deploy\web-alta" dotnet "%REPO%deploy\web-alta\IntegraRH.Web.dll" --urls "https://localhost:53020;http://localhost:53021"
if errorlevel 1 exit /b 1

echo.
echo [aislado] Inicio solicitado. Verificar ambas consolas para confirmar el arranque.
echo [aislado] Para bajarlos:  bajar-aislado.bat
endlocal
exit /b 0
