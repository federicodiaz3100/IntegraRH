-- Verificar errores capturados en lote 831
.mode column
.headers on

SELECT 
    ErrorDiagnosticoID,
    LoteID,
    TipoError,
    NombrePaso,
    DetalleError,
    FechaError
FROM Log_ErrorDiagnostico 
WHERE LoteID = 831
ORDER BY FechaError DESC;

.print ""
.print "Total de errores en lote 831:"
SELECT COUNT(*) as total_errores 
FROM Log_ErrorDiagnostico 
WHERE LoteID = 831;
