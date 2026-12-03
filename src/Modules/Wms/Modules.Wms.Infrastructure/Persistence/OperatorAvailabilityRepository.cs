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
    // valor nuevo llega con su migración y su build. Sin composición de EF encima (ToList y no FirstOrDefault), como
    // WarehouseTaskRepository.LockAsync: el FOR UPDATE va tal cual.
    public async Task<OperatorAvailability?> LockForUpdateAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("LockForUpdateAsync requires the transaction from BeginTransactionAsync.");
        }

        var rows = await dbContext.Set<OperatorAvailability>()
            .FromSql($"SELECT * FROM wms.operator_availability WHERE tenant_id = {tenantId} AND member_id = {memberId} FOR UPDATE")
            .ToListAsync(cancellationToken);
        return rows.Count == 0 ? null : rows[0];
    }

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

    public async Task<IReadOnlyDictionary<Guid, OperatorPendingOffer>> ListPendingOffersAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken)
    {
        if (memberIds.Count == 0)
        {
            return new Dictionary<Guid, OperatorPendingOffer>();
        }

        var ids = memberIds.Distinct().Cast<Guid?>().ToArray();
        var types = KnownTaskValues.Types;
        var rows = await dbContext.Set<WarehouseTask>()
            .AsNoTracking()
            .Where(task => task.TenantId == tenantId && task.Status == WarehouseTaskStatus.Assigned && task.OfferExpiresAt != null
                && ids.Contains(task.AssignedMemberId) && types.Contains(task.Type))
            .Select(task => new { Member = task.AssignedMemberId!.Value, task.Id, task.Number, task.Type, ExpiresAt = task.OfferExpiresAt!.Value })
            .ToListAsync(cancellationToken);

        // El motor hace una oferta a la vez por persona; si una carrera dejara dos, se muestra la que vence primero.
        var found = new Dictionary<Guid, OperatorPendingOffer>();
        foreach (var row in rows.OrderBy(row => row.ExpiresAt))
        {
            found.TryAdd(row.Member, new OperatorPendingOffer(row.Id, row.Number, row.Type, row.ExpiresAt));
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

    // Spec 2026-11-30 §6.3 (R3). Cruza tenants (es el barrido del servidor) y lee el umbral de wms.settings por nombre de columna; sin fila
    // vale el default del owner. Sólo estados y motivos conocidos: una fila de un pod más nuevo lanzaría al materializarse y el barrido
    // deshace el lote en cada pasada (mismo criterio que KnownTaskValues). FOR UPDATE OF a: la fila de ajustes no se bloquea.
    public async Task<IReadOnlyList<OperatorAvailability>> LockSignalSweepAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("LockSignalSweepAsync requires the transaction from BeginTransactionAsync.");
        }

        var (onShift, reasons) = OnShiftAndReasons();
        int fallback = Domain.Inbound.WmsSettings.DefaultSignalLostMinutes;
        return await dbContext.Set<OperatorAvailability>()
            .FromSql(
                $"""
                SELECT a.* FROM wms.operator_availability a
                LEFT JOIN wms.settings s ON s.tenant_id = a.tenant_id
                WHERE a.signal_lost_at IS NULL
                  AND a.state = ANY({onShift})
                  AND (a.pause_reason IS NULL OR a.pause_reason = ANY({reasons}))
                  AND a.signal_seen_at < {now} - make_interval(mins => COALESCE(s.signal_lost_minutes::int, {fallback}))
                ORDER BY a.signal_seen_at, a.tenant_id, a.member_id
                LIMIT {limit}
                FOR UPDATE OF a SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);
    }

    public async Task<DateTimeOffset?> NextSignalDueAsync(CancellationToken cancellationToken)
    {
        var (onShift, reasons) = OnShiftAndReasons();
        int fallback = Domain.Inbound.WmsSettings.DefaultSignalLostMinutes;
        var due = await dbContext.Database
            .SqlQuery<DateTimeOffset?>(
                $"""
                SELECT min(a.signal_seen_at + make_interval(mins => COALESCE(s.signal_lost_minutes::int, {fallback}))) AS "Value"
                FROM wms.operator_availability a
                LEFT JOIN wms.settings s ON s.tenant_id = a.tenant_id
                WHERE a.signal_lost_at IS NULL
                  AND a.state = ANY({onShift})
                  AND (a.pause_reason IS NULL OR a.pause_reason = ANY({reasons}))
                """)
            .ToListAsync(cancellationToken);
        return due.Count == 0 ? null : due[0];
    }

    private static (string[] OnShift, string[] Reasons) OnShiftAndReasons() =>
    (
        [.. KnownAvailabilityValues.States.Where(state => state != OperatorAvailabilityState.OffShift).Select(state => state.ToString())],
        [.. KnownAvailabilityValues.Reasons.Select(reason => reason.ToString())]
    );

    private IQueryable<OperatorAvailability> Known(Guid tenantId)
    {
        var states = KnownAvailabilityValues.States;
        var reasons = KnownAvailabilityValues.Reasons;
        return dbContext.Set<OperatorAvailability>()
            .Where(row => row.TenantId == tenantId && states.Contains(row.State)
                && (row.PauseReason == null || reasons.Contains(row.PauseReason.Value)));
    }
}
