using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Payroll.Application;

public sealed record GetMyRequestsQuery(Guid TenantId) : IQuery<MyRequestsDto>;

/// <summary>
/// El saldo de quien llama. No recibe <c>employeeId</c>: la ficha sale de su membresía, así que no hay forma de pedir la de otro.
/// Sin membresía o sin ficha vinculada es el mismo 404.
/// </summary>
public sealed class GetMyRequestsHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    IPayrollMemberDirectory members,
    IPayrollHrDirectory hr,
    VacationBalanceComposer composer)
    : IQueryHandler<GetMyRequestsQuery, MyRequestsDto>
{
    public async Task<MyRequestsDto> HandleAsync(GetMyRequestsQuery query, CancellationToken cancellationToken)
    {
        await PayrollAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, cancellationToken, PayrollPermissions.RequestOwn);

        var membershipId = await members.FindMembershipIdAsync(query.TenantId, executionContext.SubjectId, cancellationToken)
            ?? throw PayrollNotFound.EmployeeNotLinked();
        var employee = await hr.FindEmployeeContractsByMemberAsync(query.TenantId, membershipId, cancellationToken)
            ?? throw PayrollNotFound.EmployeeNotLinked();
        var today = (await tenantClock.GetAsync(query.TenantId, cancellationToken)).Today;

        return new MyRequestsDto(
            employee.EmployeeId, await composer.ComposeAsync(query.TenantId, employee, today, cancellationToken));
    }
}
