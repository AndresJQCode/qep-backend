using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;

namespace Modules.Payroll.Application;

public sealed record OpenLeaveAttachmentUploadCommand(Guid TenantId, LeaveAttachmentUploadRequest Request)
    : ICommand<LeaveAttachmentUploadSessionDto>;

/// <summary>
/// El empleado abre la subida del Soporte de la incapacidad. El dueño del archivo es su ficha, la de quien llama: ninguna ruta recibe
/// empleado. No crea la Solicitud; un archivo que ninguna nombre lo purga el barrido diario.
/// </summary>
public sealed class OpenLeaveAttachmentUploadHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    PayrollLinkedEmployees linkedEmployees,
    ILeaveAttachmentStore store,
    IValidator<LeaveAttachmentUploadRequest> validator)
    : ICommandHandler<OpenLeaveAttachmentUploadCommand, LeaveAttachmentUploadSessionDto>
{
    public async Task<LeaveAttachmentUploadSessionDto> HandleAsync(
        OpenLeaveAttachmentUploadCommand command, CancellationToken cancellationToken)
    {
        await PayrollAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken, PayrollPermissions.RequestOwn);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var employee = await linkedEmployees.RequireAsync(command.TenantId, executionContext.SubjectId, cancellationToken);
        var request = command.Request;
        var session = await store.OpenUploadAsync(
            command.TenantId, employee.EmployeeId, request.FileName!.Trim(), request.MimeType!.Trim(), request.SizeBytes!.Value,
            cancellationToken);
        return new LeaveAttachmentUploadSessionDto(session.FileId, session.UploadUrl.AbsoluteUri, session.Headers);
    }
}
