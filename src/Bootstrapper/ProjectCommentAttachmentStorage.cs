using FluentValidation;
using FluentValidation.Results;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Storage.Application;
using Modules.Storage.Domain;

namespace Bootstrapper;

/// <summary>
/// Los adjuntos de los comentarios de una cotización de proyecto sobre la subida sin miembro de Storage (spec 2026-12-15 §2, D-14),
/// calco de <see cref="LeaveAttachmentStore"/>. El archivo es de dueño de sistema <see cref="FileOwnerType.ProjectQuotation"/> con la
/// cotización como dueño: sube por <see cref="IStorageSystemUploads"/> (staging, magic bytes, antivirus) y no aparece en la consola de
/// Storage. Lo autorizan los permisos de Proyectos, no los de Storage. Quotations no referencia Storage, así que el dueño y el tope de
/// 10 MB se ponen acá. Como el dueño es la cotización, un archivo de otra no se completa, no se encuentra y no se descarga (CA-5).
/// </summary>
internal sealed class ProjectCommentAttachmentStorage(IStorageSystemUploads uploads) : IProjectCommentAttachmentStorage
{
    private const FileOwnerType OwnerType = FileOwnerType.ProjectQuotation;

    public async Task<ProjectCommentUpload> OpenAsync(
        Guid tenantId, Guid quotationId, string name, string mimeType, long sizeBytes, CancellationToken cancellationToken)
    {
        SystemUploadSession session;
        try
        {
            session = await uploads.OpenAsync(
                tenantId, OwnerType, quotationId, name, mimeType, sizeBytes, ProjectCommentAttachmentRules.MaxSizeBytes, cancellationToken);
        }
        // El validador ya filtró nombre, tipo y tamaño con las mismas reglas: llegar acá es una declaración que Storage ve distinto.
        catch (StorageDomainException exception) when (exception.Code is
            "storage.file.name_invalid" or "storage.file.name_too_long" or "storage.file.type_not_allowed")
        {
            throw Invalid("Name", "Sube un PDF o una imagen (JPG, PNG o WEBP).");
        }
        catch (StorageDomainException exception) when (exception.Code is "storage.file.mime_mismatch")
        {
            throw Invalid("MimeType", "El tipo del archivo no corresponde a su extensión.");
        }
        catch (StorageDomainException exception) when (exception.Code is "storage.file.size_invalid")
        {
            throw Invalid("SizeBytes", "El archivo debe pesar entre 1 byte y 10 MB.");
        }

        return new ProjectCommentUpload(session.FileId, session.UploadUrl, session.Headers);
    }

    public async Task<ProjectCommentAttachmentCompletion> CompleteAsync(
        Guid tenantId, Guid quotationId, Guid fileId, CancellationToken cancellationToken) =>
        (await uploads.CompleteAsync(tenantId, fileId, OwnerType, quotationId, cancellationToken)).Outcome switch
        {
            SystemUploadOutcome.Available => ProjectCommentAttachmentCompletion.Available,
            SystemUploadOutcome.Rejected => ProjectCommentAttachmentCompletion.Rejected,
            SystemUploadOutcome.ObjectMissing => ProjectCommentAttachmentCompletion.NotUploaded,
            _ => ProjectCommentAttachmentCompletion.NotFound,
        };

    public async Task<ProjectCommentFileInfo?> FindAvailableAsync(
        Guid tenantId, Guid quotationId, Guid fileId, CancellationToken cancellationToken) =>
        await uploads.FindAvailableAsync(tenantId, fileId, OwnerType, quotationId, cancellationToken) is { } file
            ? new ProjectCommentFileInfo(file.FileId, file.Name, file.MimeType, file.SizeBytes)
            : null;

    // Se comprueba primero que es un archivo disponible de esa cotización: la URL firmada de Storage sólo exige un dueño de sistema.
    public async Task<Uri?> CreateDownloadUrlAsync(
        Guid tenantId, Guid quotationId, Guid fileId, CancellationToken cancellationToken) =>
        await uploads.FindAvailableAsync(tenantId, fileId, OwnerType, quotationId, cancellationToken) is null
            ? null
            : await uploads.CreateDownloadUrlAsync(tenantId, fileId, cancellationToken);

    private static ValidationException Invalid(string field, string message) => new([new ValidationFailure(field, message)]);
}
