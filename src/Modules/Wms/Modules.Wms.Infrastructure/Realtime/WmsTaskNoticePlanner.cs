using Modules.Wms.Application;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Infrastructure.Realtime;

/// <summary>Lo que el aviso necesita saber de una tarea en un momento: nunca la entidad, para que la instantánea de antes no cambie
/// cuando el agregado muta (spec 2026-11-28 §4.1).</summary>
/// <param name="Offered">Spec 2026-11-30 §7.3 (R4): si tenía una oferta automática pendiente (<c>offer_expires_at</c> no nulo). El tablero de
/// operarios la dibuja, así que hacerla, retirarla o aceptarla lo relee.</param>
internal sealed record TaskSnapshot(
    Guid TenantId,
    Guid TaskId,
    string Number,
    Guid WarehouseId,
    WarehouseTaskStatus Status,
    Guid? AssignedMemberId,
    Guid? ClaimedByMemberId,
    bool Urgent,
    WarehouseTaskType Type = WarehouseTaskType.Move,
    bool Offered = false)
{
    public static TaskSnapshot Of(WarehouseTask task) =>
        new(
            task.TenantId, task.Id, task.Number, task.WarehouseId.Value, task.Status, task.AssignedMemberId, task.ClaimedByMemberId, task.Urgent,
            task.Type, task.OfferExpiresAt is not null);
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

/// <summary>Un operario cuya «tarea en curso» cambió: el tablero de la bodega de su turno también se relee (revisión M-2).</summary>
internal readonly record struct MemberTouch(Guid TenantId, Guid MemberId);

/// <param name="OperatorBoards">Spec 2026-11-30 §7.4: las bodegas cuya «tarea en curso» de algún operario cambió (alguien la tomó, la
/// cerró o la soltó): su tablero de operarios (<c>wms:operators:{id}</c>) se relee. <c>null</c> es ninguna.</param>
/// <param name="OperatorWorkers">Los operarios de esos cambios (el que la tenía y el que la tiene). La unidad de trabajo resuelve la bodega
/// de su turno tras el commit, porque puede no ser la de la tarea. <c>null</c> es ninguno.</param>
internal sealed record TaskNoticePlan(
    IReadOnlyList<LiveTaskNotice> Live,
    IReadOnlyList<TaskBellNotice> Bell,
    IReadOnlySet<WarehouseTouch> Warehouses,
    IReadOnlyList<FreeUrgentNotice> UrgentFree,
    IReadOnlySet<WarehouseTouch>? OperatorBoards = null,
    IReadOnlySet<MemberTouch>? OperatorWorkers = null)
{
    public static readonly TaskNoticePlan Empty = new([], [], new HashSet<WarehouseTouch>(), []);

    public IReadOnlySet<WarehouseTouch> OperatorBoards { get; } = OperatorBoards ?? new HashSet<WarehouseTouch>();

    public IReadOnlySet<MemberTouch> OperatorWorkers { get; } = OperatorWorkers ?? new HashSet<MemberTouch>();

    public bool IsEmpty => Live.Count == 0 && Bell.Count == 0 && Warehouses.Count == 0 && UrgentFree.Count == 0 && OperatorBoards.Count == 0;
}

/// <summary>Spec 2026-11-30 §7.4: lo que el aviso necesita de la fila de disponibilidad de un operario en un momento.</summary>
/// <param name="SignalLost">Spec §6.3 (R3): si estaba «Sin señal» (<c>signal_lost_at</c> no nulo). Cambia lo que el tablero dibuja sin
/// subir la versión.</param>
/// <param name="Available">Spec §5.4 (R4): si estaba <c>Available</c>; con señal y bodega es lo que lo deja elegible para el motor.</param>
internal sealed record AvailabilitySnapshot(
    Guid TenantId, Guid MemberId, Guid? WarehouseId, long Version, bool SignalLost = false, bool Available = false);

/// <summary>Spec §5.4 (R4): una bodega que el motor tiene que mirar. <see cref="Type"/> es el tipo de la tarea que quedó libre (sólo cuenta si
/// ese tipo está en <c>Automatic</c>); <c>null</c> es un operario que quedó elegible (cuenta si algún tipo lo está).</summary>
internal sealed record AssignmentWakeup(Guid TenantId, Guid WarehouseId, WarehouseTaskType? Type);

/// <summary>
/// Spec 2026-11-30 §5.4 (R4): qué despierta al motor, por transición entre la instantánea y el estado final (como los avisos). Una tarea que
/// <b>queda</b> <c>Ready</c> sin asignado (nace, se publica, se desbloquea, se le quita la asignación, se suelta, vence su lease o su oferta);
/// un operario que <b>queda</b> elegible (pasa a <c>Available</c>, cambia de bodega estando disponible o recupera la señal) o que suelta o
/// cierra su tarea en curso; y un operario que <b>deja</b> de ser elegible, para que el motor suelte su oferta pendiente (el barrido de señal no
/// puede bloquear tareas). Puro: la unidad de trabajo filtra después por los modos del tenant.
/// </summary>
internal static class WmsAssignmentWakeupPlanner
{
    public static IReadOnlyList<AssignmentWakeup> Plan(
        IEnumerable<(TaskSnapshot? Before, TaskSnapshot After)> tasks,
        IEnumerable<(AvailabilitySnapshot? Before, AvailabilitySnapshot After)> rows)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(rows);

        var wakeups = new List<AssignmentWakeup>();
        foreach (var (before, after) in tasks)
        {
            if (IsFree(after) && (before is null || !IsFree(before)))
            {
                wakeups.Add(new AssignmentWakeup(after.TenantId, after.WarehouseId, after.Type));
            }

            var workerBefore = before is { Status: WarehouseTaskStatus.InProgress } ? before.ClaimedByMemberId : null;
            var workerNow = after.Status == WarehouseTaskStatus.InProgress ? after.ClaimedByMemberId : null;
            if (workerBefore is not null && workerBefore != workerNow)
            {
                wakeups.Add(new AssignmentWakeup(after.TenantId, after.WarehouseId, null));
            }
        }

        foreach (var (before, after) in rows)
        {
            if (after.WarehouseId is { } warehouse && IsEligible(after)
                && (before is null || !IsEligible(before) || before.WarehouseId != after.WarehouseId))
            {
                wakeups.Add(new AssignmentWakeup(after.TenantId, warehouse, null));
            }

            // Deja de ser elegible en la bodega donde lo era (pausa, sale, pierde señal o se va): el motor suelta su oferta pendiente.
            if (before is { WarehouseId: { } left } && IsEligible(before)
                && (!IsEligible(after) || after.WarehouseId != left))
            {
                wakeups.Add(new AssignmentWakeup(after.TenantId, left, null));
            }
        }

        return [.. wakeups.Distinct()];
    }

    private static bool IsFree(TaskSnapshot task) => task.Status == WarehouseTaskStatus.Ready && task.AssignedMemberId is null;

    private static bool IsEligible(AvailabilitySnapshot row) => row.Available && !row.SignalLost && row.WarehouseId is not null;
}

