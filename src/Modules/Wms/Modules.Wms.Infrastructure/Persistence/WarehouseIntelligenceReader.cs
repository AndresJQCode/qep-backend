using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// El historial que alimenta el diagnóstico y la simulación del perfil operativo (spec 2026-12-07 §7). Son tablas del propio esquema
/// <c>wms</c> (<c>outbound_orders</c>, <c>tasks</c>, <c>task_lines</c>, <c>variant_profiles</c>), pero las columnas se leen por nombre:
/// renombrarlas compila y rompe, y la prueba de integración <c>TheReaderReadsTheMigratedSchema</c> lo amarra. Sólo lee.
/// </summary>
internal sealed class WarehouseIntelligenceReader(WmsDbContext dbContext) : IWarehouseIntelligenceReader
{
    public async Task<DiagnosisHistory> ReadDiagnosisHistoryAsync(
        Guid tenantId, Guid warehouseId, DateTimeOffset from, DateTimeOffset until, CancellationToken ct) =>
        (await dbContext.Database.SqlQuery<DiagnosisHistory>($"""
            WITH o AS (
                SELECT id, carrier_name
                FROM wms.outbound_orders
                WHERE tenant_id = {tenantId} AND warehouse_id = {warehouseId}
                  AND status <> 'Cancelled' AND released_at >= {from} AND released_at < {until}),
            v AS (
                SELECT DISTINCT tl.variant_id
                FROM wms.tasks t
                JOIN o ON o.id = t.source_id
                JOIN wms.task_lines tl ON tl.task_id = t.id
                WHERE t.tenant_id = {tenantId} AND t.type = 'Pick' AND t.source_type = 'OutboundOrder'
                  AND t.status <> 'Cancelled' AND tl.line_status <> 'Cancelled' AND tl.variant_id IS NOT NULL)
            SELECT
                (SELECT count(*) FROM o)::int                                           AS "Orders",
                (SELECT count(*) FROM o WHERE coalesce(btrim(carrier_name), '') <> '')::int AS "OrdersWithCarrier",
                (SELECT count(*) FROM v)::int                                           AS "VariantsPicked",
                (SELECT count(*) FROM v
                 LEFT JOIN wms.variant_profiles vp ON vp.tenant_id = {tenantId} AND vp.variant_id = v.variant_id
                 WHERE vp.weight_kg IS NULL OR vp.volume_m3 IS NULL)::int               AS "VariantsWithoutMeasures"
            """).ToListAsync(ct)).Single();

    public async Task<DateOnly?> FindPeakDayAsync(
        Guid tenantId, Guid warehouseId, DateTimeOffset from, DateTimeOffset until, string timeZoneId, CancellationToken ct)
    {
        var days = await dbContext.Database.SqlQuery<DateOnly>($"""
            SELECT d.day AS "Value"
            FROM (
                SELECT (released_at AT TIME ZONE {timeZoneId})::date AS day
                FROM wms.outbound_orders
                WHERE tenant_id = {tenantId} AND warehouse_id = {warehouseId}
                  AND status <> 'Cancelled' AND released_at >= {from} AND released_at < {until}) d
            GROUP BY d.day
            ORDER BY count(*) DESC, d.day DESC
            LIMIT 1
            """).ToListAsync(ct);
        return days.Count == 0 ? null : days[0];
    }

    public async Task<int> CountOrdersAsync(
        Guid tenantId, Guid warehouseId, DateTimeOffset from, DateTimeOffset until, CancellationToken ct) =>
        (await dbContext.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM wms.outbound_orders
            WHERE tenant_id = {tenantId} AND warehouse_id = {warehouseId}
              AND status <> 'Cancelled' AND released_at >= {from} AND released_at < {until}
            """).ToListAsync(ct)).Single();

    public async Task<IReadOnlyList<DayOrderCount>> CountOrdersByDayAsync(
        Guid tenantId, Guid warehouseId, DateTimeOffset from, DateTimeOffset until, string timeZoneId, CancellationToken ct) =>
        await dbContext.Database.SqlQuery<DayOrderCount>($"""
            SELECT d.day AS "Day", count(*)::int AS "Orders"
            FROM (
                SELECT (released_at AT TIME ZONE {timeZoneId})::date AS day
                FROM wms.outbound_orders
                WHERE tenant_id = {tenantId} AND warehouse_id = {warehouseId}
                  AND status <> 'Cancelled' AND released_at >= {from} AND released_at < {until}) d
            GROUP BY d.day
            ORDER BY d.day
            """).ToListAsync(ct);

    public async Task<IReadOnlyList<SimulationOrderFact>> ListOrdersAsync(
        Guid tenantId, Guid warehouseId, DateTimeOffset from, DateTimeOffset until, CancellationToken ct) =>
        await dbContext.Database.SqlQuery<SimulationOrderFact>($"""
            SELECT o.id AS "Id", o.released_at AS "ReleasedAt",
                   EXISTS (
                       SELECT 1 FROM wms.tasks t
                       WHERE t.tenant_id = {tenantId} AND t.source_type = 'OutboundOrder' AND t.source_id = o.id
                         AND t.type = 'Pick' AND t.urgent) AS "Urgent"
            FROM wms.outbound_orders o
            WHERE o.tenant_id = {tenantId} AND o.warehouse_id = {warehouseId}
              AND o.status <> 'Cancelled' AND o.released_at >= {from} AND o.released_at < {until}
            ORDER BY o.released_at, o.id
            """).ToListAsync(ct);

    public async Task<IReadOnlyList<SimulationLineFact>> ListPickLinesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(orderIds);
        var orders = orderIds.ToArray();
        return await dbContext.Database.SqlQuery<SimulationLineFact>($"""
            SELECT tl.id AS "LineId", t.source_id AS "OrderId", tl.variant_id AS "VariantId", tl.from_location_id AS "LocationId",
                   tl.quantity_planned AS "Quantity", vp.weight_kg AS "WeightKg", vp.volume_m3 AS "VolumeM3",
                   coalesce(vp.is_fragile, false) AS "IsFragile"
            FROM wms.tasks t
            JOIN wms.task_lines tl ON tl.task_id = t.id
            LEFT JOIN wms.variant_profiles vp ON vp.tenant_id = t.tenant_id AND vp.variant_id = tl.variant_id
            WHERE t.tenant_id = {tenantId} AND t.type = 'Pick' AND t.source_type = 'OutboundOrder' AND t.source_id = ANY({orders})
              AND t.status <> 'Cancelled' AND tl.line_status <> 'Cancelled' AND tl.variant_id IS NOT NULL
              AND tl.from_location_id IS NOT NULL AND tl.quantity_planned > 0
            ORDER BY t.source_id, tl.id
            """).ToListAsync(ct);
    }
}
