using BuildingBlocks.Application;
using Modules.Payroll.Domain;
using Modules.Tenancy.Application;

namespace Modules.Payroll.Application;

public sealed record GetMyLeaveAttachmentQuery(Guid TenantId, Guid RequestId) : IQuery<LeaveAttachmentDownloadDto>;

/// <summary>
/// El empleado descarga el soporte de una Solicitud suya. La de otro responde el mismo 404 que una inexistente: no confirma que
/// exista.
/// </summary>
public sealed class GetMyLeaveAttachmentHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    PayrollLinkedEmployees linkedEmployees,
    ILeaveRequestRepository requests,
    ILeaveAttachmentStore store)
    : IQueryHandler<GetMyLeaveAttachmentQuery, LeaveAttachmentDownloadDto>
{
    public async Task<LeaveAttachmentDownloadDto> HandleAsync(GetMyLeaveAttachmentQuery query, CancellationToken cancellationToken)
    {
        await PayrollAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, cancellationToken, PayrollPermissions.RequestOwn);
        var employee = await linkedEmployees.RequireAsync(query.TenantId, executionContext.SubjectId, cancellationToken);

        // El repositorio filtra por tenant e id: que sea suya se comprueba acá.
        var found = await requests.FindAsync(query.TenantId, new LeaveRequestId(query.RequestId), cancellationToken);
        if (found is null || found.EmployeeId != employee.EmployeeId)
        {
            throw PayrollNotFound.Request(query.RequestId);
        }

        return await LeaveAttachments.DownloadAsync(store, found, cancellationToken);
    }
}

public sealed record GetLeaveAttachmentQuery(Guid TenantId, Guid RequestId) : IQuery<LeaveAttachmentDownloadDto>;

/// <summary>Quien revisa descarga el soporte de la Solicitud de cualquier empleado del tenant.</summary>
public sealed class GetLeaveAttachmentHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ILeaveRequestRepository requests,
    ILeaveAttachmentStore store)
    : IQueryHandler<GetLeaveAttachmentQuery, LeaveAttachmentDownloadDto>
{
    public async Task<LeaveAttachmentDownloadDto> HandleAsync(GetLeaveAttachmentQuery query, CancellationToken cancellationToken)
    {
        await PayrollAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, cancellationToken, PayrollPermissions.RequestManage);

        var found = await requests.FindAsync(query.TenantId, new LeaveRequestId(query.RequestId), cancellationToken)
            ?? throw PayrollNotFound.Request(query.RequestId);

        return await LeaveAttachments.DownloadAsync(store, found, cancellationToken);
    }
}
