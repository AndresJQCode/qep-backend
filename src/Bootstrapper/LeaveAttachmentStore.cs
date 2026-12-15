using FluentValidation;
using FluentValidation.Results;
using Modules.Payroll.Application;
using Modules.Storage.Application;
using Modules.Storage.Domain;

namespace Bootstrapper;

/// <summary>
/// Spec 2026-12-14 (incapacidades y licencias): el Soporte de la incapacidad sobre Storage (calco de <see cref="HrDocumentStore"/>). El
/// archivo es de dueño de sistema <see cref="FileOwnerType.LeaveAttachment"/> con el empleado como dueño: sube por
/// <see cref="IStorageSystemUploads"/> (staging, magic bytes, antivirus) y no aparece en la consola de Storage. Lo autorizan los permisos
/// de la Solicitud, no los de Storage. Payroll no referencia Storage, así que el dueño y el tope de 10 MB se ponen acá.
/// </summary>
internal sealed class LeaveAttachmentStore(IStorageSystemUploads uploads) : ILeaveAttachmentStore
{
    private const FileOwnerType OwnerType = FileOwnerType.LeaveAttachment;

    public async Task<LeaveAttachmentUploadSession> OpenUploadAsync(
        Guid tenantId, Guid employeeId, string fileName, string mimeType, long sizeBytes, CancellationToken cancellationToken)
    {
        if (!LeaveAttachmentPolicy.IsValidDeclaration(fileName, mimeType, sizeBytes))
        {
            throw InvalidFileName();
        }

        SystemUploadSession session;
        try
        {
            session = await uploads.OpenAsync(
                tenantId, OwnerType, employeeId, fileName, mimeType, sizeBytes, LeaveAttachmentPolicy.MaxSizeBytes, cancellationToken);
        }
        // El caso de uso ya filtró nombre, tipo y tamaño: llegar acá es una declaración que Storage ve distinto.
        catch (StorageDomainException exception) when (exception.Code is
            "storage.file.type_not_allowed" or "storage.file.mime_mismatch" or "storage.file.size_invalid")
        {
            throw InvalidFileName();
        }

        return new LeaveAttachmentUploadSession(session.FileId, session.UploadUrl, session.Headers);
    }

    public async Task<LeaveAttachmentFile> CompleteAsync(
        Guid tenantId, Guid employeeId, Guid fileId, CancellationToken cancellationToken)
    {
        var result = await uploads.CompleteAsync(tenantId, fileId, OwnerType, employeeId, cancellationToken);
        switch (result.Outcome)
        {
            case SystemUploadOutcome.Available:
                // Lo guardado, no lo declarado: el nombre que vale es el que Storage verificó.
                return await uploads.FindAvailableAsync(tenantId, fileId, OwnerType, employeeId, cancellationToken) is { } info
                    ? new LeaveAttachmentFile(LeaveAttachmentState.Available, info.Name, info.CreatedAt)
                    : new LeaveAttachmentFile(LeaveAttachmentState.NotFound, null, null);
            case SystemUploadOutcome.ObjectMissing:
                return new LeaveAttachmentFile(LeaveAttachmentState.NotUploaded, null, null);
            case SystemUploadOutcome.Rejected:
                return new LeaveAttachmentFile(LeaveAttachmentState.Rejected, null, null);
            default:
                return new LeaveAttachmentFile(LeaveAttachmentState.NotFound, null, null);
        }
    }

    // Se comprueba primero que es un soporte disponible de ese empleado: la URL firmada de Storage sólo exige un dueño de sistema.
    public async Task<Uri?> CreateDownloadUrlAsync(
        Guid tenantId, Guid employeeId, Guid fileId, CancellationToken cancellationToken) =>
        await uploads.FindAvailableAsync(tenantId, fileId, OwnerType, employeeId, cancellationToken) is null
            ? null
            : await uploads.CreateDownloadUrlAsync(tenantId, fileId, cancellationToken);

    private static ValidationException InvalidFileName() =>
        new([new ValidationFailure("fileName", "Sube un PDF o una imagen (JPG, PNG o WEBP).")]);
}
