using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;
using Modules.Wms.Domain.Shifts;

namespace Modules.Wms.Infrastructure.Persistence;

internal sealed class OperatorShiftRepository(WmsDbContext dbContext) : IOperatorShiftRepository
{
    public Task<OperatorShift?> FindLatestAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
        Known(tenantId)
            .AsNoTracking()
            .Where(shift => shift.MemberId == memberId)
            .OrderByDescending(shift => shift.StartedAt)
            .ThenByDescending(shift => shift.Id)
            .FirstOrDefaultAsync(cancellationToken);

    // Sin el filtro de valores conocidos, a propósito (como OperatorAvailabilityRepository.LockForUpdateAsync): un turno con un valor que
    // este build no conoce lanza al materializarse y la petición responde 500, en vez de saltarlo y abrir otro (que chocaría con
    // IX_operator_shifts_open). Un valor nuevo llega con su migración y su build. Sin composición de EF encima: el FOR UPDATE va tal cual.
    public async Task<OperatorShift?> LockOpenAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("LockOpenAsync requires the transaction from BeginTransactionAsync.");
        }

        var rows = await dbContext.Set<OperatorShift>()
            .FromSql($"SELECT * FROM wms.operator_shifts WHERE tenant_id = {tenantId} AND member_id = {memberId} AND ended_at IS NULL FOR UPDATE")
            .ToListAsync(cancellationToken);
        return rows.Count == 0 ? null : rows[0];
    }

    public void Add(OperatorShift shift) => dbContext.Set<OperatorShift>().Add(shift);

    public void AddExtension(OperatorShiftExtension extension) => dbContext.Set<OperatorShiftExtension>().Add(extension);

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<OperatorShiftExtension>>> ListExtensionsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> shiftIds, CancellationToken cancellationToken)
    {
        if (shiftIds.Count == 0)
        {
            return new Dictionary<Guid, IReadOnlyList<OperatorShiftExtension>>();
        }

        var ids = shiftIds.Distinct().ToArray();
        var rows = await dbContext.Set<OperatorShiftExtension>()
            .AsNoTracking()
            .Where(extension => extension.TenantId == tenantId && ids.Contains(extension.OperatorShiftId))
            .OrderBy(extension => extension.OccurredAt)
            .ThenBy(extension => extension.Id)
            .ToListAsync(cancellationToken);
        return rows
            .GroupBy(extension => extension.OperatorShiftId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<OperatorShiftExtension>)[.. group]);
    }

    public async Task<IReadOnlyList<OperatorShift>> ListOfDayAsync(
        Guid tenantId, Guid warehouseId, DateOnly day, CancellationToken cancellationToken) =>
        await Known(tenantId)
            .AsNoTracking()
            .Where(shift => shift.WarehouseId == warehouseId && shift.BusinessDay == day)
            .OrderBy(shift => shift.StartedAt)
            .ThenBy(shift => shift.Id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, OperatorShift>> ListOpenAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken)
    {
        if (memberIds.Count == 0)
        {
            return new Dictionary<Guid, OperatorShift>();
        }

        var ids = memberIds.Distinct().ToArray();
        var rows = await Known(tenantId)
            .AsNoTracking()
            .Where(shift => ids.Contains(shift.MemberId) && shift.EndedAt == null)
            .ToListAsync(cancellationToken);

        // El índice único parcial garantiza uno por miembro; si una carrera dejara dos, gana el más reciente y no lanza.
        var found = new Dictionary<Guid, OperatorShift>();
        foreach (var row in rows.OrderByDescending(row => row.StartedAt))
        {
            found.TryAdd(row.MemberId, row);
        }

        return found;
    }

    // Spec 2026-12-01 §5.3 paso 1. Cruza tenants (es el cierre del servidor) y lee la tolerancia de wms.settings por nombre de columna; sin
    // fila vale el default del owner. ends_at <= now es condición necesaria (la tolerancia nunca es negativa) y deja usar IX_operator_shifts_due.
    // Sólo valores conocidos: una fila de un pod más nuevo se salta.
    public async Task<IReadOnlyList<DueOperatorShift>> ListDueAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken)
    {
        var kinds = KnownKinds();
        int fallback = Domain.Inbound.WmsSettings.DefaultShiftGraceMinutes;
        return await dbContext.Database
            .SqlQuery<DueOperatorShift>(
                $"""
                SELECT due."TenantId", due."MemberId", due."ShiftId", due."ClosesAt"
                FROM (
                    SELECT o.tenant_id AS "TenantId", o.member_id AS "MemberId", o.id AS "ShiftId",
                           CASE WHEN o.end_kind = 'Schedule'
                                THEN o.ends_at + make_interval(mins => COALESCE(s.shift_grace_minutes::int, {fallback}))
                                ELSE o.ends_at END AS "ClosesAt"
                    FROM wms.operator_shifts o
                    LEFT JOIN wms.settings s ON s.tenant_id = o.tenant_id
                    WHERE o.ended_at IS NULL
                      AND o.ends_at <= {now}
                      AND o.end_kind = ANY({kinds})
                ) due
                WHERE due."ClosesAt" <= {now}
                ORDER BY due."ClosesAt", due."ShiftId"
                LIMIT {limit}
                """)
            .ToListAsync(cancellationToken);
    }

    public async Task<DateTimeOffset?> NextDueAsync(CancellationToken cancellationToken)
    {
        var kinds = KnownKinds();
        int fallback = Domain.Inbound.WmsSettings.DefaultShiftGraceMinutes;
        var due = await dbContext.Database
            .SqlQuery<DateTimeOffset?>(
                $"""
                SELECT min(CASE WHEN o.end_kind = 'Schedule'
                                THEN o.ends_at + make_interval(mins => COALESCE(s.shift_grace_minutes::int, {fallback}))
                                ELSE o.ends_at END) AS "Value"
                FROM wms.operator_shifts o
                LEFT JOIN wms.settings s ON s.tenant_id = o.tenant_id
                WHERE o.ended_at IS NULL
                  AND o.end_kind = ANY({kinds})
                """)
            .ToListAsync(cancellationToken);
        return due.Count == 0 ? null : due[0];
    }

    private static string[] KnownKinds() => [.. KnownShiftValues.EndKinds.Select(kind => kind.ToString())];

    private IQueryable<OperatorShift> Known(Guid tenantId)
    {
        var kinds = KnownShiftValues.EndKinds;
        var reasons = KnownShiftValues.EndReasons;
        return dbContext.Set<OperatorShift>()
            .Where(shift => shift.TenantId == tenantId && kinds.Contains(shift.EndKind)
                && (shift.EndReason == null || reasons.Contains(shift.EndReason.Value)));
    }
}
