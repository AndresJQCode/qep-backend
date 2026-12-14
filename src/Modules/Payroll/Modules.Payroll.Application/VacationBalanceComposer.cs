using Modules.Payroll.Domain;

namespace Modules.Payroll.Application;

/// <summary>
/// Arma el saldo de un empleado por compañía: las de sus contratos <c>Employee</c> y las que ya tienen saldo guardado, ordenadas por
/// nombre y luego id. El saldo de una compañía no mira contratos ni vacaciones de otra: cada una es un empleador distinto.
/// </summary>
public sealed class VacationBalanceComposer(
    PayrollCompanies companies,
    IVacationBalanceRepository balances,
    IVacationRepository vacations,
    ILeaveRequestRepository leaveRequests)
{
    public async Task<IReadOnlyList<VacationBalanceDto>> ComposeAsync(
        Guid tenantId, HrEmployeeContracts employee, DateOnly today, CancellationToken cancellationToken)
    {
        var saved = await balances.ListByEmployeeAsync(tenantId, employee.EmployeeId, cancellationToken);
        var companyIds = employee.Contracts
            .Where(contract => contract.ContractType == "Employee")
            .Select(contract => contract.CompanyId)
            .Union(saved.Select(balance => balance.CompanyId))
            .ToList();
        var pending = (await leaveRequests.ListByEmployeeAsync(tenantId, employee.EmployeeId, cancellationToken))
            // Sólo vacaciones: una incapacidad o una licencia pendiente no gasta saldo.
            .Where(request => request.Status == LeaveRequestStatus.Pending && request.Type == LeaveRequestType.Vacation)
            .ToList();

        var result = new List<VacationBalanceDto>(companyIds.Count);
        foreach (var companyId in companyIds)
        {
            var company = await companies.RequireAsync(tenantId, companyId, cancellationToken);
            var initial = saved.SingleOrDefault(balance => balance.CompanyId == companyId);
            var spans = employee.Contracts
                .Where(contract => contract.CompanyId == companyId)
                .Select(contract => new VacationAccrualSpan(contract.ContractType, contract.StartDate, contract.EndedOn))
                .ToList();
            var taken = await vacations.ListByEmployeeAsync(tenantId, companyId, employee.EmployeeId, cancellationToken);
            var figures = VacationBalanceCalculator.Compute(spans, initial, taken, today);
            result.Add(new VacationBalanceDto(
                companyId,
                company.Name,
                figures.InitialDays,
                figures.AsOfDate,
                figures.AccruedDays,
                figures.TakenDays,
                figures.AvailableDays,
                PendingDays: pending.Where(request => request.CompanyId == companyId).Sum(request => request.Days),
                figures.EnjoyedThisYearDays,
                today,
                initial?.Version ?? 0));
        }

        return result.OrderBy(balance => balance.CompanyName, StringComparer.Ordinal).ThenBy(balance => balance.CompanyId).ToList();
    }
}
