-- Rename ContextoAtajo_JSON to ContextoAtajoJson
CREATE TABLE Log_ErrorDiagnostico_new (
    ErrorDiagnosticoID INTEGER PRIMARY KEY AUTOINCREMENT,
    LoteID INTEGER NOT NULL,
    InterfaceID INTEGER NOT NULL,
    EndpointID_Origen INTEGER,
    ClaveNegocio TEXT,
    TipoError TEXT NOT NULL,
    EstadoError TEXT NOT NULL DEFAULT 'EN_VIVO',
    StagingData_JSON TEXT,
    CamposFaltantes_JSON TEXT,
    AccionRecomendada TEXT,
    RutaAtajo TEXT,
    TipoAtajo TEXT,
    ContextoAtajoJson TEXT,
    EstadoAtajo TEXT NOT NULL DEFAULT 'DISPONIBLE',
    NombrePaso TEXT NOT NULL,
    Paso_OrdenEjecucion INTEGER,
    HTTP_StatusCode INTEGER,
    DetalleError TEXT,
    StackTrace TEXT,
    FechaError TEXT NOT NULL DEFAULT (datetime('now')),
    FechaResolucion TEXT,
    ResueltoPor TEXT,
    NotasResolucion TEXT,
    DuracionMinutos INTEGER
);

INSERT INTO Log_ErrorDiagnostico_new
SELECT 
    ErrorDiagnosticoID,
    LoteID,
    InterfaceID,
    EndpointID_Origen,
    ClaveNegocio,
    TipoError,
    EstadoError,
    StagingData_JSON,
    CamposFaltantes_JSON,
    AccionRecomendada,
    RutaAtajo,
    TipoAtajo,
    ContextoAtajo_JSON,
    EstadoAtajo,
    NombrePaso,
    Paso_OrdenEjecucion,
    HTTP_StatusCode,
    DetalleError,
    StackTrace,
    FechaError,
    FechaResolucion,
    ResueltoPor,
    NotasResolucion,
    DuracionMinutos
FROM Log_ErrorDiagnostico;

DROP TABLE Log_ErrorDiagnostico;
ALTER TABLE Log_ErrorDiagnostico_new RENAME TO Log_ErrorDiagnostico;
