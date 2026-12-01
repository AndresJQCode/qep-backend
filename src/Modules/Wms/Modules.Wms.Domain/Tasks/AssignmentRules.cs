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
        WarehouseTaskType.Move or WarehouseTaskType.Count or WarehouseTaskType.Putaway or WarehouseTaskType.Replenish => Default,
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
