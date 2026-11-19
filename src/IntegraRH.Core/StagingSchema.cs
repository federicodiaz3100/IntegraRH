namespace IntegraRH.Core;

/// <summary>
/// Unica fuente de verdad del layout de la tabla de almacenamiento provisional
/// <c>Staging_GenericData</c>. Las columnas de datos se nombran <c>Value001..ValueNN</c>
/// con 3 digitos (fijo), de modo que el nombre siempre ocupa <see cref="AnchoNombreColumna"/>
/// caracteres y cabe dentro del techo historico del parser (^Value[0-9]{3}$).
/// El tope logico (<see cref="MaxColumnas"/>) es el que limita cuantos campos puede
/// descubrir/mapear un endpoint; fisicamente cada BD declara exactamente esas columnas.
/// </summary>
public static class StagingSchema
{
    /// <summary>Numero maximo de columnas de datos ValueNNN (Value001..Value200).</summary>
    public const int MaxColumnas = 200;

    /// <summary>Longitud fija del nombre de columna: "Value" + 3 digitos = 8.</summary>
    public const int AnchoNombreColumna = 8;

    /// <summary>Prefijo comun de toda columna de staging.</summary>
    public const string Prefijo = "Value";

    /// <summary>Nombre de la columna Value{i:D3} para el indice de mapeo i (1-based).</summary>
    public static string Columna(int i) => $"Value{i:D3}";

    // ── Ruteo del writer por Config_Endpoints.TablaStagingDestino ──────────────
    // El motor ramifica sobre el identificador de tabla (datos), nunca sobre el nombre del
    // endpoint. Los dos writers posibles escriben tablas con el MISMO layout Value001..ValueNNN,
    // así que comparten Config_FieldMappings (y su EsClaveNegocio).

    /// <summary>Nombre canónico de la tabla staging genérica (versionada por lote).</summary>
    public const string TablaGenericData = "Staging_GenericData";

    /// <summary>Nombre canónico de la tabla de catálogo persistente (versión única por endpoint+tenant).</summary>
    public const string TablaCatalogo = "Staging_Catalogo";

    /// <summary>
    /// Whitelist de identificadores de tabla permitidos para <c>TablaStagingDestino</c>. Anti-inyección:
    /// el valor configurado se valida contra esta lista antes de decidir el writer; el nombre de tabla
    /// NUNCA se interpola en SQL (cada writer hardcodea el suyo).
    /// </summary>
    public static readonly IReadOnlySet<string> TablasPermitidas =
        new HashSet<string>(System.StringComparer.OrdinalIgnoreCase) { TablaGenericData, TablaCatalogo };

    /// <summary>
    /// Normaliza un <c>TablaStagingDestino</c> configurado: tolera el prefijo de esquema <c>dbo.</c>
    /// (SQL Server) y lo valida contra la whitelist. Devuelve el identificador canónico con casing
    /// estable (<see cref="TablaGenericData"/> o <see cref="TablaCatalogo"/>). Lanza
    /// <see cref="System.InvalidOperationException"/> si el valor no está permitido (fail-closed).
    /// </summary>
    public static string NormalizarTablaStaging(string? tablaStagingDestino)
    {
        var t = (string.IsNullOrWhiteSpace(tablaStagingDestino) ? TablaGenericData : tablaStagingDestino).Trim();
        if (t.StartsWith("dbo.", System.StringComparison.OrdinalIgnoreCase))
            t = t.Substring(4).Trim();

        foreach (var permitida in TablasPermitidas)
            if (string.Equals(t, permitida, System.StringComparison.OrdinalIgnoreCase))
                return permitida;

        throw new System.InvalidOperationException(
            $"TablaStagingDestino '{tablaStagingDestino}' no está permitido. " +
            $"Valores aceptados: {string.Join(", ", TablasPermitidas)}.");
    }

    /// <summary>True si el <c>TablaStagingDestino</c> configurado rutea al catálogo persistente.</summary>
    public static bool EsTablaCatalogo(string? tablaStagingDestino) =>
        string.Equals(NormalizarTablaStaging(tablaStagingDestino), TablaCatalogo, System.StringComparison.OrdinalIgnoreCase);
}
