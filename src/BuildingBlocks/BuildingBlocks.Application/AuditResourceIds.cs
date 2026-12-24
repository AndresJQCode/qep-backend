namespace BuildingBlocks.Application;

/// <summary>
/// El <c>resourceId</c> de un evento <c>platform.audit.recorded.v1</c> termina en <c>audit.entries.resource_id</c>, varchar(150), y la
/// proyección de auditoría es una sola para todos los tenants. Un productor que arma el resourceId con texto del usuario (el nombre de
/// un archivo) lo pasa por acá: un valor más largo hace fallar el INSERT (<c>22001</c>) de la proyección.
/// </summary>
public static class AuditResourceIds
{
    public const int MaxLength = 150;

    /// <summary>
    /// <paramref name="head"/> recortado para que <c>head + tail</c> quepa en <see cref="MaxLength"/>; <paramref name="tail"/> (los
    /// conteos) se conserva entero. Nunca parte un par sustituto. Si <paramref name="tail"/> solo ya no cabe, se recorta también.
    /// </summary>
    public static string Fit(string head, string tail = "")
    {
        ArgumentNullException.ThrowIfNull(head);
        ArgumentNullException.ThrowIfNull(tail);

        if (head.Length + tail.Length <= MaxLength)
        {
            return head + tail;
        }

        if (tail.Length >= MaxLength)
        {
            return CutAt(tail, MaxLength);
        }

        return CutAt(head, MaxLength - tail.Length) + tail;
    }

    // Cortar entre las dos mitades de un par sustituto dejaría un sustituto alto suelto, que no es UTF-8 válido para Postgres.
    private static string CutAt(string value, int length) =>
        length > 0 && char.IsHighSurrogate(value[length - 1]) ? value[..(length - 1)] : value[..length];
}