/// <summary>Un <c>wmsAvailabilityChanged { version }</c> para todos los dispositivos de un miembro.</summary>
internal sealed record MemberAvailabilityNotice(Guid TenantId, Guid MemberId, long Version);

internal sealed record AvailabilityNoticePlan(IReadOnlyList<MemberAvailabilityNotice> Members, IReadOnlySet<WarehouseTouch> Boards)
{
    public static readonly AvailabilityNoticePlan Empty = new([], new HashSet<WarehouseTouch>());
}

/// <summary>
/// Spec 2026-11-30 §7.4: un cambio efectivo del estado de un operario (la <c>version</c> subió, o la fila nació) avisa a sus dispositivos con
/// la versión nueva y al tablero de la bodega de antes y de la de ahora (pasarse de bodega lo quita de una y lo pone en la otra). Sin
/// cambio de versión no hay aviso. Puro, como <see cref="WmsTaskNoticePlanner"/>.
/// </summary>
internal static class WmsAvailabilityNoticePlanner
{
    public static AvailabilityNoticePlan Plan(AvailabilitySnapshot? before, AvailabilitySnapshot after)
    {
        ArgumentNullException.ThrowIfNull(after);

        if (before is not null && before.Version == after.Version)
        {
            // Spec §6.3 (R3): perder o recuperar la señal no es un cambio de estado (sin aviso al miembro, que además no está), pero el
            // tablero dibuja «Sin señal» y tiene que releer.
            return before.SignalLost != after.SignalLost && after.WarehouseId is { } board
                ? new AvailabilityNoticePlan([], new HashSet<WarehouseTouch> { new(after.TenantId, board) })
                : AvailabilityNoticePlan.Empty;
        }

        var boards = new HashSet<WarehouseTouch>();
        foreach (var warehouse in new[] { before?.WarehouseId, after.WarehouseId })
        {
            if (warehouse is { } id)
            {
                boards.Add(new WarehouseTouch(after.TenantId, id));
            }
        }

        return new AvailabilityNoticePlan([new MemberAvailabilityNotice(after.TenantId, after.MemberId, after.Version)], boards);
    }

