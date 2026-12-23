using Microsoft.EntityFrameworkCore;
using Modules.Catalog.Application;

namespace Modules.Catalog.Infrastructure.Persistence;

/// <remarks>
/// <see cref="Add"/> sólo rastrea la marca: la guarda <see cref="CatalogUnitOfWork"/> junto con la lista, bajo el candado del
/// tenant, así que quedan las dos o ninguna.
/// </remarks>
internal sealed class BasePriceListSeedStore(CatalogDbContext dbContext) : IBasePriceListSeedStore
{
    public Task<bool> IsSeededAsync(Guid tenantId, CancellationToken cancellationToken) =>
        dbContext.BasePriceListSeeds.AnyAsync(seed => seed.TenantId == tenantId, cancellationToken);

    public async Task<IReadOnlySet<Guid>> SeededTenantIdsAsync(CancellationToken cancellationToken) =>
        await dbContext.BasePriceListSeeds
            .AsNoTracking()
            .Select(seed => seed.TenantId)
            .ToHashSetAsync(cancellationToken);

    public void Add(Guid tenantId, DateTimeOffset seededAt) =>
        dbContext.BasePriceListSeeds.Add(new BasePriceListSeed { TenantId = tenantId, SeededAt = seededAt });
}
