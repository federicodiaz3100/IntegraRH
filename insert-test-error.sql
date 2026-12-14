-- Insert test error with context
INSERT INTO Log_ErrorDiagnostico (
    LoteID,
    InterfaceID,
    TipoError,
    EstadoError,
    ContextoAtajo_JSON,
    EstadoAtajo,
    NombrePaso,
    DetalleError
) VALUES (
    855,
    12,
    'TRANSFORM_FALLO',
    'EN_VIVO',
    '{"loteID":855,"paso":290,"bloqueosValidacion":5,"detalleRaiz":"Campo SALARIO falta en origen","accion":"revisar_transform"}',
    'DISPONIBLE',
    'TRANSFORM_EstructurasVisma',
    'Transform devolvió con bloqueos de validación'
);

SELECT last_insert_rowid() as ErrorID;
