using Microsoft.EntityFrameworkCore;
using Modules.Payroll.Application;
using Modules.Payroll.Domain;

namespace Modules.Payroll.Infrastructure.Persistence;

/// <summary>Consultas sobre <c>payroll.periods</c> y <c>payroll.employee_results</c>, acotadas al tenant.</summary>
internal sealed class PayrollFrozenPeriods(PayrollDbContext dbContext) : IPayrollFrozenPeriods
{
    public async Task<IReadOnlyList<PayrollFrozenPeriod>> ListWithResultOfAsync(
        Guid tenantId, Guid employeeId, CancellationToken cancellationToken) =>
        await dbContext.Periods
            .AsNoTracking()
            .Where(period => period.TenantId == tenantId
                && (period.Status == PayrollPeriodStatus.Approved || period.Status == PayrollPeriodStatus.Closed)
                && dbContext.EmployeeResults.Any(result => result.PeriodId == period.Id && result.EmployeeId == employeeId))
            .OrderBy(period => period.StartDate)
            .Select(period => new PayrollFrozenPeriod(period.CompanyId, period.StartDate, period.EndDate))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<PayrollFrozenPeriod>> ListOfCompaniesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> companyIds, CancellationToken cancellationToken)
    {
        if (companyIds.Count == 0)
        {
            return [];
        }

        return await dbContext.Periods
            .AsNoTracking()
            .Where(period => period.TenantId == tenantId
                && (period.Status == PayrollPeriodStatus.Approved || period.Status == PayrollPeriodStatus.Closed)
                && companyIds.Contains(period.CompanyId))
            .OrderBy(period => period.StartDate)
            .Select(period => new PayrollFrozenPeriod(period.CompanyId, period.StartDate, period.EndDate))
            .ToListAsync(cancellationToken);
    }
}
