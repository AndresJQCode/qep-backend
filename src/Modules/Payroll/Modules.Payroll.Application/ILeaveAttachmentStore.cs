namespace Modules.Payroll.Application;

/// <summary>
/// El Soporte de la incapacidad que acepta una Solicitud: un PDF o una imagen de hasta 10 MB (dato de salud, nada más). Una
/// escritura no toma un archivo subido hace más de <see cref="MaxUploadAge"/>: es la ventana del barrido de sin referencias.
/// </summary>
public static class LeaveAttachmentPolicy
{
    public const long MaxSizeBytes = 10_485_760;

    public static readonly TimeSpan MaxUploadAge = TimeSpan.FromHours(12);

    // Subconjunto de la tabla general de Storage (FileUploadPolicy).
    private static readonly Dictionary<string, string> MimeTypesByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
        [".webp"] = "image/webp",
    };

    /// <summary>La extensión del nombre y el tipo declarado van juntos en la tabla.</summary>
    public static bool IsAllowedType(string? fileName, string? mimeType) =>
        MimeTypesByExtension.TryGetValue(Path.GetExtension(fileName?.Trim() ?? string.Empty), out var expected)
        && string.Equals(mimeType?.Trim(), expected, StringComparison.OrdinalIgnoreCase);

    public static bool IsValidDeclaration(string? fileName, string? mimeType, long? sizeBytes) =>
        IsAllowedType(fileName, mimeType) && sizeBytes is > 0 and <= MaxSizeBytes;
}
