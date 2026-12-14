-- Buscar lotes con errores
SELECT DISTINCT 
    LoteID, 
    COUNT(*) as cantidad, 
    GROUP_CONCAT(DISTINCT TipoError, ', ') as tipos_error,
    MAX(FechaError) as fecha_mas_reciente
FROM Log_ErrorDiagnostico
GROUP BY LoteID
ORDER BY MAX(FechaError) DESC
LIMIT 20;