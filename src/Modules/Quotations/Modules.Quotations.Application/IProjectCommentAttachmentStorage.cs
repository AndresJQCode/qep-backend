namespace Modules.Quotations.Application;

/// <summary>La sesión de subida de un adjunto de comentario: el PUT firmado y las cabeceras que el navegador tiene que mandar tal cual.</summary>
public sealed record ProjectCommentUpload(Guid FileId, Uri UploadUrl, IReadOnlyDictionary<string, string> Headers);

/// <summary>Cómo terminó completar una subida: <see cref="Available"/> (verificada y lista), <see cref="Rejected"/> (el contenido no pasó
/// y quedó en cuarentena), <see cref="NotUploaded"/> (el PUT todavía no llegó) o <see cref="NotFound"/> (no existe o es de otra
/// cotización: Storage no distingue un caso del otro).</summary>
public enum ProjectCommentAttachmentCompletion
{
    Available,
    Rejected,
    NotUploaded,
    NotFound,
}

/// <summary>El nombre, el tipo y el tamaño que Storage verificó. El comentario los guarda como foto.</summary>
public sealed record ProjectCommentFileInfo(Guid FileId, string Name, string MimeType, long SizeBytes);

/// <summary>
/// Puerto hacia Storage para los adjuntos de los comentarios de una cotización de proyecto (spec 2026-12-15 §2). Declarado acá y no
/// como referencia a <c>Modules.Storage.*</c>: ningún módulo de negocio referencia a otro (<c>QuotationsLayerTests</c>), y el adaptador
/// vive en Bootstrapper (<c>ProjectCommentAttachmentStorage</c>), que sí ve los dos. El dueño del archivo en Storage es la cotización
/// (D-14): cada operación exige el par (empresa, cotización), así que un archivo de otra cotización responde igual que uno que no
/// existe, y es lo que hace cumplir CA-5.
/// </summary>
public interface IProjectCommentAttachmentStorage
{
    /// <summary>Abre la subida con el tope de 10 MB. Una declaración que Storage ve distinto a la del validador es
    /// <c>ValidationException</c> en el campo que corresponde.</summary>
    Task<ProjectCommentUpload> OpenAsync(
        Guid tenantId,
        Guid quotationId,
        string name,
        string mimeType,
        long sizeBytes,
        CancellationToken cancellationToken);

    Task<ProjectCommentAttachmentCompletion> CompleteAsync(
        Guid tenantId, Guid quotationId, Guid fileId, CancellationToken cancellationToken);

    /// <summary>El archivo si es de esta cotización y está disponible; si no, <c>null</c>.</summary>
    Task<ProjectCommentFileInfo?> FindAvailableAsync(
        Guid tenantId, Guid quotationId, Guid fileId, CancellationToken cancellationToken);

    /// <summary>La URL firmada de 5 minutos, o <c>null</c> si el archivo no es de esta cotización o no está disponible.</summary>
    Task<Uri?> CreateDownloadUrlAsync(Guid tenantId, Guid quotationId, Guid fileId, CancellationToken cancellationToken);
}
