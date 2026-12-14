using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Payroll.Application;

public sealed record GetMyRequestsQuery(Guid TenantId) : IQuery<MyRequestsDto>;

/// <summary>
/// El saldo y las solicitudes de quien llama. No recibe <c>employeeId</c>: la ficha sale de su membresía
/// (<see cref="PayrollLinkedEmployees"/>).
/// </summary>
public sealed class GetMyRequestsHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    PayrollLinkedEmployees linkedEmployees,
    MyRequestsComposer composer)
    : IQueryHandler<GetMyRequestsQuery, MyRequestsDto>
{
    public async Task<MyRequestsDto> HandleAsync(GetMyRequestsQuery query, CancellationToken cancellationToken)
    {
        await PayrollAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, cancellationToken, PayrollPermissions.RequestOwn);

        var employee = await linkedEmployees.RequireAsync(query.TenantId, executionContext.SubjectId, cancellationToken);
        var today = (await tenantClock.GetAsync(query.TenantId, cancellationToken)).Today;

        return await composer.ComposeAsync(query.TenantId, employee, today, cancellationToken);
    }
}
