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

    public async Task<TableCheck?> FindWithRoundsAsync(
        Guid tenantId, TableCheckId id, bool forUpdate, CancellationToken cancellationToken)
    {
        if (!forUpdate)
        {
            return await dbContext.TableChecks
                .Include(check => check.Rounds)
                .ThenInclude(round => round.Items)
                .AsSingleQuery()
                .SingleOrDefaultAsync(check => check.TenantId == tenantId && check.Id == id, cancellationToken);
        }

        // Comandas y platos se leen DESPUÉS del candado, como las piezas del salón: así se ve lo que dejó quien lo soltó.
        var locked = await FindAsync(tenantId, id, forUpdate: true, cancellationToken);
        if (locked is not null)
        {
            await dbContext.Entry(locked)
                .Collection(check => check.Rounds)
                .Query()
                .Include(round => round.Items)
                .LoadAsync(cancellationToken);
        }

        return locked;
    }

    public async Task<TableCheckId?> FindIdByItemAsync(
        Guid tenantId, CheckItemId itemId, CancellationToken cancellationToken)
    {
        var found = await (
                from item in dbContext.Set<CheckItem>()
                join round in dbContext.Set<KitchenRound>()
                    on new { item.TenantId, Id = item.RoundId } equals new { round.TenantId, round.Id }
                where item.TenantId == tenantId && item.Id == itemId
                select new { round.CheckId })
            .SingleOrDefaultAsync(cancellationToken);

        return found?.CheckId;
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
