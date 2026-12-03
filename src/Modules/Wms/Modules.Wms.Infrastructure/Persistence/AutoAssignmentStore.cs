using Microsoft.EntityFrameworkCore;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>Una bodega que este motor tomó del despertador: <see cref="RequestedAt"/> es el pedido que atiende.</summary>
internal sealed record ClaimedWakeup(Guid TenantId, Guid WarehouseId, DateTimeOffset RequestedAt);

/// <summary>Una oferta pendiente: su tarea y a quién se le ofreció.</summary>
internal sealed record PendingOffer(Guid TenantId, Guid TaskId, Guid MemberId);

/// <summary>
/// Spec 2026-11-30 §5.2 y §5.4 (R4): el SQL del motor de asignación. Todo lo que lee para planear va <b>sin candados</b> (la revalidación es
/// bajo el candado del operario y el de la tarea, en ese orden); lo único que bloquea es el despertador, con <c>SKIP LOCKED</c> y una marca
/// <c>claimed_until</c> para que dos pods no corran la misma bodega. Lee <c>wms.incidents</c> por nombre de columna como
/// <c>LockNextCandidateAsync</c>. Sólo tipos y estados que este build conoce (<see cref="KnownTaskValues"/>).
/// </summary>
internal sealed class AutoAssignmentStore(WmsDbContext dbContext)
{
    /// <summary>Cuánto dura la marca de una bodega tomada: si el pod muere a mitad, otro la retoma pasado este tiempo.</summary>
    public static readonly TimeSpan ClaimLease = TimeSpan.FromSeconds(60);

