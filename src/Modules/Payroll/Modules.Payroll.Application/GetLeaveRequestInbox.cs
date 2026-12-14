using BuildingBlocks.Application;
using Modules.Payroll.Domain;
using Modules.Tenancy.Application;

namespace Modules.Payroll.Application;

public sealed record GetLeaveRequestInboxQuery(Guid TenantId, string? View, int Page, int PageSize)
    : IQuery<LeaveRequestInboxDto>;

/// <summary>La bandeja de quien revisa: una página de la pestaña pedida y el conteo de las cuatro.</summary>
public sealed class GetLeaveRequestInboxHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    PayrollLinkedEmployees linkedEmployees,
    ILeaveRequestRepository requests,
    LeaveRequestReviewComposer composer)
    : IQueryHandler<GetLeaveRequestInboxQuery, LeaveRequestInboxDto>
{
    public async Task<LeaveRequestInboxDto> HandleAsync(GetLeaveRequestInboxQuery query, CancellationToken cancellationToken)
    {
        await PayrollAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, cancellationToken, PayrollPermissions.RequestManage);
        var statuses = LeaveRequestInboxViews.StatusesOf(query.View);
        var page = LeaveRequestInboxPaging.NormalizePage(query.Page);
        var pageSize = LeaveRequestInboxPaging.NormalizePageSize(query.PageSize);

        // Las pendientes se atienden de la más vieja a la más nueva; las demás muestran arriba la última decisión.
        var oldestFirst = statuses.Contains(LeaveRequestStatus.Pending);
        var (items, total) = await requests.SearchAsync(
            new LeaveRequestSearch(query.TenantId, statuses, oldestFirst, page, pageSize), cancellationToken);
        var counts = await requests.CountByStatusAsync(query.TenantId, cancellationToken);
        var caller = await linkedEmployees.FindAsync(query.TenantId, executionContext.SubjectId, cancellationToken);

        return new LeaveRequestInboxDto(
            await composer.ItemsAsync(query.TenantId, items, caller?.EmployeeId, cancellationToken),
            total,
            page,
            pageSize,
            LeaveRequestReviewComposer.CountsOf(counts));
    }
}
