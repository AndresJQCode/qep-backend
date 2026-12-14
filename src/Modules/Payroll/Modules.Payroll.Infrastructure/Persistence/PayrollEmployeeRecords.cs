using Microsoft.EntityFrameworkCore;
using Modules.Payroll.Application;

namespace Modules.Payroll.Infrastructure.Persistence;

/// <summary>
/// Una consulta sobre las tablas de <c>payroll</c> que guardan <c>employee_id</c> sin llave foránea, acotada al tenant y al empleado.
/// Las que no tienen <c>tenant_id</c> propio (novedades, notas y resultados) se acotan por el período dueño. Las consultas se
/// cortocircuitan: la primera que encuentra una fila decide.
/// </summary>
internal sealed class PayrollEmployeeRecords(PayrollDbContext dbContext) : IPayrollEmployeeRecords
{
    public async Task<bool> AnyOfEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken cancellationToken) =>
        await dbContext.Absences.AsNoTracking()
            .AnyAsync(absence => absence.TenantId == tenantId && absence.EmployeeId == employeeId, cancellationToken)
        || await dbContext.Vacations.AsNoTracking()
            .AnyAsync(vacation => vacation.TenantId == tenantId && vacation.EmployeeId == employeeId, cancellationToken)
        || await dbContext.VacationBalances.AsNoTracking()
            .AnyAsync(balance => balance.TenantId == tenantId && balance.EmployeeId == employeeId, cancellationToken)
        || await dbContext.LeaveRequests.AsNoTracking()
            .AnyAsync(request => request.TenantId == tenantId && request.EmployeeId == employeeId, cancellationToken)
        || await dbContext.RecurringConcepts.AsNoTracking()
            .AnyAsync(recurring => recurring.TenantId == tenantId && recurring.EmployeeId == employeeId, cancellationToken)
        || await dbContext.PeriodInputs.AsNoTracking()
            .AnyAsync(
                input => input.EmployeeId == employeeId && dbContext.Periods.Any(period => period.Id == input.PeriodId && period.TenantId == tenantId),
                cancellationToken)
        || await dbContext.PeriodNotes.AsNoTracking()
            .AnyAsync(
                note => note.EmployeeId == employeeId && dbContext.Periods.Any(period => period.Id == note.PeriodId && period.TenantId == tenantId),
                cancellationToken)
        || await dbContext.EmployeeResults.AsNoTracking()
            .AnyAsync(
                result => result.EmployeeId == employeeId && dbContext.Periods.Any(period => period.Id == result.PeriodId && period.TenantId == tenantId),
                cancellationToken);
}
