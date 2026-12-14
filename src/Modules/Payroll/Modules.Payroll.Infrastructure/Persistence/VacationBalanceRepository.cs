using Microsoft.EntityFrameworkCore;
using Modules.Payroll.Application;
using Modules.Payroll.Domain;

namespace Modules.Payroll.Infrastructure.Persistence;

internal sealed class VacationBalanceRepository(PayrollDbContext dbContext) : IVacationBalanceRepository
{
    public Task<VacationBalance?> FindAsync(
        Guid tenantId, Guid companyId, Guid employeeId, CancellationToken cancellationToken) =>
        dbContext.VacationBalances.SingleOrDefaultAsync(
            balance => balance.TenantId == tenantId && balance.CompanyId == companyId && balance.EmployeeId == employeeId,
            cancellationToken);

    public async Task<IReadOnlyList<VacationBalance>> ListByEmployeeAsync(
        Guid tenantId, Guid employeeId, CancellationToken cancellationToken) =>
        await dbContext.VacationBalances
            .AsNoTracking()
            .Where(balance => balance.TenantId == tenantId && balance.EmployeeId == employeeId)
            .ToListAsync(cancellationToken);

    public void Add(VacationBalance balance) => dbContext.VacationBalances.Add(balance);
}
