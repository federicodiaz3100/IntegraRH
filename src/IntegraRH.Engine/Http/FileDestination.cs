using System.Text;
using System.Text.Json;

namespace IntegraRH.Engine.Http;

/// <summary>
/// Helpers para destinos outbound de tipo "archivo": endpoints cuya URL_Base
/// usa el esquema file://. El dispatcher escribe el payload como JSON en disco
/// en lugar de hacer el HTTP POST, reutilizando intacta la semántica de cola
/// (PENDIENTE/REINTENTO/ENVIADO/ERROR, dead-letter a los MaxIntentos).
/// </summary>
public static class FileDestination
{
    public const string Scheme = "file://";

    /// <summary>Prefijo de los archivos generados. El worker de retención
    /// solo purga archivos que matchean este patrón: nunca toca contenido ajeno.</summary>
    public const string PatronArchivos = "integrarh_*.json";

    private static readonly UTF8Encoding Utf8SinBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Tolerante a espacios alrededor del valor guardado en config.</summary>
    public static bool EsRutaArchivo(string? urlBase) =>
        urlBase?.Trim().StartsWith(Scheme, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// Convierte la URL file:// en ruta de directorio local/red:
    ///   file://C:\salidas\json   → C:\salidas\json
    ///   file://\\servidor\share  → \\servidor\share (UNC)
    /// </summary>
    public static string ResolverDirectorio(string urlBase)
    {
        urlBase = urlBase.Trim();
        if (!EsRutaArchivo(urlBase))
            throw new ArgumentException($"No es una URL {Scheme}: {urlBase}", nameof(urlBase));

        return urlBase[Scheme.Length..].Trim().TrimEnd('/', '\\');
    }

    /// <summary>
    /// Nombre único y ordenable cronológicamente: integrarh_{yyyyMMdd-HHmmss}_{OutboundID}.json
    /// (el OutboundID autoincremental garantiza ausencia de colisiones entre payloads).
    /// </summary>
    public static string NombreArchivo(long outboundID, DateTimeOffset timestamp) =>
        $"integrarh_{timestamp:yyyyMMdd-HHmmss}_{outboundID}.json";

    /// <summary>
    /// Escritura atómica: crea el directorio si no existe, escribe el JSON indentado
    /// (UTF-8 sin BOM) en un .tmp del mismo directorio y lo renombra al nombre final.
    /// Un consumidor nunca ve un archivo parcial. Retorna la ruta final escrita.
    /// </summary>
    public static async Task<string> EscribirAsync(
        string directorio, long outboundID, string payloadJson, CancellationToken ct = default)
    {
        Directory.CreateDirectory(directorio);

        var rutaFinal = Path.Combine(directorio, NombreArchivo(outboundID, DateTimeOffset.Now));
        var rutaTmp = rutaFinal + ".tmp";

        try
        {
            await File.WriteAllTextAsync(rutaTmp, Formatear(payloadJson), Utf8SinBom, ct);
            File.Move(rutaTmp, rutaFinal, overwrite: true);
            return rutaFinal;
        }
        catch
        {
            try { if (File.Exists(rutaTmp)) File.Delete(rutaTmp); } catch { /* mejor esfuerzo */ }
            throw;
        }
    }

    /// <summary>Re-imprime el JSON indentado para legibilidad; si el payload no es
    /// JSON válido se escribe tal cual (la cola admite texto arbitrario).</summary>
    private static string Formatear(string payloadJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(payloadJson);
            return JsonSerializer.Serialize(doc.RootElement,
                new JsonSerializerOptions { WriteIndented = true });
        }
        catch (JsonException)
        {
            return payloadJson;
        }
    }
}
