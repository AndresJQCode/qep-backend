using FluentValidation;
using FluentValidation.Results;
using Modules.Projects.Application;
using Modules.Storage.Application;
using Modules.Storage.Domain;

namespace Bootstrapper;

/// <summary>
/// Tarjeta 664: el archivo de una orden de compra del cliente sobre la subida sin miembro de Storage (calco de
/// <see cref="LeaveAttachmentStore"/>). Es de dueño de sistema <see cref="FileOwnerType.ClientPurchaseOrder"/> con el proyecto como dueño:
/// sube por <see cref="IStorageSystemUploads"/> (staging, magic bytes, antivirus) y no aparece en la consola de Storage. Lo autoriza
/// <c>projects.billing.manage</c>, no los permisos de Storage.
/// </summary>
internal sealed class ClientPurchaseOrderFiles(IStorageSystemUploads uploads) : IClientPurchaseOrderFiles
{
    private const FileOwnerType OwnerType = FileOwnerType.ClientPurchaseOrder;

    public async Task<ClientPurchaseOrderUploadSession> OpenUploadAsync(
        Guid tenantId, Guid projectId, string name, string mimeType, long sizeBytes, CancellationToken cancellationToken)
    {
        SystemUploadSession session;
        try
        {
            session = await uploads.OpenAsync(
                tenantId, OwnerType, projectId, name, mimeType, sizeBytes, ClientPurchaseOrderFilePolicy.MaxSizeBytes, cancellationToken);
        }
        // El validador sólo mira la extensión, el tipo y el tamaño: una ruta en el nombre o un nombre larguísimo llegan hasta acá.
        catch (StorageDomainException exception) when (exception.Code is "storage.file.name_invalid")
        {
            throw Invalid("Name", "El nombre del archivo no puede llevar barras ni rutas.");
        }
        catch (StorageDomainException exception) when (exception.Code is "storage.file.name_too_long")
        {
            throw Invalid("Name", "El nombre del archivo puede tener hasta 260 caracteres.");
        }
        catch (StorageDomainException exception) when (exception.Code is "storage.file.type_not_allowed")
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

        return new ClientPurchaseOrderUploadSession(session.FileId, session.UploadUrl, session.Headers);
    }

    public async Task<ClientPurchaseOrderFile> CompleteAsync(
        Guid tenantId, Guid projectId, Guid fileId, CancellationToken cancellationToken)
    {
        var result = await uploads.CompleteAsync(tenantId, fileId, OwnerType, projectId, cancellationToken);
        switch (result.Outcome)
        {
            case SystemUploadOutcome.Available:
                // Lo guardado, no lo declarado: el nombre que vale es el que Storage verificó.
                return await uploads.FindAvailableAsync(tenantId, fileId, OwnerType, projectId, cancellationToken) is { } info
                    ? new ClientPurchaseOrderFile(ClientPurchaseOrderFileState.Available, info.Name, info.CreatedAt)
                    : new ClientPurchaseOrderFile(ClientPurchaseOrderFileState.NotFound, null, null);
            case SystemUploadOutcome.ObjectMissing:
                return new ClientPurchaseOrderFile(ClientPurchaseOrderFileState.NotUploaded, null, null);
            case SystemUploadOutcome.Rejected:
                return new ClientPurchaseOrderFile(ClientPurchaseOrderFileState.Rejected, null, null);
            default:
                return new ClientPurchaseOrderFile(ClientPurchaseOrderFileState.NotFound, null, null);
        }
    }

    // Se comprueba primero que es un archivo disponible de ese proyecto: la URL firmada de Storage sólo exige un dueño de sistema.
    public async Task<Uri?> CreateDownloadUrlAsync(
        Guid tenantId, Guid projectId, Guid fileId, CancellationToken cancellationToken) =>
        await uploads.FindAvailableAsync(tenantId, fileId, OwnerType, projectId, cancellationToken) is null
            ? null
            : await uploads.CreateDownloadUrlAsync(tenantId, fileId, cancellationToken);

    private static ValidationException Invalid(string field, string message) => new([new ValidationFailure(field, message)]);
}
