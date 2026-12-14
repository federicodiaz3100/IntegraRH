# Notas de Proyecto IntegraRH - Referencia Rápida

## Información Crítica de Ubicaciones

### SQLite
- **sqlite3.exe ubicación:** `c:\Proyectos\IntegraRH\tools\sqlite3.exe`
- **Base de datos:** `c:\Proyectos\IntegraRH\deploy\web-aislada\integrarh.db`
- **Uso:** `& 'c:\Proyectos\IntegraRH\tools\sqlite3.exe' "c:\Proyectos\IntegraRH\deploy\web-aislada\integrarh.db" < consulta.sql`

### Servidor Web
- **Port:** localhost:5000
- **Deploy folder:** `c:\Proyectos\IntegraRH\deploy\web-aislada\`
- **Ejecutable:** `c:\Proyectos\IntegraRH\deploy\web-aislada\IntegraRH.Web.exe`
- **Comando start:** `cd c:\Proyectos\IntegraRH\deploy\web-aislada; .\IntegraRH.Web.exe`
- **Página diagnóstico:** http://localhost:5000/diagnostico

### Código Fuente
- **Main project:** `c:\Proyectos\IntegraRH\src\IntegraRH.Web\`
- **Diagnostic page:** `c:\Proyectos\IntegraRH\src\IntegraRH.Web\Components\Pages\Diagnostico.razor`
- **Debug Controller:** `c:\Proyectos\IntegraRH\src\IntegraRH.Web\Controllers\DebugController.cs`
- **Repository interface:** `c:\Proyectos\IntegraRH\src\IntegraRH.Core\Interfaces\IRepository.cs`
- **Repository impl:** `c:\Proyectos\IntegraRH\src\IntegraRH.Data\Repositories\SqliteRepository.cs`

## Proceso de Deploy (Build → Publish → Run)

1. **Build Release:**
   ```powershell
   cd c:\Proyectos\IntegraRH
   dotnet build -c Release
   ```

2. **Stop server + Clean + Publish:**
   ```powershell
   # Matar procesos
   Get-Process | Where-Object { $_.ProcessName -like "*dotnet*" -or $_.ProcessName -like "*IntegraRH*" } | Stop-Process -Force -ErrorAction SilentlyContinue
   
   # Limpiar deploy
   Remove-Item -Recurse -Force "c:\Proyectos\IntegraRH\deploy\web-aislada" -ErrorAction SilentlyContinue
   
   # Republish
   cd c:\Proyectos\IntegraRH\src\IntegraRH.Web
   dotnet publish -c Release -o c:\Proyectos\IntegraRH\deploy\web-aislada
   ```

3. **Start server (background):**
   ```powershell
   cd c:\Proyectos\IntegraRH\deploy\web-aislada
   .\IntegraRH.Web.exe
   
   # Wait for startup
   Start-Sleep -Seconds 5
   ```

## Fase 2: Diagnóstico de Errores - COMPLETADA ✅

### Implementado ✅
- Scroll panel en lista izquierda (max-height + overflow-y: auto)
- Detección de 8 tipos de error automática
- Mensajes específicos en verde ("Acción Recomendada") por tipo
- Distinción de DEPENDENCIA_OMITIDA (pasos que fallan por dependencia del paso anterior)
- Debug Controller: `/api/debug/lote/{loteId}` para análisis profundo
- Removed Debug Info section

### Qué es "Reconciliación 3"?
- **ReconciliacionID = 3**: regla de validación configurada en DB
- Cada reconciliación valida campos específicos (ej: gender, maritalStatus, etc.)
- Si un campo está NULL o invalido → falla la reconciliación
- En Lote #794: Reconciliación 3 falló porque **gender está NULL en Endpoint 47** (PersonalData)
- Detalles en BD: `SELECT * FROM Log_ReconciliacionDetalle WHERE LoteID=794 AND ReconciliacionID=3`
- API: `/api/debug/lote/794` (devuelve resumen global)

## Fase 3: Visualización de Datos Origen - INICIANDO 🚀

### Objetivo
Mostrar en la página de diagnóstico los datos actuales de la fuente (Staging_GenericData):
- ✅ Campos con valor → texto normal
- 🔴 Campos NULL o faltantes → texto ROJO (identificar qué falta)
- Mapeo: Value001-Value200 → nombres legibles via Config_FieldMappings

### Componentes ya listos
- SourceDataSnapshot DTO: define estructura
- GetSourceDataSnapshotAsync: implementado (carga datos + mapea)
- SourceDataViewer component: renderiza con colores (NULL en ROJO)
- **Falta:** integrar en Diagnostico.razor para que se renderice sección amarilla

## Tablas SQLite Relevantes (Schema)

```
Execution_Batches          → LoteID, InterfaceID, Estado, FechaInicio, FechaFin, NombreInterface
Execution_Steps            → LoteID, PasoNumero, NombrePaso, EstadoPaso, DetalleError
Staging_GenericData        → LoteID, EndpointID, StagingID, Value001-Value200, FechaProcesamiento
Config_FieldMappings       → EndpointID, Nombre, NombreOrigen, Tipo, EsIdentificador, EsActivo
Log_ReconciliacionDetalle  → LoteID, ReconciliacionID, ClaveNegocio, Codigo, Accion, Motivo
Log_OutboundDespachos      → LoteID_Ejecucion, StepID, OutboundID, EndpointID_Destino, Resultado
```

## Consultas SQL Útiles

### Ver pasos con errores de un lote:
```sql
SELECT PasoNumero, NombrePaso, EstadoPaso, DetalleError
FROM Execution_Steps
WHERE LoteID = 794
ORDER BY PasoNumero;
```

### Ver acciones de reconciliación:
```sql
SELECT Accion, COUNT(*) as Cantidad
FROM Log_ReconciliacionDetalle
WHERE LoteID = 794
GROUP BY Accion;
```

### Ver despachos outbound:
```sql
SELECT Resultado, COUNT(*) as Cantidad
FROM Log_OutboundDespachos
WHERE LoteID_Ejecucion = 794
GROUP BY Resultado;
```

## Notas Importantes

- **Cache en memoria:** Si cambias .razor files, debes DETENER proceso antes de republicar (DLL se queda locked en memoria)
- **Port 5000:** No 53020. Es el default de ASP.NET Core
- **Steering Rules:** Proyecto tiene 2 steering rules inyectadas:
  - `testeo-simulacion`: Tests de interfaces con legajos SOLO en modo SIMULACIÓN
  - `comandos-powershell`: Comandos PowerShell deben ser simples, SQL en archivos .sql, rutas con espacios entre comillas
