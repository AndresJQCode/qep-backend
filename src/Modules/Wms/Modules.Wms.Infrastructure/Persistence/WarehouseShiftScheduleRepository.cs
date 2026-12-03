using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;
using Modules.Wms.Domain.Shifts;

namespace Modules.Wms.Infrastructure.Persistence;

internal sealed class WarehouseShiftScheduleRepository(WmsDbContext dbContext) : IWarehouseShiftScheduleRepository
{
    public Task<WarehouseShiftSchedule?> FindAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken) =>
        dbContext.Set<WarehouseShiftSchedule>()
            .AsNoTracking()
            .Include(schedule => schedule.Shifts)
            .FirstOrDefaultAsync(schedule => schedule.TenantId == tenantId && schedule.WarehouseId == warehouseId, cancellationToken);

    public Task<WarehouseShiftSchedule?> FindForUpdateAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken) =>
        dbContext.Set<WarehouseShiftSchedule>()
            .Include(schedule => schedule.Shifts)
            .FirstOrDefaultAsync(schedule => schedule.TenantId == tenantId && schedule.WarehouseId == warehouseId, cancellationToken);

    public void Add(WarehouseShiftSchedule schedule) => dbContext.Set<WarehouseShiftSchedule>().Add(schedule);
}
