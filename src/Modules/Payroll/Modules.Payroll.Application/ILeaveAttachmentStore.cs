namespace Modules.Payroll.Application;

/// <summary>La sesión de subida abierta: el navegador hace el <c>PUT</c> con exactamente <see cref="Headers"/> (van firmados).</summary>
public sealed record LeaveAttachmentUploadSession(Guid FileId, Uri UploadUrl, IReadOnlyDictionary<string, string> Headers);

public enum LeaveAttachmentState
{
    Available,
    NotFound,
    NotUploaded,
    Rejected,
}

/// <param name="FileName">El nombre que Storage guardó; sólo con <see cref="LeaveAttachmentState.Available"/>.</param>
/// <param name="UploadedAt">Cuándo se abrió la sesión de subida; sólo con <see cref="LeaveAttachmentState.Available"/>.</param>
public sealed record LeaveAttachmentFile(LeaveAttachmentState State, string? FileName, DateTimeOffset? UploadedAt);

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

/// <summary>
/// El Soporte de la incapacidad sobre Storage (dueño <c>LeaveAttachment</c>, <c>ownerId = employeeId</c>). Payroll no referencia Storage:
/// el adaptador vive en Bootstrapper. Todo método filtra por tenant y empleado: un id ajeno es el mismo «no existe».
/// </summary>
public interface ILeaveAttachmentStore
{
    /// <summary>Lanza <c>ValidationException</c> en <c>fileName</c> si la declaración no es un PDF o una imagen de hasta 10 MB.</summary>
    Task<LeaveAttachmentUploadSession> OpenUploadAsync(
        Guid tenantId, Guid employeeId, string fileName, string mimeType, long sizeBytes, CancellationToken cancellationToken);

    /// <summary>Completa la subida; es idempotente. El resultado dice si el archivo quedó disponible.</summary>
    Task<LeaveAttachmentFile> CompleteAsync(Guid tenantId, Guid employeeId, Guid fileId, CancellationToken cancellationToken);

    /// <summary>La URL firmada de 5 minutos; <c>null</c> si no es un soporte disponible de ese empleado en el tenant.</summary>
    Task<Uri?> CreateDownloadUrlAsync(Guid tenantId, Guid employeeId, Guid fileId, CancellationToken cancellationToken);
}
