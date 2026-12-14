-- SEED DATA para Monitor (Fase 5)
-- Este script inserta datos de prueba para que el Monitor muestre algo

-- 1. Actualizar interfaz existente: ProximaEjecucion al pasado (hace 5 minutos)
UPDATE Config_Interfaces
SET ProximaEjecucion = datetime('now', '-5 minutes')
WHERE NombreInterface = 'IF_ESTRUCTURAS';

-- 2. Insertar una interfaz adicional (atrasada: hace 10 minutos)
INSERT OR IGNORE INTO Config_Interfaces 
  (InterfaceID, NombreInterface, Descripcion, TipoUnidadTiempo, IntervaloTiempo, 
   EsActivo, ProximaEjecucion, FechaCreacion, TipoInterfaceID)
VALUES
  (21, 'IF_LEGAJO_ENTRADA', 'Interfaz de entrada de legajos', 'MINUTOS', 60, 
   1, datetime('now', '-10 minutes'), datetime('now'), 1);

-- 3. Insertar ExecutionBatches (histórico de lotes)
INSERT OR IGNORE INTO ExecutionBatches 
  (LoteID, InterfaceId, NombreInterface, Estado, FechaInicio, FechaFin, 
   TotalRegistrosProcesados, RegistrosNuevos, RegistrosModificados)
VALUES
  (101, 20, 'IF_ESTRUCTURAS', 'COMPLETADO', 
   datetime('now', '-30 minutes'), datetime('now', '-20 minutes'),
   50, 10, 5),
  
  (102, 21, 'IF_LEGAJO_ENTRADA', 'COMPLETADO_CON_ERRORES',
   datetime('now', '-25 minutes'), datetime('now', '-15 minutes'),
   100, 25, 10),
  
  (103, 20, 'IF_ESTRUCTURAS', 'PROCESANDO',
   datetime('now', '-5 minutes'), NULL,
   75, 20, 0);

-- 4. Insertar ExecutionSteps (detalles de steps)
INSERT OR IGNORE INTO ExecutionSteps 
  (LoteID, StepNumber, NombrePaso, Estado, FechaInicio, FechaFin, 
   RegistrosAfectados, MensajeError, HTTP_StatusCode)
VALUES
  (101, 1, 'Validar entrada', 'COMPLETADO', 
   datetime('now', '-30 minutes'), datetime('now', '-27 minutes'),
   50, NULL, 200),
  
  (101, 2, 'Transformar datos', 'COMPLETADO',
   datetime('now', '-27 minutes'), datetime('now', '-22 minutes'),
   50, NULL, 200),
  
  (101, 3, 'Enviar a Visma', 'COMPLETADO',
   datetime('now', '-22 minutes'), datetime('now', '-20 minutes'),
   50, NULL, 200),
  
  (102, 1, 'Validar entrada', 'COMPLETADO',
   datetime('now', '-25 minutes'), datetime('now', '-23 minutes'),
   100, NULL, 200),
  
  (102, 2, 'Transformar datos', 'COMPLETADO',
   datetime('now', '-23 minutes'), datetime('now', '-18 minutes'),
   100, NULL, 200),
  
  (102, 3, 'Enviar a Visma', 'ERROR',
   datetime('now', '-18 minutes'), datetime('now', '-15 minutes'),
   0, 'Connection timeout al conectar con API Visma', 500),
  
  (103, 1, 'Validar entrada', 'COMPLETADO',
   datetime('now', '-5 minutes'), datetime('now', '-4 minutes'),
   75, NULL, 200),
  
  (103, 2, 'Transformar datos', 'PROCESANDO',
   datetime('now', '-4 minutes'), NULL,
   50, NULL, NULL);

-- Resultado
SELECT '✓ Seed data insertado correctamente' AS resultado;
SELECT COUNT(*) as batches FROM ExecutionBatches;
SELECT COUNT(*) as steps FROM ExecutionSteps;
