-- Insertar error de prueba con detallesBloqueos enriquecidos
INSERT INTO Log_ErrorDiagnostico (
    LoteID, 
    TipoError, 
    DetalleError, 
    TipoAtajo, 
    EstadoAtajo, 
    RutaAtajo,
    ContextoAtajo_JSON
) VALUES (
    856,
    'TRANSFORM_FALLO',
    'Transform devolvió con 2 bloqueos de validación',
    'TRANSFORM',
    'DISPONIBLE',
    '/error-resolver/24',
    json('{
        "loteID": 856,
        "paso": 290,
        "bloqueosValidacion": 2,
        "detalleRaiz": "Mapeos faltantes y valores sin equivalencia",
        "detallesBloqueos": [
            {
                "campo": "SALARIO",
                "tipo": "FALTA_DATO",
                "descripcion": "Campo SALARIO no tiene mapeo definido en destino",
                "valorOrigen": "45000.50",
                "valorEsperado": "Mapeo a campo de destino",
                "accionesSugeridas": ["crear_mapeo", "editar_staging"]
            },
            {
                "campo": "TIPO_CONTRATO",
                "tipo": "SIN_EQUIVALENCIA",
                "descripcion": "Valor TEMP no tiene equivalencia en catálogo TIPO_CONTRATO",
                "valorOrigen": "TEMP",
                "valorEsperado": "Valor equivalente en destino (ej: TEMPORAL)",
                "accionesSugeridas": ["agregar_catalogo", "editar_staging"]
            }
        ],
        "accion": "revisar_transform"
    }')
);

SELECT 'Error de prueba insertado. ID: 24' as resultado;
