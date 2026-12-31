using Microsoft.EntityFrameworkCore;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.Infrastructure.Persistence.Restaurant;

/// <summary>
/// Spec 982: una consulta sin rastreo y sin candados. Mira sólo las comandas de ese mesero, no <c>ready_items_count</c>, que
/// cuenta las de todos.
/// </summary>
internal sealed class ReadyItemsReader(PosDbContext dbContext) : IReadyItemsReader
{
    public async Task<string?> FindTableNameAsync(
        Guid tenantId, TableCheckId checkId, MemberId waiter, CancellationToken cancellationToken)
    {
        var rounds = dbContext.Set<KitchenRound>()
            .Where(round => round.TenantId == tenantId && round.CheckId == checkId && round.WaiterId == waiter);
        var ready = dbContext.Set<CheckItem>()
            .Where(item => item.TenantId == tenantId && item.Status == CheckItemStatus.Ready);

        // La regla de TableCheckDetails para una cuenta abierta: el nombre de hoy (la foto si la mesa ya no está).
        return await (
                from check in dbContext.TableChecks.AsNoTracking()
                join table in dbContext.Set<DiningTable>()
                    on new { check.TenantId, Id = check.TableId } equals new { table.TenantId, table.Id } into current
                from table in current.DefaultIfEmpty()
                where check.TenantId == tenantId && check.Id == checkId && check.Status == TableCheckStatus.Open
                    // Dentro de la expresión: un Any aparte correría una segunda consulta, síncrona y sin cancelación.
                    && rounds.Any(round => ready.Any(item => item.RoundId == round.Id))
                select table == null ? check.TableName : table.Name)
            .SingleOrDefaultAsync(cancellationToken);
    }
}
