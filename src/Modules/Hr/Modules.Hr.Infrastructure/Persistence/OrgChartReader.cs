using Microsoft.EntityFrameworkCore;
using Modules.Hr.Application;
using Modules.Hr.Domain;

namespace Modules.Hr.Infrastructure.Persistence;

/// <summary>
/// Dos consultas, sea cual sea el tamaño. Primero los registros de cargo y lugar y después los cargos: un cargo con registros no se
/// puede eliminar, así que todo cargo de la primera aparece en la segunda.
/// </summary>
internal sealed class OrgChartReader(HrDbContext dbContext) : IOrgChartReader
{
    public async Task<OrgChartSnapshot> ReadAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var assignments = await (
                from employee in dbContext.Employees.AsNoTracking()
                where employee.TenantId == tenantId && employee.Status == EmployeeStatus.Active
                join contract in dbContext.Contracts on employee.Id equals contract.EmployeeId
                where contract.Status == ContractStatus.Active
                join record in dbContext.AssignmentRecords on contract.Id equals record.ContractId
                join site in dbContext.Sites on record.SiteId equals site.Id
                select new OrgChartAssignment(
                    employee.Id, employee.FirstName, employee.LastName, record.PositionId, site.Name, record.EffectiveDate))
            .ToListAsync(cancellationToken);

        var positions = await dbContext.Positions.AsNoTracking()
            .Where(position => position.TenantId == tenantId)
            .ToListAsync(cancellationToken);

        return new OrgChartSnapshot(positions, assignments);
    }
}
