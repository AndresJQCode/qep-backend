namespace Modules.Wms.Domain.Tasks;

/// <summary>Spec 2026-11-30 §5.4 y D-4: lo fijo del motor de asignación automática.</summary>
public static class AutoAssignmentPolicy
{
    /// <summary>D-4 (aprobado): cuánto vale una oferta sin reclamar. Cubre sacar el celular del bolsillo al llegar el push.</summary>
    public static readonly TimeSpan OfferTimeout = TimeSpan.FromMinutes(3);

    /// <summary>El detalle del hecho <c>Unassigned</c> de una oferta que venció sin reclamarse. Lo lee el motor por nombre para el enfriamiento
    /// de 15 min (<see cref="TaskTypePolicy.SkipCooldown"/>): renombrarlo compila y deja de saltar al que la dejó vencer.</summary>
    public const string OfferExpired = "OfferExpired";

    /// <summary>El detalle de una oferta que se soltó porque el operario dejó de estar disponible (pausa, salida, sin señal). Sin enfriamiento:
    /// mientras no esté disponible no recibe ofertas igual.</summary>
    public const string OfferReleased = "OfferReleased";
}

/// <summary>Una tarea que el motor puede ofrecer, con lo que su orden necesita.</summary>
public sealed record AssignmentTaskCandidate(
    Guid TaskId, WarehouseTaskType Type, int Priority, bool Urgent, DateTimeOffset? ReleasedAt, DateTimeOffset? DueAt);

/// <summary>Un operario elegible, con su carga (tareas <c>Assigned</c> a él en la bodega) y desde cuándo está libre.</summary>
public sealed record AssignmentOperatorCandidate(Guid MemberId, int Load, DateTimeOffset IdleSince);

/// <summary>
/// Spec 2026-11-30 §5.3 (D-3, fijas en código): el «motor de reglas» por proceso. Las tareas van como las ve «Siguiente tarea» (el puntaje de
/// <see cref="TaskPriority"/>; desempate por vencimiento con las sin fecha al final, antigüedad en el pool e id), y para cada una el mejor
/// operario es el de menor carga, luego el que lleva más tiempo libre, luego el id. Hoy los cuatro tipos comparten reglas; existe por tipo
/// para que un proceso nuevo (Picking, por ola o zona) cambie las suyas sin tocar los demás. La cercanía está reservada: no hay posición
/// del operario. <b>Un tipo nuevo decide aquí.</b>
/// </summary>
public sealed class AssignmentRules
{
    private static readonly AssignmentRules Default = new();

    private AssignmentRules()
    {
    }

    public static AssignmentRules For(WarehouseTaskType type) => type switch
    {
        WarehouseTaskType.Move or WarehouseTaskType.Count or WarehouseTaskType.Putaway or WarehouseTaskType.Replenish
            or WarehouseTaskType.Pick or WarehouseTaskType.Pack or WarehouseTaskType.Stage or WarehouseTaskType.Exchange
            or WarehouseTaskType.CrossDock => Default,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    public static IReadOnlyList<AssignmentTaskCandidate> OrderTasks(IEnumerable<AssignmentTaskCandidate> tasks, DateTimeOffset now) =>
    [
        .. tasks
            .OrderByDescending(task => TaskPriority.Score(task.Priority, task.Urgent, task.ReleasedAt, task.DueAt, now))
            .ThenBy(task => task.DueAt is null)
            .ThenBy(task => task.DueAt)
            .ThenBy(task => task.ReleasedAt)
            .ThenBy(task => task.TaskId),
    ];

    // De instancia a propósito: es la regla de un proceso, y uno nuevo tendrá la suya.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Per-process rule set.")]
    public IReadOnlyList<AssignmentOperatorCandidate> OrderOperators(IEnumerable<AssignmentOperatorCandidate> operators) =>
        [.. operators.OrderBy(item => item.Load).ThenBy(item => item.IdleSince).ThenBy(item => item.MemberId)];
}

/// <summary>Un par del plan del motor: ofrecer esa tarea a ese operario.</summary>
public sealed record AssignmentOffer(Guid TaskId, Guid MemberId);

/// <summary>
/// Spec 2026-11-30 §5.2 y §5.3: el plan de una pasada del motor por bodega, puro. Recorre las tareas en el orden de sus reglas y le da cada una
/// al mejor operario que todavía no recibió nada en esta pasada (una oferta a la vez por persona), puede hacer ese tipo y no está excluido para
/// esa tarea (la saltó o dejó vencer su oferta hace menos de 15 min, o es el <c>Count</c> de su propia novedad). El plan se lee sin candados:
/// quien lo aplica revalida cada par bajo el candado del operario y el de la tarea.
/// </summary>
public static class AutoAssignmentPlanner
{
    public static IReadOnlyList<AssignmentOffer> Plan(
        IEnumerable<AssignmentTaskCandidate> tasks,
        IEnumerable<AssignmentOperatorCandidate> operators,
        Func<Guid, WarehouseTaskType, bool> canDo,
        Func<Guid, Guid, bool> excluded,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(operators);
        ArgumentNullException.ThrowIfNull(canDo);
        ArgumentNullException.ThrowIfNull(excluded);

        var free = operators.ToList();
        var offers = new List<AssignmentOffer>();
        foreach (var task in AssignmentRules.OrderTasks(tasks, now))
        {
            if (free.Count == 0)
            {
                break;
            }

            var ranked = AssignmentRules.For(task.Type)
                .OrderOperators(free.Where(item => canDo(item.MemberId, task.Type) && !excluded(task.TaskId, item.MemberId)));
            if (ranked.Count == 0)
            {
                continue;
            }

            var best = ranked[0];
            offers.Add(new AssignmentOffer(task.TaskId, best.MemberId));
            free.Remove(best);
        }

        return offers;
    }

    /// <summary>
    /// Revisión I-1: cuándo vale la pena volver a mirar la bodega. Una tarea que quedó sin oferta porque un operario que sí podría hacerla está
    /// en enfriamiento para ella deja de estar excluida en <paramref name="exclusions"/>[(tarea, operario)]; el menor de esos momentos es el
    /// siguiente. Una exclusión sin fin (<c>null</c>: el <c>Count</c> de su propia novedad) no cuenta. <c>null</c> = nada que esperar.
    /// </summary>
    public static DateTimeOffset? RetryAt(
        IEnumerable<AssignmentTaskCandidate> tasks,
        IEnumerable<AssignmentOperatorCandidate> operators,
        IReadOnlyCollection<AssignmentOffer> offers,
        Func<Guid, WarehouseTaskType, bool> canDo,
        IReadOnlyDictionary<(Guid TaskId, Guid MemberId), DateTimeOffset?> exclusions)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(operators);
        ArgumentNullException.ThrowIfNull(offers);
        ArgumentNullException.ThrowIfNull(canDo);
        ArgumentNullException.ThrowIfNull(exclusions);

        var offered = offers.Select(offer => offer.TaskId).ToHashSet();
        var members = operators.Select(item => item.MemberId).ToList();
        DateTimeOffset? earliest = null;
        foreach (var task in tasks.Where(task => !offered.Contains(task.TaskId)))
        {
            foreach (var member in members.Where(member => canDo(member, task.Type)))
            {
                if (exclusions.TryGetValue((task.TaskId, member), out var until) && until is { } end && (earliest is null || end < earliest))
                {
                    earliest = end;
                }
            }
        }

        return earliest;
    }
}
