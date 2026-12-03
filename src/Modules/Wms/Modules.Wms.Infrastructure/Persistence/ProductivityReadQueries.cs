using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;
using Modules.Wms.Domain.Availability;
using Modules.Wms.Domain.Shifts;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-02 §5.3: las lecturas de «Mi día» por las entidades mapeadas (nada de SQL a mano): renombrar un <c>TaskEventKind</c> rompe la
/// compilación de <see cref="ProductivityCalculator.RelevantKinds"/> y no deja la consulta muda. Cada proyección trae sólo columnas y los
/// enums se filtran en la base por los valores conocidos, así que una fila de un pod más nuevo nunca se materializa.
/// </summary>
internal sealed class ProductivityReadQueries(WmsDbContext dbContext) : IProductivityReadQueries
{
    private static readonly TaskLineStatus[] WorkedLines = [TaskLineStatus.Done, TaskLineStatus.Short];

    public async Task<IReadOnlyList<ProductivityTask>> ListCompletedTasksAsync(
        Guid tenantId, Guid warehouseId, DateTimeOffset since, DateTimeOffset until, Guid? signedBy, CancellationToken cancellationToken)
    {
        var tasks = await Completed(tenantId, warehouseId, since, until, signedBy)
            .Select(task => new { task.Id, task.Number, task.Type, CompletedAt = task.CompletedAt!.Value })
            .ToListAsync(cancellationToken);
        if (tasks.Count == 0)
        {
            return [];
        }

        var ids = tasks.Select(task => task.Id).ToArray();
        var lines = (await dbContext.Set<WarehouseTaskLine>()
                .AsNoTracking()
                .Where(line => ids.Contains(EF.Property<Guid>(line, "TaskId")) && WorkedLines.Contains(line.Status))
                .Select(line => new { TaskId = EF.Property<Guid>(line, "TaskId"), line.Status })
                .ToListAsync(cancellationToken))
            .ToLookup(line => line.TaskId, line => line.Status);
        var kinds = ProductivityCalculator.RelevantKinds.ToArray();
        var events = (await dbContext.Set<WarehouseTaskEvent>()
                .AsNoTracking()
                .Where(entry => ids.Contains(entry.TaskId) && kinds.Contains(entry.Kind))
                .Select(entry => new { entry.TaskId, entry.Id, entry.Kind, entry.MemberId, entry.OccurredAt, entry.RecordedAt })
                .ToListAsync(cancellationToken))
            .ToLookup(
                entry => entry.TaskId,
                entry => new ProductivityTaskEvent(entry.Id, entry.Kind, entry.MemberId, entry.OccurredAt, entry.RecordedAt));

        return
        [
            .. tasks.Select(task => new ProductivityTask(
                task.Id, task.Number, task.Type, task.CompletedAt, [.. lines[task.Id]], [.. events[task.Id]])),
        ];
    }

    public Task<int> CountCompletedTasksAsync(
        Guid tenantId, Guid warehouseId, DateTimeOffset since, DateTimeOffset until, Guid? signedBy, CancellationToken cancellationToken) =>
        Completed(tenantId, warehouseId, since, until, signedBy).CountAsync(cancellationToken);

    // El conteo del tope y la lectura usan el mismo filtro. El del firmante aprovecha IX_task_events_member_completed (WHERE kind = 'Completed').
    private IQueryable<WarehouseTask> Completed(Guid tenantId, Guid warehouseId, DateTimeOffset since, DateTimeOffset until, Guid? signedBy)
    {
        var warehouse = new WarehouseId(warehouseId);
        var types = KnownTaskValues.Types;
        var tasks = dbContext.Set<WarehouseTask>()
            .AsNoTracking()
            .Where(task => task.TenantId == tenantId && task.WarehouseId == warehouse && task.Status == WarehouseTaskStatus.Done
                && task.CompletedAt >= since && task.CompletedAt < until && types.Contains(task.Type));
        return signedBy is { } member
            ? tasks.Where(task => dbContext.Set<WarehouseTaskEvent>().Any(
                entry => entry.TenantId == tenantId && entry.TaskId == task.Id && entry.Kind == TaskEventKind.Completed && entry.MemberId == member))
            : tasks;
    }

