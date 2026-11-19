namespace IntegraRH.Web;

/// <summary>
/// Helpers de presentación de fechas. En la base de datos las fechas se guardan
/// en UTC (DateTime.UtcNow / datetime('now') de SQLite). Al leerlas con Dapper
/// llegan con Kind=Unspecified, por lo que ToLocalTime() no convertiría. Estos
/// helpers las tratan explícitamente como UTC y las pasan a la hora local del
/// servidor antes de formatear.
/// </summary>
public static class FechaExtensions
{
    /// <summary>Convierte un DateTime almacenado en UTC a la hora local del servidor.</summary>
    public static DateTime AUtcLocal(this DateTime utc)
    {
        var asUtc = utc.Kind == DateTimeKind.Utc
            ? utc
            : DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        return asUtc.ToLocalTime();
    }

    /// <summary>Formatea un DateTime UTC como hora local con el formato dado.</summary>
    public static string LocalFmt(this DateTime utc, string formato)
        => utc.AUtcLocal().ToString(formato);

    /// <summary>Formatea un DateTime? UTC como hora local; devuelve el fallback si es null.</summary>
    public static string LocalFmt(this DateTime? utc, string formato, string fallback = "—")
        => utc.HasValue ? utc.Value.AUtcLocal().ToString(formato) : fallback;
}
