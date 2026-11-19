@echo off
setlocal
REM ============================================================
REM  IntegraRH - BAJAR entorno AISLADO (Web + Engine)
REM  Detiene SOLO los procesos cuya linea de comando apunta a
REM  deploy\engine-alta o deploy\web-alta  (no toca el stack principal
REM  ni otros dotnet).
REM ============================================================

REM Uso sin parada: bajar-aislado.bat -SoloConsultar o -WhatIf
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\detener-instancia.ps1" -Entorno aislado %*
set "RESULTADO=%ERRORLEVEL%"
endlocal & exit /b %RESULTADO%
