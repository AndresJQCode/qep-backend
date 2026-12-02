namespace Modules.Wms.Infrastructure.Realtime;

/// <summary>
/// Spec 2026-11-28 §4.1: lo que una unidad de trabajo vio de las tareas, hasta su commit. La instantánea de «antes» se guarda <b>la
/// primera vez</b> que la unidad ve la tarea y no se pisa: <c>FlushAsync</c> guarda sin commitear (<c>CreateMoveTask</c>,
/// <c>ReportIncident</c>) y, tras un guardado, EF reinicia los valores originales, así que el segundo guardado ya ve el estado
/// intermedio. Si la transacción se deshace o se dispone sin guardar, <see cref="Clear"/> lo descarta y no sale nada.
/// </summary>
internal sealed class WmsTaskNoticeBuffer
{
    private readonly Dictionary<Guid, TaskSnapshot?> _before = [];
    private readonly Dictionary<Guid, List<TaskEventFact>> _events = [];

    // Spec 2026-11-30 §7.4: la fila de disponibilidad de cada operario, con el mismo criterio (la primera instantánea manda).
    private readonly Dictionary<(Guid TenantId, Guid MemberId), AvailabilitySnapshot?> _availabilityBefore = [];

    public bool IsEmpty => _before.Count == 0 && _availabilityBefore.Count == 0;

    /// <param name="before">Se evalúa sólo la primera vez que se ve la fila; <c>null</c> es una fila nueva.</param>
    public void ObserveAvailability((Guid TenantId, Guid MemberId) key, Func<AvailabilitySnapshot?> before)
    {
        ArgumentNullException.ThrowIfNull(before);
        _availabilityBefore.TryAdd(key, before());
    }

    /// <param name="finalOf">El estado final de la fila al commit; <c>null</c> si ya no está rastreada.</param>
    public AvailabilityNoticePlan PlanAvailability(Func<(Guid TenantId, Guid MemberId), AvailabilitySnapshot?> finalOf)
    {
        ArgumentNullException.ThrowIfNull(finalOf);

        var members = new List<MemberAvailabilityNotice>();
        var boards = new HashSet<WarehouseTouch>();
        foreach (var (key, before) in _availabilityBefore)
        {
            if (finalOf(key) is not { } after)
            {
                continue;
            }

            var plan = WmsAvailabilityNoticePlanner.Plan(before, after);
            members.AddRange(plan.Members);
            boards.UnionWith(plan.Boards);
        }

        return new AvailabilityNoticePlan(members, boards);
    }

    /// <summary>Spec 2026-11-30 §5.4 (R4): las bodegas que el motor tiene que mirar, con las mismas instantáneas de «antes» que los avisos.</summary>
    public IReadOnlyList<AssignmentWakeup> PlanWakeups(
        Func<Guid, TaskSnapshot?> taskFinalOf, Func<(Guid TenantId, Guid MemberId), AvailabilitySnapshot?> availabilityFinalOf)
    {
        ArgumentNullException.ThrowIfNull(taskFinalOf);
        ArgumentNullException.ThrowIfNull(availabilityFinalOf);

        var tasks = _before
            .Select(pair => (Before: pair.Value, After: taskFinalOf(pair.Key)))
            .Where(pair => pair.After is not null)
            .Select(pair => (pair.Before, pair.After!));
        var rows = _availabilityBefore
            .Select(pair => (Before: pair.Value, After: availabilityFinalOf(pair.Key)))
            .Where(pair => pair.After is not null)
            .Select(pair => (pair.Before, pair.After!));
        return WmsAssignmentWakeupPlanner.Plan(tasks, rows);
    }

    /// <param name="before">Se evalúa sólo la primera vez que se ve la tarea; <c>null</c> es una tarea nueva.</param>
    public void Observe(Guid taskId, Func<TaskSnapshot?> before, IEnumerable<TaskEventFact> newEvents)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(newEvents);

        if (!_before.ContainsKey(taskId))
        {
            _before[taskId] = before();
            _events[taskId] = [];
        }

        var seen = _events[taskId];
        foreach (var fact in newEvents)
        {
            if (!seen.Exists(value => value.Id == fact.Id))
            {
                seen.Add(fact);
            }
        }
    }

    public int EventCountOf(Guid taskId) => _events.TryGetValue(taskId, out var seen) ? seen.Count : 0;

    /// <param name="finalOf">El estado final de la tarea, al commit; <c>null</c> si ya no está rastreada (no hay nada que avisar).</param>
    public TaskNoticePlan Plan(Func<Guid, TaskSnapshot?> finalOf)
    {
        ArgumentNullException.ThrowIfNull(finalOf);

        if (_before.Count == 0)
        {
            return TaskNoticePlan.Empty;
        }

        var live = new List<LiveTaskNotice>();
        var bell = new List<TaskBellNotice>();
        var warehouses = new HashSet<WarehouseTouch>();
        var urgentFree = new List<FreeUrgentNotice>();
        var operatorBoards = new HashSet<WarehouseTouch>();
        var operatorWorkers = new HashSet<MemberTouch>();
        foreach (var (taskId, before) in _before)
        {
            if (finalOf(taskId) is not { } after)
            {
                continue;
            }

            var plan = WmsTaskNoticePlanner.Plan(before, after, _events[taskId]);
            live.AddRange(plan.Live);
            bell.AddRange(plan.Bell);
            warehouses.UnionWith(plan.Warehouses);
            urgentFree.AddRange(plan.UrgentFree);
            operatorBoards.UnionWith(plan.OperatorBoards);
            operatorWorkers.UnionWith(plan.OperatorWorkers);
        }

        return new TaskNoticePlan(live, bell, warehouses, urgentFree, operatorBoards, operatorWorkers);
    }

    public void Clear()
    {
        _before.Clear();
        _events.Clear();
        _availabilityBefore.Clear();
    }
}
