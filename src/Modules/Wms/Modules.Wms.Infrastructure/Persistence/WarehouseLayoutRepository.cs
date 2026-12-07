using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Infrastructure.Persistence;

internal sealed class WarehouseLayoutRepository(WmsDbContext dbContext) : IWarehouseLayoutRepository
{
    public Task<WarehouseLayout?> FindAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken) =>
        dbContext.WarehouseLayouts
            .AsNoTracking()
            .Include(layout => layout.Elements)
            .FirstOrDefaultAsync(layout => layout.TenantId == tenantId && layout.WarehouseId == warehouseId, cancellationToken);

    public Task<WarehouseLayout?> FindForUpdateAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken) =>
        dbContext.WarehouseLayouts
            .Include(layout => layout.Elements)
            .FirstOrDefaultAsync(layout => layout.TenantId == tenantId && layout.WarehouseId == warehouseId, cancellationToken);

    public void Add(WarehouseLayout layout) => dbContext.WarehouseLayouts.Add(layout);
}
