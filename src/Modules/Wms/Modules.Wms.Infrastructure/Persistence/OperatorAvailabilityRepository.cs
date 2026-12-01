using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;
using Modules.Wms.Domain.Availability;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Infrastructure.Persistence;

internal sealed class OperatorAvailabilityRepository(WmsDbContext dbContext) : IOperatorAvailabilityRepository
{
    public Task<OperatorAvailability?> FindAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
        Known(tenantId).AsNoTracking().FirstOrDefaultAsync(row => row.MemberId == memberId, cancellationToken);

    // Sin el filtro de valores conocidos, a propósito: una fila con un estado o motivo que este build no conoce (escrita por un pod más
    // nuevo) lanza al materializarse y el PUT responde 500, en vez de saltarla y crear otra (que chocaría con la PK). Se acepta porque un
    // valor nuevo llega con su migración y su build.
    public Task<OperatorAvailability?> FindForUpdateAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
        dbContext.Set<OperatorAvailability>()
            .FirstOrDefaultAsync(row => row.TenantId == tenantId && row.MemberId == memberId, cancellationToken);

    public void Add(OperatorAvailability availability) => dbContext.Set<OperatorAvailability>().Add(availability);

    public void AddEvent(OperatorAvailabilityEvent entry) => dbContext.Set<OperatorAvailabilityEvent>().Add(entry);

    public async Task<IReadOnlyList<ShiftChange>> ListChangesAsync(
        Guid tenantId, Guid memberId, DateTimeOffset since, DateTimeOffset until, CancellationToken cancellationToken)
    {
        var states = KnownAvailabilityValues.States;
        var sources = KnownAvailabilityValues.Sources;
        var reasons = KnownAvailabilityValues.Reasons;
        var rows = await dbContext.Set<OperatorAvailabilityEvent>()
            .AsNoTracking()
            .Where(entry => entry.TenantId == tenantId && entry.MemberId == memberId && entry.OccurredAt >= since && entry.OccurredAt <= until)
            .Where(entry => states.Contains(entry.State) && sources.Contains(entry.Source)
                && (entry.PauseReason == null || reasons.Contains(entry.PauseReason.Value)))
            .OrderBy(entry => entry.OccurredAt)
            .ThenBy(entry => entry.Id)
            .Select(entry => new { entry.OccurredAt, entry.State })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(row => new ShiftChange(row.OccurredAt, row.State))];
    }

    public async Task<IReadOnlyList<OperatorAvailability>> ListOfWarehouseAsync(
        Guid tenantId, Guid warehouseId, CancellationToken cancellationToken) =>
        await Known(tenantId).AsNoTracking().Where(row => row.WarehouseId == warehouseId).ToListAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, OperatorAvailability>> FindManyAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken)
    {
        if (memberIds.Count == 0)
        {
            return new Dictionary<Guid, OperatorAvailability>();
        }

        var ids = memberIds.Distinct().ToArray();
        var rows = await Known(tenantId).AsNoTracking().Where(row => ids.Contains(row.MemberId)).ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.MemberId);
    }

    public async Task<IReadOnlyDictionary<Guid, OperatorTaskInProgress>> ListTasksInProgressAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken)
    {
        if (memberIds.Count == 0)
        {
            return new Dictionary<Guid, OperatorTaskInProgress>();
        }

        var ids = memberIds.Distinct().Cast<Guid?>().ToArray();
        var types = KnownTaskValues.Types;
        var rows = await dbContext.Set<WarehouseTask>()
            .AsNoTracking()
            .Where(task => task.TenantId == tenantId && task.Status == WarehouseTaskStatus.InProgress
                && ids.Contains(task.ClaimedByMemberId) && types.Contains(task.Type))
            .Select(task => new { Member = task.ClaimedByMemberId!.Value, task.Id, task.Number, task.Type })
            .ToListAsync(cancellationToken);

        // El índice único parcial garantiza una por miembro; si una carrera dejara dos, gana una cualquiera y no lanza.
        var found = new Dictionary<Guid, OperatorTaskInProgress>();
        foreach (var row in rows)
        {
            found.TryAdd(row.Member, new OperatorTaskInProgress(row.Id, row.Number, row.Type));
        }

        return found;
    }

    public Task<int> CountCompletedTasksAsync(
        Guid tenantId, Guid memberId, DateTimeOffset since, DateTimeOffset until, CancellationToken cancellationToken) =>
        dbContext.Set<WarehouseTaskEvent>()
            .AsNoTracking()
            .CountAsync(
                entry => entry.TenantId == tenantId && entry.MemberId == memberId && entry.Kind == TaskEventKind.Completed
                    && entry.RecordedAt >= since && entry.RecordedAt <= until,
                cancellationToken);

    private IQueryable<OperatorAvailability> Known(Guid tenantId)
    {
        var states = KnownAvailabilityValues.States;
        var reasons = KnownAvailabilityValues.Reasons;
        return dbContext.Set<OperatorAvailability>()
            .Where(row => row.TenantId == tenantId && states.Contains(row.State)
                && (row.PauseReason == null || reasons.Contains(row.PauseReason.Value)));
    }
}
