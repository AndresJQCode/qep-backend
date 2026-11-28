using Modules.Wms.Application;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Infrastructure.Realtime;

/// <summary>Lo que el aviso necesita saber de una tarea en un momento: nunca la entidad, para que la instantánea de antes no cambie
/// cuando el agregado muta (spec 2026-11-28 §4.1).</summary>
internal sealed record TaskSnapshot(
    Guid TenantId,
    Guid TaskId,
    string Number,
    Guid WarehouseId,
    WarehouseTaskStatus Status,
    Guid? AssignedMemberId,
    Guid? ClaimedByMemberId,
    bool Urgent,
    WarehouseTaskType Type = WarehouseTaskType.Move)
{
    public static TaskSnapshot Of(WarehouseTask task) =>
        new(
            task.TenantId, task.Id, task.Number, task.WarehouseId.Value, task.Status, task.AssignedMemberId, task.ClaimedByMemberId, task.Urgent,
            task.Type);
}

/// <summary>Un hecho nuevo de la historia de la tarea, visto antes de guardar. <paramref name="MemberId"/> es quien lo hizo (<c>null</c>, el
/// sistema): la unidad de trabajo lo deja fuera del push de la urgente libre.</summary>
internal sealed record TaskEventFact(Guid Id, TaskEventKind Kind, Guid? MemberId = null);

/// <summary>Spec 2026-11-28 §4.3: un <c>wmsTaskChanged { taskId, kind }</c> para un miembro. <see cref="Kind"/> usa los nombres de
/// <see cref="TaskEventKind"/> que la app ya espera.</summary>
internal sealed record LiveTaskNotice(Guid TenantId, Guid TaskId, Guid MemberId, string Kind);

/// <summary>Un aviso de campana (<c>wms.task.notice.v1</c>) para un miembro. <see cref="EventId"/> es el hecho de la historia que lo
/// causó: la llave de deduplicación del consumidor.</summary>
internal sealed record TaskBellNotice(
    Guid TenantId, Guid TaskId, string Number, Guid WarehouseId, Guid MemberId, WmsTaskNoticeKind Kind, Guid EventId);

/// <summary>Spec 2026-11-28 §4.7: una tarea que nadie tiene (<c>Ready</c> y sin asignado) pasó a urgente. Sólo push (no hay a quién ponerle una
/// entrada de la campana) y sólo si el ajuste del tenant lo pide: la unidad de trabajo decide a quién (<see cref="Type"/> da el permiso del
/// tipo de tarea) y deja fuera a <see cref="ActorMemberId"/>, quien hizo el cambio. <see cref="EventId"/> es el hecho de la historia que lo
/// causó: la llave de deduplicación de la entrega.</summary>
internal sealed record FreeUrgentNotice(
    Guid TenantId, Guid TaskId, string Number, Guid WarehouseId, WarehouseTaskType Type, Guid EventId, Guid? ActorMemberId);

internal readonly record struct WarehouseTouch(Guid TenantId, Guid WarehouseId);

internal sealed record TaskNoticePlan(
    IReadOnlyList<LiveTaskNotice> Live,
    IReadOnlyList<TaskBellNotice> Bell,
    IReadOnlySet<WarehouseTouch> Warehouses,
    IReadOnlyList<FreeUrgentNotice> UrgentFree)
{
    public static readonly TaskNoticePlan Empty = new([], [], new HashSet<WarehouseTouch>(), []);

    public bool IsEmpty => Live.Count == 0 && Bell.Count == 0 && Warehouses.Count == 0 && UrgentFree.Count == 0;
}

/// <summary>
/// Spec 2026-11-28 §4.2: qué se avisa y a quién, por la <b>transición</b> entre la instantánea y el estado final, no por el tipo de
/// evento: <c>Assigned</c> sobre una tarea <c>Planned</c> no la deja visible, y <c>Unassigned</c> no cubre la reasignación. «Mis tareas»
/// lista sólo <c>Status = Assigned</c>, así que «te asignaron» se emite cuando la tarea <b>queda</b> asignada a ese miembro. Puro: no
/// toca el contexto ni los publicadores.
/// </summary>
internal static class WmsTaskNoticePlanner
{
    // El avance de líneas lo sondea el tablero (D-6): cada confirmación de cada operario haría recargar a todos los demás.
    private static readonly TaskEventKind[] ProgressOnly = [TaskEventKind.LineConfirmed, TaskEventKind.LineShort, TaskEventKind.LeaseResumed];

