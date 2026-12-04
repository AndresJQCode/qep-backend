using Microsoft.EntityFrameworkCore;
using Modules.Payroll.Application;
using Modules.Payroll.Domain;

namespace Modules.Payroll.Infrastructure.Persistence;

internal sealed class AbsenceRepository(PayrollDbContext dbContext) : IAbsenceRepository
{
    public Task<Absence?> FindAsync(Guid tenantId, AbsenceId id, CancellationToken cancellationToken) =>
        dbContext.Absences.SingleOrDefaultAsync(
            absence => absence.TenantId == tenantId && absence.Id == id, cancellationToken);

    public async Task<IReadOnlyList<Absence>> ListByEmployeeAsync(
        Guid tenantId, Guid companyId, Guid employeeId, CancellationToken cancellationToken) =>
        await dbContext.Absences
            .AsNoTracking()
            .Where(absence => absence.TenantId == tenantId && absence.CompanyId == companyId && absence.EmployeeId == employeeId)
            .OrderByDescending(absence => absence.StartDate)
            .ThenBy(absence => absence.Id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Absence>> ListOverlappingAsync(
        Guid tenantId, Guid companyId, DateOnly firstDay, DateOnly lastDay, CancellationToken cancellationToken) =>
        await dbContext.Absences
            .AsNoTracking()
            .Where(absence => absence.TenantId == tenantId
                && absence.CompanyId == companyId
                && absence.StartDate <= lastDay
                && absence.EndDate >= firstDay)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Absence>> ListOfEmployeesOverlappingAsync(
        Guid tenantId, Guid companyId, DateOnly firstDay, DateOnly lastDay, CancellationToken cancellationToken) =>
        await dbContext.Absences
            .AsNoTracking()
            .Where(absence => absence.TenantId == tenantId
                && absence.CompanyId == companyId
                && dbContext.Absences.Any(other => other.TenantId == tenantId
                    && other.CompanyId == companyId
                    && other.EmployeeId == absence.EmployeeId
                    && other.StartDate <= lastDay
                    && other.EndDate >= firstDay))
            .ToListAsync(cancellationToken);

    public void Add(Absence absence) => dbContext.Absences.Add(absence);

    public void Remove(Absence absence) => dbContext.Absences.Remove(absence);
}