    /// <summary>Toma hasta <paramref name="limit"/> bodegas pedidas y sin marca vigente, y les pone la marca. Exige la transacción abierta: la
    /// marca se confirma con ella, así que vale aunque cada par se aplique después en su propia transacción.</summary>
    public async Task<IReadOnlyList<ClaimedWakeup>> ClaimWakeupsAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken)
    {
        EnsureTransaction(nameof(ClaimWakeupsAsync));
        var claimed = await dbContext.Database
            .SqlQuery<ClaimedWakeup>(
                $"""
                SELECT w.tenant_id AS "TenantId", w.warehouse_id AS "WarehouseId", w.requested_at AS "RequestedAt"
                FROM wms.assignment_wakeups w
                WHERE w.claimed_until IS NULL OR w.claimed_until < {now}
                ORDER BY w.requested_at
                LIMIT {limit}
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);
        var until = now + ClaimLease;
        foreach (var wakeup in claimed)
        {
            await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"""
                UPDATE wms.assignment_wakeups SET claimed_until = {until}
                WHERE tenant_id = {wakeup.TenantId} AND warehouse_id = {wakeup.WarehouseId}
                """,
                cancellationToken);
        }

        return claimed;
    }

    /// <summary>Al terminar una bodega: si nadie la volvió a pedir mientras corría y no hay nada que esperar, se borra. Si la volvieron a pedir,
    /// se suelta la marca (la próxima pasada la mira ya). Con <paramref name="retryAt"/> (un par que no se pudo aplicar, una falla de
    /// alcanzabilidad o el fin de un enfriamiento; revisión I-1) la fila se queda con la marca hasta ese momento, en vez de borrarse con
    /// trabajo pendiente.</summary>
    public async Task FinishAsync(ClaimedWakeup wakeup, DateTimeOffset? retryAt, CancellationToken cancellationToken)
    {
        if (retryAt is null)
        {
            var deleted = await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"""
                DELETE FROM wms.assignment_wakeups
                WHERE tenant_id = {wakeup.TenantId} AND warehouse_id = {wakeup.WarehouseId} AND requested_at = {wakeup.RequestedAt}
                """,
                cancellationToken);
            if (deleted > 0)
            {
                return;
            }
        }

        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"""
            UPDATE wms.assignment_wakeups
            SET claimed_until = CASE WHEN requested_at = {wakeup.RequestedAt} THEN {retryAt} ELSE NULL END
            WHERE tenant_id = {wakeup.TenantId} AND warehouse_id = {wakeup.WarehouseId}
            """,
            cancellationToken);
    }

    /// <summary>
    /// Revisión I-1: la reconciliación. Pide (sin pisar un pedido que ya existe: <c>ON CONFLICT DO NOTHING</c>) cada bodega que tiene tareas
    /// <c>Ready</c> sin asignado de un tipo en <c>Automatic</c> y al menos un operario disponible ahí con señal. Así ningún caso depende de que
    /// alguien escriba el despertador: un despertador perdido, un operario inalcanzable que vuelve antes del umbral de señal o una escritura
    /// futura que no pase por la unidad de trabajo. En orden de clave, para que dos réplicas no se traben insertando las mismas filas.
    /// La fila nace marcada hasta <paramref name="lookAt"/>: si la bodega no tiene a quién ofrecer, la reconciliación la volvería a pedir en cada
    /// pasada, y como el <c>INSERT</c> timbra, eso sería un bucle. Devuelve cuántas bodegas pidió.
    /// </summary>
    public Task<int> ReconcileAsync(DateTimeOffset now, DateTimeOffset lookAt, CancellationToken cancellationToken)
    {
        var types = KnownTaskValues.TypeNames;
        return dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO wms.assignment_wakeups (tenant_id, warehouse_id, requested_at, claimed_until)
            SELECT DISTINCT t.tenant_id, t.warehouse_id, {now}::timestamptz, {lookAt}::timestamptz
            FROM wms.tasks t
            JOIN wms.task_assignment_modes m ON m.tenant_id = t.tenant_id AND m.task_type = t.type AND m.mode = 'Automatic'
            WHERE t.status = 'Ready' AND t.assigned_member_id IS NULL AND t.type = ANY({types})
              AND EXISTS (SELECT 1 FROM wms.operator_availability a
                           WHERE a.tenant_id = t.tenant_id AND a.warehouse_id = t.warehouse_id
                             AND a.state = 'Available' AND a.signal_lost_at IS NULL)
            ORDER BY t.tenant_id, t.warehouse_id
            ON CONFLICT (tenant_id, warehouse_id) DO NOTHING
            """,
            cancellationToken);
    }

    /// <summary>Los tipos que el tenant tiene en <c>Automatic</c> (sin fila un tipo vale su default, que hoy es <c>Free</c> para todos).</summary>
    public async Task<HashSet<WarehouseTaskType>> AutomaticTypesAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var known = KnownTaskValues.Types;
        var configured = await dbContext.Set<TaskAssignmentModeSetting>().AsNoTracking()
            .Where(row => row.TenantId == tenantId && known.Contains(row.TaskType))
            .Select(row => new { row.TaskType, row.Mode })
            .ToListAsync(cancellationToken);
        var rows = configured.ToDictionary(row => row.TaskType, row => row.Mode);
        return
        [
            .. KnownTaskValues.Types.Where(type =>
                (rows.TryGetValue(type, out var mode) ? mode : AssignmentModePolicy.Default(type)) == TaskAssignmentMode.Automatic),
        ];
    }

    /// <summary>Las tareas <c>Ready</c> sin asignado de la bodega, de esos tipos: lo que el motor puede ofrecer. Las más antiguas en el pool
    /// hasta un tope; el orden fino lo pone <see cref="AssignmentRules.OrderTasks"/>.</summary>
    public async Task<IReadOnlyList<AssignmentTaskCandidate>> ListFreeTasksAsync(
        Guid tenantId, Guid warehouseId, IReadOnlyCollection<WarehouseTaskType> types, int limit, CancellationToken cancellationToken)
    {
        var names = types.Select(type => type.ToString()).ToArray();
        var rows = await dbContext.Database
            .SqlQuery<FreeTaskRow>(
                $"""
                SELECT t.id AS "TaskId", t.type AS "Type", t.priority::int AS "Priority", t.urgent AS "Urgent",
                       t.released_at AS "ReleasedAt", t.due_at AS "DueAt"
                FROM wms.tasks t
                WHERE t.tenant_id = {tenantId} AND t.warehouse_id = {warehouseId}
                  AND t.status = 'Ready' AND t.assigned_member_id IS NULL AND t.type = ANY({names})
                ORDER BY t.released_at NULLS LAST, t.id
                LIMIT {limit}
                """)
            .ToListAsync(cancellationToken);
        return [.. rows.Select(row => new AssignmentTaskCandidate(
            row.TaskId, Enum.Parse<WarehouseTaskType>(row.Type), row.Priority, row.Urgent, row.ReleasedAt, row.DueAt))];
    }

    /// <summary>
    /// Spec §5.2.1, §5.2.2 y §5.3: los operarios disponibles en la bodega, con señal, sin tarea en curso y sin oferta pendiente, con su
    /// carga (tareas <c>Assigned</c> a ellos en la bodega) y desde cuándo están libres (lo más reciente entre su último cambio de estado y
    /// su último <c>Completed</c>). Con <paramref name="memberId"/> mira sólo a ese: es la revalidación bajo su candado. T6 V-2 (a): quien
    /// tiene mercancía en la mano (reclamante de una <c>NeedsRecovery</c>) tampoco es elegible.
    /// </summary>
    public async Task<IReadOnlyList<AssignmentOperatorCandidate>> ListEligibleOperatorsAsync(
        Guid tenantId, Guid warehouseId, Guid? memberId, CancellationToken cancellationToken) =>
        await dbContext.Database
            .SqlQuery<AssignmentOperatorCandidate>(
                $"""
                SELECT a.member_id AS "MemberId",
                       (SELECT count(*) FROM wms.tasks l
                         WHERE l.tenant_id = a.tenant_id AND l.warehouse_id = a.warehouse_id
                           AND l.status = 'Assigned' AND l.assigned_member_id = a.member_id)::int AS "Load",
                       GREATEST(a.changed_at, COALESCE(
                         (SELECT max(e.recorded_at) FROM wms.task_events e
                           WHERE e.tenant_id = a.tenant_id AND e.member_id = a.member_id AND e.kind = 'Completed'),
                         a.changed_at)) AS "IdleSince"
                FROM wms.operator_availability a
                WHERE a.tenant_id = {tenantId} AND a.warehouse_id = {warehouseId}
                  AND ({memberId}::uuid IS NULL OR a.member_id = {memberId})
                  AND a.state = 'Available' AND a.signal_lost_at IS NULL
                  AND NOT EXISTS (SELECT 1 FROM wms.tasks p
                                   WHERE p.tenant_id = a.tenant_id AND p.status IN ('InProgress', 'NeedsRecovery')
                                     AND p.claimed_by_member_id = a.member_id)
                  AND NOT EXISTS (SELECT 1 FROM wms.tasks o
                                   WHERE o.tenant_id = a.tenant_id AND o.status = 'Assigned' AND o.assigned_member_id = a.member_id
                                     AND o.offer_expires_at IS NOT NULL)
                """)
            .ToListAsync(cancellationToken);

    /// <summary>
    /// Spec §5.2.5: los pares (tarea, operario) que el motor no debe ofrecer: el operario saltó la tarea (<c>Unclaimed</c> con
    /// <c>Skipped</c>) o dejó vencer su oferta (<c>Unassigned</c> con <see cref="AutoAssignmentPolicy.OfferExpired"/>) hace menos de
    /// <see cref="TaskTypePolicy.SkipCooldown"/>, o la tarea es el <c>Count</c> que verifica una novedad que él reportó. El valor es hasta
    /// cuándo dura (revisión I-1: el fin del enfriamiento es cuándo volver a mirar); <c>null</c> = para siempre (la novedad propia).
    /// </summary>
    public async Task<Dictionary<(Guid TaskId, Guid MemberId), DateTimeOffset?>> ListExclusionsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> taskIds, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (taskIds.Count == 0)
        {
            return [];
        }

        var ids = taskIds.ToArray();
        var since = now - TaskTypePolicy.SkipCooldown;
        var expired = AutoAssignmentPolicy.OfferExpired;
        var rows = await dbContext.Database
            .SqlQuery<ExclusionRow>(
                $"""
                SELECT e.task_id AS "TaskId", e.member_id AS "MemberId", max(e.occurred_at) AS "Since"
                FROM wms.task_events e
                WHERE e.tenant_id = {tenantId} AND e.task_id = ANY({ids}) AND e.member_id IS NOT NULL AND e.occurred_at > {since}
                  AND ((e.kind = 'Unclaimed' AND e.detail = 'Skipped') OR (e.kind = 'Unassigned' AND e.detail = {expired}))
                GROUP BY e.task_id, e.member_id
                UNION ALL
                SELECT i.verification_task_id AS "TaskId", i.reported_by AS "MemberId", NULL::timestamptz AS "Since"
                FROM wms.incidents i
                WHERE i.tenant_id = {tenantId} AND i.verification_task_id = ANY({ids})
                """)
            .ToListAsync(cancellationToken);

        var found = new Dictionary<(Guid TaskId, Guid MemberId), DateTimeOffset?>();
        foreach (var row in rows)
        {
            var key = (row.TaskId, row.MemberId);
            DateTimeOffset? until = row.Since is { } at ? at + TaskTypePolicy.SkipCooldown : null;
            // Para siempre gana; entre dos enfriamientos, el que termina después.
            if (found.TryGetValue(key, out var known))
            {
                found[key] = known is null || until is null ? null : (known > until ? known : until);
            }
            else
            {
                found[key] = until;
            }
        }

        return found;
    }

    /// <summary>Las ofertas pendientes de la bodega cuyo operario ya no es elegible ahí (pausó, salió, perdió la señal o se fue a otra bodega).</summary>
    public async Task<IReadOnlyList<PendingOffer>> ListOffersToReleaseAsync(
        Guid tenantId, Guid warehouseId, CancellationToken cancellationToken) =>
        await dbContext.Database
            .SqlQuery<PendingOffer>(
                $"""
                SELECT t.tenant_id AS "TenantId", t.id AS "TaskId", t.assigned_member_id AS "MemberId"
                FROM wms.tasks t
                WHERE t.tenant_id = {tenantId} AND t.warehouse_id = {warehouseId}
                  AND t.status = 'Assigned' AND t.offer_expires_at IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM wms.operator_availability a
                                   WHERE a.tenant_id = t.tenant_id AND a.member_id = t.assigned_member_id
                                     AND a.warehouse_id = t.warehouse_id AND a.state = 'Available' AND a.signal_lost_at IS NULL)
                ORDER BY t.id
                """)
            .ToListAsync(cancellationToken);

    /// <summary>Hasta <paramref name="limit"/> ofertas vencidas, de cualquier tenant, sin bloquearlas: quien las retira toma primero el candado
    /// del operario y después el de la tarea, y vuelve a mirar.</summary>
    public async Task<IReadOnlyList<PendingOffer>> ListExpiredOffersAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken)
    {
        var types = KnownTaskValues.TypeNames;
        return await dbContext.Database
            .SqlQuery<PendingOffer>(
                $"""
                SELECT t.tenant_id AS "TenantId", t.id AS "TaskId", t.assigned_member_id AS "MemberId"
                FROM wms.tasks t
                WHERE t.offer_expires_at < {now} AND t.status = 'Assigned' AND t.type = ANY({types})
                ORDER BY t.offer_expires_at
                LIMIT {limit}
                """)
            .ToListAsync(cancellationToken);
    }

    /// <summary>Cuándo hay que volver a mirar: la oferta que vence primero o la marca de bodega que se suelta primero; cero si hay bodegas pedidas
    /// sin marca; <c>null</c> si no hay nada.</summary>
    public async Task<DateTimeOffset?> NextDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        // Revisión M-2: el mismo filtro de tipos que ListExpiredOffersAsync; sin él, una oferta vencida de un tipo que este pod no conoce
        // decía «vence ya» en cada pasada y el motor giraba sin pausa durante un despliegue.
        var types = KnownTaskValues.TypeNames;
        var due = await dbContext.Database
            .SqlQuery<DateTimeOffset?>(
                $"""
                SELECT LEAST(
                  (SELECT min(t.offer_expires_at) FROM wms.tasks t
                    WHERE t.offer_expires_at IS NOT NULL AND t.status = 'Assigned' AND t.type = ANY({types})),
                  (SELECT min(COALESCE(w.claimed_until, {now})) FROM wms.assignment_wakeups w)) AS "Value"
                """)
            .ToListAsync(cancellationToken);
        return due.Count == 0 ? null : due[0];
    }

    private void EnsureTransaction(string operation)
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException($"{operation} requires the transaction from BeginTransactionAsync.");
        }
    }

    internal sealed record FreeTaskRow(Guid TaskId, string Type, int Priority, bool Urgent, DateTimeOffset? ReleasedAt, DateTimeOffset? DueAt);

    internal sealed record ExclusionRow(Guid TaskId, Guid MemberId, DateTimeOffset? Since);
}
