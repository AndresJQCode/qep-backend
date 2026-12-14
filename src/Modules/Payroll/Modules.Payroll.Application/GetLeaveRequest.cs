using BuildingBlocks.Application;
using Modules.Payroll.Domain;
using Modules.Tenancy.Application;

namespace Modules.Payroll.Application;

public sealed record GetLeaveRequestQuery(Guid TenantId, Guid RequestId) : IQuery<LeaveRequestDetailDto>;

/// <summary>El detalle de una solicitud de cualquier empleado, para quien revisa.</summary>
public sealed class GetLeaveRequestHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    PayrollLinkedEmployees linkedEmployees,
    ILeaveRequestRepository requests,
    LeaveRequestReviewComposer composer)
    : IQueryHandler<GetLeaveRequestQuery, LeaveRequestDetailDto>
{
    public async Task<LeaveRequestDetailDto> HandleAsync(GetLeaveRequestQuery query, CancellationToken cancellationToken)
    {
        await PayrollAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, cancellationToken, PayrollPermissions.RequestManage);

        var found = await requests.FindAsync(query.TenantId, new LeaveRequestId(query.RequestId), cancellationToken)
            ?? throw PayrollNotFound.Request(query.RequestId);
        var caller = await linkedEmployees.FindAsync(query.TenantId, executionContext.SubjectId, cancellationToken);

        return await composer.DetailAsync(query.TenantId, found, caller?.EmployeeId, cancellationToken);
    }
}
