using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Infrastructure.Persistence;

internal sealed class TaskAssignmentModeRepository(WmsDbContext dbContext) : ITaskAssignmentModeRepository
{
    private static readonly TaskAssignmentMode[] KnownModes = Enum.GetValues<TaskAssignmentMode>();

    public async Task<IReadOnlyDictionary<WarehouseTaskType, TaskAssignmentMode>> FindAsync(Guid tenantId, CancellationToken cancellationToken) =>
        (await Known(tenantId).AsNoTracking().ToListAsync(cancellationToken)).ToDictionary(row => row.TaskType, row => row.Mode);

    public async Task<IReadOnlyList<TaskAssignmentModeSetting>> ListForUpdateAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await Known(tenantId).ToListAsync(cancellationToken);

    public void Add(TaskAssignmentModeSetting setting) => dbContext.Set<TaskAssignmentModeSetting>().Add(setting);

    // Una fila con un tipo o un modo que este build no conoce lanzaría al materializarse; se salta, como KnownTaskValues.
    private IQueryable<TaskAssignmentModeSetting> Known(Guid tenantId)
    {
        var types = KnownTaskValues.Types;
        var modes = KnownModes;
        return dbContext.Set<TaskAssignmentModeSetting>()
            .Where(row => row.TenantId == tenantId && types.Contains(row.TaskType) && modes.Contains(row.Mode));
    }
}
