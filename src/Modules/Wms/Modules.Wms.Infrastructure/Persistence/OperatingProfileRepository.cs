using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Infrastructure.Persistence;

// Todo por tenant y bodega: un número de otra bodega del mismo tenant no aparece (spec 2026-12-07 §3.5).
internal sealed class OperatingProfileRepository(WmsDbContext dbContext) : IOperatingProfileRepository
{
    public void Add(OperatingProfileVersion version) => dbContext.OperatingProfileVersions.Add(version);

    public async Task<IReadOnlyList<OperatingProfileVersion>> ListAsync(Guid tenantId, Guid warehouseId, CancellationToken ct) =>
        await dbContext.OperatingProfileVersions
            .AsNoTracking()
            .Where(version => version.TenantId == tenantId && version.WarehouseId == warehouseId)
            .OrderByDescending(version => version.Number)
            .ToListAsync(ct);

    public Task<OperatingProfileVersion?> FindAsync(Guid tenantId, Guid warehouseId, int number, CancellationToken ct) =>
        dbContext.OperatingProfileVersions.FirstOrDefaultAsync(
            version => version.TenantId == tenantId && version.WarehouseId == warehouseId && version.Number == number, ct);

    public Task<OperatingProfileVersion?> FindActiveAsync(Guid tenantId, Guid warehouseId, CancellationToken ct) =>
        dbContext.OperatingProfileVersions.FirstOrDefaultAsync(
            version => version.TenantId == tenantId && version.WarehouseId == warehouseId && version.Status == OperatingProfileStatus.Active, ct);

    public async Task<int> MaxNumberAsync(Guid tenantId, Guid warehouseId, CancellationToken ct) =>
        await dbContext.OperatingProfileVersions
            .AsNoTracking()
            .Where(version => version.TenantId == tenantId && version.WarehouseId == warehouseId)
            .MaxAsync(version => (int?)version.Number, ct) ?? 0;
}
