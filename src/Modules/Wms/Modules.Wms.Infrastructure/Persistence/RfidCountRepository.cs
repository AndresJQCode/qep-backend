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

    public async Task<IReadOnlyList<Guid>> ListCountersOfTaskAsync(
        Guid tenantId, Guid taskId, CancellationToken cancellationToken) =>
        await dbContext.RfidCounts
            .AsNoTracking()
            .Where(count => count.TenantId == tenantId && count.Lines.Any(line => line.Tasks.Any(task => task.TaskId == taskId)))
            .Select(count => count.CountedBy)
            .Distinct()
            .ToListAsync(cancellationToken);

    public async Task<Guid?> FindRackOfUnexpectedAsync(Guid tenantId, Guid adjustmentId, CancellationToken cancellationToken)
    {
        var racks = await dbContext.RfidCounts
            .AsNoTracking()
            .Where(count => count.TenantId == tenantId
                && count.Lines.Any(line => line.AdjustmentId == adjustmentId && line.Status == RfidCountStatus.Unexpected))
            .Select(count => count.RackId)
            .Take(1)
            .ToListAsync(cancellationToken);
        return racks.Count == 0 ? null : racks[0].Value;
    }
}
