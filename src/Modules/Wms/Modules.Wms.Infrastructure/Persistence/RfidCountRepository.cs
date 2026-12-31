using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;
using Modules.Wms.Domain.Control;

namespace Modules.Wms.Infrastructure.Persistence;

internal sealed class RfidCountRepository(WmsDbContext dbContext) : IRfidCountRepository
{
    public void Add(RfidCount count) => dbContext.RfidCounts.Add(count);

    public async Task<IReadOnlyList<Guid>> ListCountersOfAdjustmentAsync(
        Guid tenantId, Guid adjustmentId, CancellationToken cancellationToken) =>
        await dbContext.RfidCounts
            .AsNoTracking()
            .Where(count => count.TenantId == tenantId && count.Lines.Any(line => line.AdjustmentId == adjustmentId))
            .Select(count => count.CountedBy)
            .Distinct()
            .ToListAsync(cancellationToken);
}