    public async Task<IReadOnlyList<TeamProductivityShift>> ListTeamShiftsAsync(
        Guid tenantId, Guid? memberId, DateOnly fromDay, DateOnly toDay, CancellationToken cancellationToken)
    {
        var kinds = KnownShiftValues.EndKinds;
        var reasons = KnownShiftValues.EndReasons;
        var shifts = dbContext.Set<OperatorShift>()
            .AsNoTracking()
            .Where(shift => shift.TenantId == tenantId && shift.BusinessDay >= fromDay && shift.BusinessDay <= toDay
                && kinds.Contains(shift.EndKind) && (shift.EndReason == null || reasons.Contains(shift.EndReason.Value)));
        if (memberId is { } member)
        {
            shifts = shifts.Where(shift => shift.MemberId == member);
        }

        return await shifts
            .Select(shift => new TeamProductivityShift(
                shift.Id,
                shift.MemberId,
                shift.WarehouseId,
                shift.BusinessDay,
                shift.StartedAt,
                shift.EndsAt,
                shift.EndKind,
                shift.EndedAt,
                shift.ExtendedMinutes))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ProductivityShift>> ListShiftsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, DateOnly fromDay, DateOnly toDay, CancellationToken cancellationToken)
    {
        if (memberIds.Count == 0)
        {
            return [];
        }

        var ids = memberIds.Distinct().ToArray();
        var kinds = KnownShiftValues.EndKinds;
        var reasons = KnownShiftValues.EndReasons;
        return await dbContext.Set<OperatorShift>()
            .AsNoTracking()
            .Where(shift => shift.TenantId == tenantId && ids.Contains(shift.MemberId)
                && shift.BusinessDay >= fromDay && shift.BusinessDay <= toDay
                && kinds.Contains(shift.EndKind) && (shift.EndReason == null || reasons.Contains(shift.EndReason.Value)))
            .Select(shift => new ProductivityShift(shift.MemberId, shift.BusinessDay, shift.StartedAt, shift.EndedAt))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ProductivityAvailabilityChange>> ListAvailabilityChangesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, DateTimeOffset since, DateTimeOffset until, CancellationToken cancellationToken)
    {
        if (memberIds.Count == 0)
        {
            return [];
        }

        var ids = memberIds.Distinct().ToArray();
        var changes = await Known(tenantId)
            .Where(entry => ids.Contains(entry.MemberId) && entry.OccurredAt >= since && entry.OccurredAt <= until)
            .Select(entry => new ProductivityAvailabilityChange(entry.MemberId, entry.OccurredAt, entry.State))
            .ToListAsync(cancellationToken);

        // El estado al empezar la ventana es el del último cambio anterior de cada persona (occurred_at y luego id, descendentes), en una
        // sola consulta para todas: EF la traduce con ROW_NUMBER() OVER (PARTITION BY member_id ...), el equivalente de DISTINCT ON.
        var before = await Known(tenantId)
            .Where(entry => ids.Contains(entry.MemberId) && entry.OccurredAt < since)
            .GroupBy(entry => entry.MemberId)
            .Select(group => group
                .OrderByDescending(entry => entry.OccurredAt)
                .ThenByDescending(entry => entry.Id)
                .Select(entry => new { entry.MemberId, entry.OccurredAt, entry.State })
                .First())
            .ToListAsync(cancellationToken);
        changes.AddRange(before.Select(entry => new ProductivityAvailabilityChange(entry.MemberId, entry.OccurredAt, entry.State)));

        return changes;
    }

    // Como OperatorAvailabilityRepository.ListChangesAsync: sólo estados, orígenes y motivos que este build sabe leer.
    private IQueryable<OperatorAvailabilityEvent> Known(Guid tenantId)
    {
        var states = KnownAvailabilityValues.States;
        var sources = KnownAvailabilityValues.Sources;
        var reasons = KnownAvailabilityValues.Reasons;
        return dbContext.Set<OperatorAvailabilityEvent>()
            .AsNoTracking()
            .Where(entry => entry.TenantId == tenantId && states.Contains(entry.State) && sources.Contains(entry.Source)
                && (entry.PauseReason == null || reasons.Contains(entry.PauseReason.Value)));
    }
}