    public static TaskNoticePlan Plan(TaskSnapshot? before, TaskSnapshot after, IReadOnlyList<TaskEventFact> events)
    {
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(events);

        var live = new List<LiveTaskNotice>();
        var bell = new List<TaskBellNotice>();

        // Quién la tenía y quién la tiene, antes y después: la instantánea existe porque ClearClaim borra al reclamante.
        var assignedBefore = before is { Status: WarehouseTaskStatus.Assigned } ? before.AssignedMemberId : null;
        var assignedNow = after.Status == WarehouseTaskStatus.Assigned ? after.AssignedMemberId : null;

        // Una transición de estado sin un hecho que asigne no es una asignación: ExpireLease devuelve InProgress a Assigned con el mismo
        // asignado y sólo registra LeaseExpired (§4.2: eso es del tópico de la bodega).
        var assigns = events.Any(value => value.Kind is TaskEventKind.Assigned or TaskEventKind.Published or TaskEventKind.Created);
        var unassigns = events.Any(value => value.Kind is TaskEventKind.Unassigned or TaskEventKind.Assigned);

        // Queda asignada a alguien que no la tenía asignada.
        if (assigns && assignedNow is { } receiver && assignedBefore != receiver)
        {
            AddBoth(receiver, "Assigned", WmsTaskNoticeKind.Assigned, EventOf(events, TaskEventKind.Assigned, TaskEventKind.Published, TaskEventKind.Created));
        }

        // Deja de estarlo sin haber empezado: quitada, o pasada a otra persona. Si sigue asignada a él (retenida, cancelada) el aviso es
        // el de esa transición, más abajo.
        // Unclaimed (el operario suelta su propia tarea) no avisa: lo sabe porque lo hizo.
        if (unassigns && assignedBefore is { } loser && after.AssignedMemberId != loser)
        {
            AddBoth(loser, "Unassigned", WmsTaskNoticeKind.Unassigned, EventOf(events, TaskEventKind.Unassigned, TaskEventKind.Assigned));
        }

        // Reasignada estando en curso: el que la tenía pierde el lease. Sólo en vivo, lo en curso no va a la campana (spec Android §6).
        if (before is { Status: WarehouseTaskStatus.InProgress, ClaimedByMemberId: { } claimant }
            && after.ClaimedByMemberId != claimant
            && after.AssignedMemberId != claimant
            && events.Any(value => value.Kind == TaskEventKind.Assigned))
        {
            live.Add(new LiveTaskNotice(after.TenantId, after.TaskId, claimant, "Unassigned"));
        }

        var involved = new[] { before?.AssignedMemberId, before?.ClaimedByMemberId, after.AssignedMemberId, after.ClaimedByMemberId }
            .OfType<Guid>()
            .Distinct()
            .ToList();
        if (events.Any(value => value.Kind == TaskEventKind.Held))
        {
            live.AddRange(involved.Select(member => new LiveTaskNotice(after.TenantId, after.TaskId, member, "Held")));
        }

        if (events.Any(value => value.Kind == TaskEventKind.Cancelled))
        {
            live.AddRange(involved.Select(member => new LiveTaskNotice(after.TenantId, after.TaskId, member, "Cancelled")));
        }
        else if (events.Any(value => value.Kind == TaskEventKind.LineCancelled))
        {
            // Cancelar la última línea cancela la tarea: con el aviso de la tarea basta.
            live.AddRange(involved.Select(member => new LiveTaskNotice(after.TenantId, after.TaskId, member, "LineCancelled")));
        }

        // Sólo la transición de no urgente a urgente; una urgente libre no avisa a nadie por acá (el push de S4 la resuelve aparte).
        if (events.Any(value => value.Kind == TaskEventKind.PriorityChanged)
            && before is { Urgent: false }
            && after.Urgent
            && assignedNow is { } worker)
        {
            AddBoth(worker, "PriorityChanged", WmsTaskNoticeKind.Urgent, EventOf(events, TaskEventKind.PriorityChanged));
        }

        // Spec §4.7: la misma transición, con la tarea libre. El push sólo si el ajuste del tenant lo pide; eso lo decide la unidad de trabajo.
        var urgentFree = new List<FreeUrgentNotice>();
        if (events.Any(value => value.Kind == TaskEventKind.PriorityChanged)
            && before is { Urgent: false }
            && after is { Urgent: true, Status: WarehouseTaskStatus.Ready, AssignedMemberId: null })
        {
            var cause = events.Last(value => value.Kind == TaskEventKind.PriorityChanged);
            urgentFree.Add(new FreeUrgentNotice(
                after.TenantId, after.TaskId, after.Number, after.WarehouseId, after.Type, cause.Id, cause.MemberId));
        }

        var touchesWarehouse = events.Any(value => !ProgressOnly.Contains(value.Kind));
        var warehouses = new HashSet<WarehouseTouch>();
        if (touchesWarehouse)
        {
            warehouses.Add(new WarehouseTouch(after.TenantId, after.WarehouseId));
        }

        return new TaskNoticePlan(live, bell, warehouses, urgentFree);

        void AddBoth(Guid member, string liveKind, WmsTaskNoticeKind bellKind, Guid eventId)
        {
            live.Add(new LiveTaskNotice(after.TenantId, after.TaskId, member, liveKind));
            bell.Add(new TaskBellNotice(after.TenantId, after.TaskId, after.Number, after.WarehouseId, member, bellKind, eventId));
        }
    }

    // El hecho que causó el aviso: el último de los tipos preferidos, y si no hay, el último que dejó el cambio. Sin hechos (no debería)
    // un id nuevo: el aviso sale una vez igual.
    private static Guid EventOf(IReadOnlyList<TaskEventFact> events, params TaskEventKind[] preferred)
    {
        foreach (var kind in preferred)
        {
            var found = events.LastOrDefault(value => value.Kind == kind);
            if (found is not null)
            {
                return found.Id;
            }
        }

        return events.Count > 0 ? events[^1].Id : Guid.CreateVersion7();
    }
}
