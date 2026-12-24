namespace Modules.Projects.Application;

/// <summary>La sesión de subida abierta: el navegador hace el <c>PUT</c> con exactamente <see cref="Headers"/> (van firmados).</summary>
public sealed record ClientPurchaseOrderUploadSession(Guid FileId, Uri UploadUrl, IReadOnlyDictionary<string, string> Headers);

public enum ClientPurchaseOrderFileState
{
    Available,
    NotFound,
    NotUploaded,
    Rejected,
}

/// <param name="FileName">El nombre que Storage guardó; sólo con <see cref="ClientPurchaseOrderFileState.Available"/>.</param>
/// <param name="UploadedAt">Cuándo se abrió la sesión de subida; sólo con <see cref="ClientPurchaseOrderFileState.Available"/>.</param>
public sealed record ClientPurchaseOrderFile(ClientPurchaseOrderFileState State, string? FileName, DateTimeOffset? UploadedAt);

/// <summary>
/// El archivo de una orden de compra del cliente (tarjeta 664): un PDF o una imagen de hasta 10 MB. Una orden no adjunta un archivo subido
/// hace más de <see cref="MaxUploadAge"/>: es la ventana del barrido de sin referencias (24 h).
/// </summary>
public static class ClientPurchaseOrderFilePolicy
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

    /// <summary>La extensión del nombre está en la tabla.</summary>
    public static bool IsAllowedName(string? name) =>
        MimeTypesByExtension.ContainsKey(Path.GetExtension(name?.Trim() ?? string.Empty));

    /// <summary>La extensión del nombre y el tipo declarado van juntos en la tabla.</summary>
    public static bool IsMatchingType(string? name, string? mimeType) =>
        MimeTypesByExtension.TryGetValue(Path.GetExtension(name?.Trim() ?? string.Empty), out var expected)
        && string.Equals(mimeType?.Trim(), expected, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// El archivo de la orden sobre Storage (dueño de sistema <c>ClientPurchaseOrder</c>, <c>ownerId = projectId</c>). Proyectos no referencia
/// Storage: el adaptador vive en Bootstrapper. Todo método filtra por tenant y proyecto: un id ajeno es el mismo «no existe».
/// </summary>
public interface IClientPurchaseOrderFiles
{
    Task<ClientPurchaseOrderUploadSession> OpenUploadAsync(
        Guid tenantId, Guid projectId, string name, string mimeType, long sizeBytes, CancellationToken cancellationToken);

    /// <summary>Completa la subida; es idempotente. El resultado dice si el archivo quedó disponible.</summary>
    Task<ClientPurchaseOrderFile> CompleteAsync(Guid tenantId, Guid projectId, Guid fileId, CancellationToken cancellationToken);

    /// <summary>La URL firmada de 5 minutos; <c>null</c> si no es un archivo disponible de ese proyecto en el tenant.</summary>
    Task<Uri?> CreateDownloadUrlAsync(Guid tenantId, Guid projectId, Guid fileId, CancellationToken cancellationToken);
}
