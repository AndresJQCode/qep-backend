using Microsoft.EntityFrameworkCore;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.Infrastructure.Persistence.Restaurant;

/// <summary>Dos consultas fijas, sin importar cuántas comandas haya (spec 909).</summary>
internal sealed class KitchenBoardReader(PosDbContext dbContext) : IKitchenBoardReader
{
    public async Task<IReadOnlyList<KitchenBoardRound>> ListAsync(
        Guid tenantId, DateTimeOffset cancelledSince, CancellationToken cancellationToken)
    {
        // Dos subconsultas unidas y no un OR: cada una usa su índice parcial.
        var items = dbContext.Set<CheckItem>().Where(item => item.TenantId == tenantId && !item.SkipsKitchen);
        var pending = items.Where(item => item.Status == CheckItemStatus.Sent).Select(item => item.RoundId);
        var cancelled = items
            .Where(item => item.Status == CheckItemStatus.Cancelled && item.CancelledAt >= cancelledSince
                && item.ServedAt == null)
            .Select(item => item.RoundId);

        var rounds = await dbContext.Set<KitchenRound>()
            .Where(round => round.TenantId == tenantId && pending.Union(cancelled).Contains(round.Id))
            .Include(round => round.Items)
            .OrderBy(round => round.SentAt)
            .ThenBy(round => round.Id)
            .AsSingleQuery()
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        var checkIds = rounds.Select(round => round.CheckId).Distinct().ToList();
        var tables = await (
                from check in dbContext.TableChecks.AsNoTracking()
                join table in dbContext.Set<DiningTable>()
                    on new { check.TenantId, Id = check.TableId } equals new { table.TenantId, table.Id } into current
                from table in current.DefaultIfEmpty()
                where check.TenantId == tenantId && checkIds.Contains(check.Id)
                select new { check.Id, check.Status, check.TableName, Current = table == null ? null : table.Name })
            .ToListAsync(cancellationToken);
        // La regla de TableCheckDetails: abierta, el nombre de hoy (la foto si la mesa ya no está); cerrada, la foto.
        var names = tables.ToDictionary(
            entry => entry.Id,
            entry => entry.Status == TableCheckStatus.Open ? entry.Current ?? entry.TableName : entry.TableName);

        return [.. rounds.Select(round => new KitchenBoardRound(round, names[round.CheckId]))];
    }
}
