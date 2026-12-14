@echo off
setlocal
REM ============================================================
REM  IntegraRH - BAJAR entorno AISLADO (Web + Engine)
REM  Ejecuta desde: C:\Proyectos\IntegraRH
REM  Detiene TODOS los procesos dotnet en ejecución.
REM ============================================================

echo [aislado] Deteniendo servicios...
taskkill /IM dotnet.exe /F >nul 2>&1
timeout /t 2 /nobreak >nul
echo [aislado] Servicios detenidos.
endlocal
exit /b 0
