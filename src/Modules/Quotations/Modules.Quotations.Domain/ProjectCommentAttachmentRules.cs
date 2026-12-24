namespace Modules.Quotations.Domain;

/// <summary>
/// Los límites de los adjuntos de un comentario de la cotización de proyecto (spec 2026-12-15 §2): hasta
/// <see cref="ProjectPlanLimits.CommentMaxFiles"/> archivos por comentario, de hasta <see cref="MaxSizeBytes"/> cada uno, sólo PDF,
/// JPEG, PNG y WebP, y un nombre de archivo simple de hasta <see cref="NameMaxLength"/>. Son las mismas reglas de los adjuntos del
/// formulario público de Soporte (<c>SupportPublicAttachmentRules</c>): Quotations no ve Soporte, así que viven acá, en un solo lugar
/// del módulo, y Storage vuelve a revisar la declaración con <c>FileUploadPolicy</c> (la lista es un subconjunto de la suya).
/// </summary>
public static class ProjectCommentAttachmentRules
{
    public const long MaxSizeBytes = 10 * 1024 * 1024;

    /// <summary>El de <c>FileUploadPolicy</c> y el de la columna <c>file_name</c> de <c>project_quotation_comment_files</c>.</summary>
    public const int NameMaxLength = 260;

    /// <summary>El de la columna <c>mime_type</c> de <c>project_quotation_comment_files</c>.</summary>
    public const int MimeTypeMaxLength = 150;

    /// <summary><c>image/jpg</c> no es un tipo registrado, pero algunos navegadores y el <c>accept</c> de la página lo usan: se toma
    /// como <c>image/jpeg</c> (<see cref="NormalizeMimeType"/>), que es lo que Storage acepta y lo que se firma en el PUT.</summary>
    public const string JpgAlias = "image/jpg";

    public static IReadOnlyDictionary<string, IReadOnlyList<string>> AllowedMimeTypesByExtension { get; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        {
            [".pdf"] = ["application/pdf"],
            [".jpg"] = ["image/jpeg"],
            [".jpeg"] = ["image/jpeg"],
            [".webp"] = ["image/webp"],
            [".png"] = ["image/png"],
        };

    /// <summary>El tipo recortado y en minúsculas, con <see cref="JpgAlias"/> llevado a <c>image/jpeg</c>.</summary>
    public static string NormalizeMimeType(string mimeType)
    {
        ArgumentNullException.ThrowIfNull(mimeType);
        var normalized = mimeType.Trim().ToLowerInvariant();
        return normalized == JpgAlias ? "image/jpeg" : normalized;
    }

    /// <summary>Un nombre de archivo sin ruta, recortado, de 1 a <see cref="NameMaxLength"/>: el nombre tiene que ser su propio
    /// <c>Path.GetFileName</c>, el mismo criterio de Storage.</summary>
    public static bool IsValidName(string? name)
    {
        var trimmed = name?.Trim();
        return !string.IsNullOrEmpty(trimmed)
            && trimmed.Length <= NameMaxLength
            && trimmed.IndexOfAny(['/', '\\']) < 0
            && string.Equals(Path.GetFileName(trimmed), trimmed, StringComparison.Ordinal);
    }

    /// <summary>La extensión del nombre es una de las permitidas.</summary>
    public static bool HasAllowedExtension(string? name) =>
        !string.IsNullOrWhiteSpace(name) && AllowedMimeTypesByExtension.ContainsKey(Path.GetExtension(name.Trim()));

    /// <summary>La extensión del nombre está permitida y el tipo MIME (normalizado) es el de esa extensión.</summary>
    public static bool IsAllowedType(string? name, string? mimeType)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(mimeType))
        {
            return false;
        }

        return AllowedMimeTypesByExtension.TryGetValue(Path.GetExtension(name.Trim()), out var allowed)
            && allowed.Contains(NormalizeMimeType(mimeType), StringComparer.OrdinalIgnoreCase);
    }

    public static bool IsValidSize(long sizeBytes) => sizeBytes is > 0 and <= MaxSizeBytes;
}
