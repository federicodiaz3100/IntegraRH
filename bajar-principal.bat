@echo off
setlocal
REM ============================================================
REM  IntegraRH - BAJAR stack PRINCIPAL (Web + Engine)
REM  Detiene SOLO los procesos cuya linea de comando apunta a
REM  src\IntegraRH.Engine / src\IntegraRH.Web  (no toca el entorno aislado
REM  ni otros dotnet).
REM ============================================================

REM Uso sin parada: bajar-principal.bat -SoloConsultar o -WhatIf
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\detener-instancia.ps1" -Entorno principal %*
set "RESULTADO=%ERRORLEVEL%"
endlocal & exit /b %RESULTADO%
