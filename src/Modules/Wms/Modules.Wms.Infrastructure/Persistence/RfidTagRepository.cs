using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Infrastructure.Persistence;

internal sealed class RfidTagRepository(WmsDbContext dbContext) : IRfidTagRepository
{
    public void AddRange(IEnumerable<RfidTag> tags) => dbContext.RfidTags.AddRange(tags);

    public async Task<IReadOnlyList<RfidTag>> ListForUpdateAsync(Guid tenantId, IReadOnlyCollection<string> epcs, CancellationToken ct) =>
        await Matching(tenantId, epcs).ToListAsync(ct);

    public async Task<IReadOnlyList<RfidTag>> ListAsync(Guid tenantId, IReadOnlyCollection<string> epcs, CancellationToken ct) =>
        await Matching(tenantId, epcs).AsNoTracking().ToListAsync(ct);

    public async Task<IReadOnlySet<Guid>> FindTaggedVariantsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken ct) =>
        await dbContext.RfidTags
            .Where(tag => tag.TenantId == tenantId && variantIds.Contains(tag.VariantId))
            .Select(tag => tag.VariantId)
            .Distinct()
            .ToHashSetAsync(ct);

    private IQueryable<RfidTag> Matching(Guid tenantId, IReadOnlyCollection<string> epcs) =>
        dbContext.RfidTags.Where(tag => tag.TenantId == tenantId && epcs.Contains(tag.Epc));
}
