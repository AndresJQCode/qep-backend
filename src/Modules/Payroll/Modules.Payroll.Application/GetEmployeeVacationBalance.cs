using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Payroll.Application;

public sealed record GetEmployeeVacationBalanceQuery(Guid TenantId, Guid EmployeeId) : IQuery<EmployeeVacationBalanceDto>;

/// <summary>El saldo de cualquier empleado, para RRHH: exige <c>payroll.request.manage</c>.</summary>
public sealed class GetEmployeeVacationBalanceHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    IPayrollHrDirectory hr,
    VacationBalanceComposer composer)
    : IQueryHandler<GetEmployeeVacationBalanceQuery, EmployeeVacationBalanceDto>
{
    public async Task<EmployeeVacationBalanceDto> HandleAsync(
        GetEmployeeVacationBalanceQuery query, CancellationToken cancellationToken)
    {
        await PayrollAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, cancellationToken, PayrollPermissions.RequestManage);

        var employee = await hr.FindEmployeeContractsAsync(query.TenantId, query.EmployeeId, cancellationToken)
            ?? throw PayrollNotFound.Employee(query.EmployeeId);
        var today = (await tenantClock.GetAsync(query.TenantId, cancellationToken)).Today;

        return new EmployeeVacationBalanceDto(
            employee.EmployeeId, await composer.ComposeAsync(query.TenantId, employee, today, cancellationToken));
    }
}
