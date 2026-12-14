using FluentValidation;
using FluentValidation.Results;
using Modules.Payroll.Domain;

namespace Modules.Payroll.Application;

/// <summary>Lo que los casos de uso hacen con el Soporte de la incapacidad sobre el puerto.</summary>
internal static class LeaveAttachments
{
    /// <summary>
    /// Completa la subida <b>antes</b> de tocar el agregado: un archivo ajeno, sin subir, rechazado o de hace más de
    /// <see cref="LeaveAttachmentPolicy.MaxUploadAge"/> es 422 en <c>fileId</c> y no se escribe nada. Nulo sin <paramref name="fileId"/>.
    /// </summary>
    public static async Task<LeaveAttachment?> ResolveAsync(
        ILeaveAttachmentStore store,
        Guid tenantId,
        Guid employeeId,
        Guid? fileId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (fileId is not { } id)
        {
            return null;
        }

        var file = await store.CompleteAsync(tenantId, employeeId, id, cancellationToken);
        return file.State switch
        {
            LeaveAttachmentState.Available when now - file.UploadedAt!.Value <= LeaveAttachmentPolicy.MaxUploadAge =>
                new LeaveAttachment(id, file.FileName!),
            LeaveAttachmentState.Available => throw Invalid("El soporte se subió hace más de 12 horas. Súbelo de nuevo."),
            LeaveAttachmentState.Rejected => throw Invalid("El soporte no pasó la revisión de seguridad. Sube otro archivo."),
            _ => throw Invalid("El soporte no existe o no terminó de subir."),
        };
    }

    /// <summary>
    /// La URL firmada del soporte de la solicitud, con el empleado de la solicitud como dueño. 404 si no tiene soporte o el archivo ya
    /// no está disponible: no se responde «la solicitud no existe».
    /// </summary>
    public static async Task<LeaveAttachmentDownloadDto> DownloadAsync(
        ILeaveAttachmentStore store, LeaveRequest request, CancellationToken cancellationToken)
    {
        var url = request.AttachmentFileId is { } fileId
            ? await store.CreateDownloadUrlAsync(request.TenantId, request.EmployeeId, fileId, cancellationToken)
            : null;

        return url is null
            ? throw PayrollNotFound.RequestAttachment(request.Id.Value)
            : new LeaveAttachmentDownloadDto(url.AbsoluteUri);
    }

    private static ValidationException Invalid(string message) => new([new ValidationFailure("fileId", message)]);
}
