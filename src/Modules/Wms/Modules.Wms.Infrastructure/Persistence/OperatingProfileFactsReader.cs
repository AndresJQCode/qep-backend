using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// El historial que alimenta <c>facts</c> del perfil operativo (spec 2026-12-07 §7): pedidos de salida de la bodega liberados en la
/// ventana y no cancelados, sus líneas no canceladas y cuántos pedidos tienen un <c>Pick</c> urgente. Son tablas del propio esquema
/// <c>wms</c>, pero las columnas se leen por nombre: renombrarlas compila y rompe, y la prueba de integración
/// <c>TheReaderReadsTheMigratedSchema</c> lo amarra. No calcula nada: <c>OperatingProfileFactsCalculator</c> lo hace.
/// </summary>
internal sealed class OperatingProfileFactsReader(WmsDbContext dbContext) : IOperatingProfileFactsReader
{
    private sealed record Aggregates(int Orders, DateTimeOffset? FirstReleasedAt, int Lines, decimal Units, int UrgentOrders);

    public async Task<OperatingProfileFactsSample> ReadAsync(
        Guid tenantId, Guid warehouseId, DateTimeOffset from, DateTimeOffset until, CancellationToken ct)
    {
        var aggregates = (await dbContext.Database.SqlQuery<Aggregates>($"""
            WITH o AS (
                SELECT id, released_at
                FROM wms.outbound_orders
                WHERE tenant_id = {tenantId} AND warehouse_id = {warehouseId}
                  AND status <> 'Cancelled' AND released_at >= {from} AND released_at < {until}),
            l AS (
                SELECT ol.outbound_order_id, ol.variant_id, ol.quantity_requested
                FROM wms.outbound_order_lines ol JOIN o ON o.id = ol.outbound_order_id
                WHERE ol.line_status <> 'Cancelled')
            SELECT
                (SELECT count(*) FROM o)::int                               AS "Orders",
                (SELECT min(released_at) FROM o)                            AS "FirstReleasedAt",
                (SELECT count(*) FROM l)::int                               AS "Lines",
                (SELECT coalesce(sum(quantity_requested), 0) FROM l)        AS "Units",
                (SELECT count(*) FROM o WHERE EXISTS (
                     SELECT 1 FROM wms.tasks t
                     WHERE t.tenant_id = {tenantId} AND t.source_type = 'OutboundOrder' AND t.source_id = o.id
                       AND t.type = 'Pick' AND t.urgent))::int              AS "UrgentOrders"
            """).ToListAsync(ct)).Single();

        // Una cifra por variante con líneas (para la clasificación ABC), en cualquier orden.
        var linesPerVariant = await dbContext.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM wms.outbound_order_lines ol JOIN wms.outbound_orders o ON o.id = ol.outbound_order_id
            WHERE o.tenant_id = {tenantId} AND o.warehouse_id = {warehouseId} AND o.status <> 'Cancelled'
              AND o.released_at >= {from} AND o.released_at < {until} AND ol.line_status <> 'Cancelled'
            GROUP BY ol.variant_id
            """).ToListAsync(ct);

        return new OperatingProfileFactsSample(
            aggregates.Orders, aggregates.FirstReleasedAt, aggregates.Lines, aggregates.Units, aggregates.UrgentOrders, linesPerVariant);
    }
}
