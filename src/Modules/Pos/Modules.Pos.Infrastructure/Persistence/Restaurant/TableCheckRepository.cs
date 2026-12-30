using Microsoft.EntityFrameworkCore;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.Infrastructure.Persistence.Restaurant;

internal sealed class TableCheckRepository(PosDbContext dbContext) : ITableCheckRepository
{
    public async Task<TableCheck?> FindAsync(
        Guid tenantId, TableCheckId id, bool forUpdate, CancellationToken cancellationToken)
    {
        if (!forUpdate)
        {
            return await dbContext.TableChecks.SingleOrDefaultAsync(
                check => check.TenantId == tenantId && check.Id == id, cancellationToken);
        }

        var checkId = id.Value;
        // Sin componer, por lo mismo que el candado del salón.
        var locked = await dbContext.TableChecks
            .FromSql($"SELECT * FROM pos.table_checks WHERE tenant_id = {tenantId} AND id = {checkId} FOR UPDATE")
            .ToListAsync(cancellationToken);
        return locked.SingleOrDefault();
    }

    public async Task<IReadOnlyList<TableCheck>> ListOpenAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await dbContext.TableChecks
            .Where(check => check.TenantId == tenantId && check.Status == TableCheckStatus.Open)
            .OrderBy(check => check.OpenedAt)
            .ToListAsync(cancellationToken);

    public Task<bool> HasOpenAsync(Guid tenantId, Guid tableId, CancellationToken cancellationToken) =>
        dbContext.TableChecks.AnyAsync(
            check => check.TenantId == tenantId && check.TableId == tableId && check.Status == TableCheckStatus.Open,
            cancellationToken);

    public void Add(TableCheck check) => dbContext.TableChecks.Add(check);
}
