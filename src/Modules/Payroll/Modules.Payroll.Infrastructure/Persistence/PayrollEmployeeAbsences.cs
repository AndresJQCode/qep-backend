using Microsoft.EntityFrameworkCore;
using Modules.Payroll.Application;

namespace Modules.Payroll.Infrastructure.Persistence;

/// <summary>Una consulta sobre <c>payroll.absences</c>, acotada al tenant y al empleado.</summary>
internal sealed class PayrollEmployeeAbsences(PayrollDbContext dbContext) : IPayrollEmployeeAbsences
{
    public Task<bool> AnyOfEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken cancellationToken) =>
        dbContext.Absences
            .AsNoTracking()
            .AnyAsync(absence => absence.TenantId == tenantId && absence.EmployeeId == employeeId, cancellationToken);
}