    /// <summary>
    /// Revisión M-2: los tableros que se releen tras un commit, sin repetir: los de los cambios de estado, los de la bodega de cada tarea
    /// cuya «tarea en curso» cambió y los de la bodega del turno de esos operarios (un operario puede tomar con <c>next</c> una tarea de
    /// otra bodega, y el tablero que lo muestra es el de su turno).
    /// </summary>
    public static IReadOnlySet<WarehouseTouch> OperatorBoards(
        IReadOnlySet<WarehouseTouch> availabilityBoards, IReadOnlySet<WarehouseTouch> taskBoards, IEnumerable<WarehouseTouch> shiftBoards)
    {
        ArgumentNullException.ThrowIfNull(availabilityBoards);
        ArgumentNullException.ThrowIfNull(taskBoards);
        ArgumentNullException.ThrowIfNull(shiftBoards);

        var boards = new HashSet<WarehouseTouch>(availabilityBoards);
        boards.UnionWith(taskBoards);
        boards.UnionWith(shiftBoards);
        return boards;
    }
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
    // Tomar (T6) también es avance de una línea.
    private static readonly TaskEventKind[] ProgressOnly =
        [
            TaskEventKind.LineConfirmed, TaskEventKind.LineShort, TaskEventKind.LeaseResumed, TaskEventKind.LineTaken,
            // T7 §5.13: abrir, cerrar y vaciar una placa también son avance del empaque.
            TaskEventKind.HandlingUnitOpened, TaskEventKind.HandlingUnitClosed, TaskEventKind.LineUnpacked,
        ];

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

        // Reasignada estando en curso (o en NeedsRecovery, T6: es la misma recuperación): el que la tenía pierde el lease. Sólo en vivo, lo
        // en curso no va a la campana (spec Android §6).
        if (before is { Status: WarehouseTaskStatus.InProgress or WarehouseTaskStatus.NeedsRecovery, ClaimedByMemberId: { } claimant }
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

        // Spec 2026-12-01 §6.2: sin latido la app ya no pregunta si sigue teniendo la tarea, así que el reclamante oye que la perdió. Sólo en
        // vivo (lo en curso no va a la campana). El barrido venció su lease: ExpireLease conserva al reclamante, la instantánea lo trae.
        if (before is { Status: WarehouseTaskStatus.InProgress, ClaimedByMemberId: { } expired }
            && after.Status != WarehouseTaskStatus.InProgress
            && events.Any(value => value.Kind == TaskEventKind.LeaseExpired))
        {
            live.Add(new LiveTaskNotice(after.TenantId, after.TaskId, expired, "LeaseExpired"));
        }

        // T6 V-4 (aprobada por el owner, 2026-12-01): el reclamo venció con mercancía en la mano. No hay LeaseExpired, así que el
        // reclamante oye «NeedsRecovery»: la tarea sigue siendo suya y la app le pide retomarla. Sólo en vivo. Revisión final: también desde
        // Ready o Assigned, cuando la toma tardía de quien está ocupado en otra la deja así (KeepStockInHandWithItsClaimant conserva el
        // reclamo).
        if (before is { Status: not WarehouseTaskStatus.NeedsRecovery }
            && after is { Status: WarehouseTaskStatus.NeedsRecovery, ClaimedByMemberId: { } holder }
            && events.Any(value => value.Kind == TaskEventKind.NeedsRecovery))
        {
            live.Add(new LiveTaskNotice(after.TenantId, after.TaskId, holder, "NeedsRecovery"));
        }

        // Otra persona tomó la tarea cuyo reclamo vencido él conservaba: desde ahí ya no es reanudable.
        if (before is { ClaimedByMemberId: { } former } && before.Status != WarehouseTaskStatus.InProgress
            && after is { Status: WarehouseTaskStatus.InProgress } && after.ClaimedByMemberId != former
            && events.Any(value => value.Kind == TaskEventKind.Claimed))
        {
            live.Add(new LiveTaskNotice(after.TenantId, after.TaskId, former, "Claimed"));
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

        // Spec 2026-11-30 §7.4: la «tarea en curso» de alguien cambió (la tomó, la cerró, la soltó o pasó a otra persona). El avance de
        // líneas no la cambia.
        var workerBefore = before is { Status: WarehouseTaskStatus.InProgress } ? before.ClaimedByMemberId : null;
        var workerNow = after.Status == WarehouseTaskStatus.InProgress ? after.ClaimedByMemberId : null;
        var operatorBoards = new HashSet<WarehouseTouch>();
        var operatorWorkers = new HashSet<MemberTouch>();
        if (workerBefore != workerNow)
        {
            operatorBoards.Add(new WarehouseTouch(after.TenantId, after.WarehouseId));
            foreach (var operatorId in new[] { workerBefore, workerNow })
            {
                if (operatorId is { } id)
                {
                    operatorWorkers.Add(new MemberTouch(after.TenantId, id));
                }
            }
        }

        // R4: la oferta pendiente que el tablero dibuja apareció o se fue (se hizo, venció, se soltó, se aceptó o la reasignó un supervisor).
        var offeredBefore = before is { Offered: true } ? before.AssignedMemberId : null;
        var offeredNow = after.Offered ? after.AssignedMemberId : null;
        if (offeredBefore != offeredNow)
        {
            operatorBoards.Add(new WarehouseTouch(after.TenantId, after.WarehouseId));
            foreach (var operatorId in new[] { offeredBefore, offeredNow })
            {
                if (operatorId is { } id)
                {
                    operatorWorkers.Add(new MemberTouch(after.TenantId, id));
                }
            }
        }

        return new TaskNoticePlan(live, bell, warehouses, urgentFree, operatorBoards, operatorWorkers);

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
