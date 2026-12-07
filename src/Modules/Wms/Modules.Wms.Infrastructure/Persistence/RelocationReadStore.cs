using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// Las lecturas de la reubicación (spec 2026-12-07 §7.2): una consulta por conjunto, todas por tenant (y bodega) y ninguna escribe.
/// Son tablas del propio esquema <c>wms</c>, pero las columnas se leen por nombre: renombrar una compila y rompe, y la prueba de
/// integración <c>TheReadStoreReadsTheMigratedSchema</c> lo amarra.
/// </summary>
internal sealed class RelocationReadStore(WmsDbContext dbContext) : IRelocationReadStore
{
    private sealed record BalanceRow(
        Guid LocationId, Guid OwnerId, Guid VariantId, Guid? LotId, string Status, Guid? HandlingUnitId, decimal OnHand, decimal Reserved);

    private sealed record PickRow(Guid VariantId, Guid LocationId, int Lines, DateTimeOffset FirstAt);

    private sealed record OpenLineRow(Guid FromLocationId, Guid? ToLocationId, Guid? VariantId, Guid? HandlingUnitId);

    private sealed record LocationRow(Guid Id, bool AllowsPicking, string[] StorageClasses);

    private sealed record VariantRow(Guid VariantId, string? StorageClass, decimal? WeightKg, decimal? VolumeM3);

    public async Task<IReadOnlyList<RelocationBalanceFact>> ListBalancesAsync(
        Guid tenantId, Guid warehouseId, CancellationToken cancellationToken)
    {
        var rows = await dbContext.Database.SqlQuery<BalanceRow>(
            $"""
            SELECT location_id AS "LocationId", owner_id AS "OwnerId", variant_id AS "VariantId", lot_id AS "LotId",
                   status AS "Status", handling_unit_id AS "HandlingUnitId", on_hand AS "OnHand", reserved AS "Reserved"
            FROM wms.stock_balances
            WHERE tenant_id = {tenantId} AND warehouse_id = {warehouseId} AND on_hand <> 0
            """).ToListAsync(cancellationToken);

        return
        [
            .. rows.Select(row => new RelocationBalanceFact(
                row.LocationId, row.OwnerId, row.VariantId, row.LotId, row.Status, row.HandlingUnitId, row.OnHand, row.Reserved)),
        ];
    }

    public async Task<IReadOnlyList<RelocationPickFact>> ListPickLinesAsync(
        Guid tenantId, Guid warehouseId, DateTimeOffset windowFrom, DateTimeOffset windowTo, CancellationToken cancellationToken)
    {
        // El libro no guarda la bodega: se saca de la ubicación de origen. HANDLING se salta (la entrega a la estación también es
        // un Pick) y la ventana en occurred_at poda las particiones.
        var rows = await dbContext.Database.SqlQuery<PickRow>(
            $"""
            SELECT m.variant_id AS "VariantId", m.from_location_id AS "LocationId",
                   count(DISTINCT coalesce(m.document_line_id, m.id))::int AS "Lines", min(m.occurred_at) AS "FirstAt"
            FROM wms.stock_movements m
            JOIN wms.locations l ON l.id = m.from_location_id
            WHERE m.tenant_id = {tenantId} AND m.reason = 'Pick' AND m.reverses_movement_id IS NULL
              AND m.occurred_at >= {windowFrom} AND m.occurred_at < {windowTo}
              AND l.warehouse_id = {warehouseId} AND l.role <> 'Handling'
            GROUP BY m.variant_id, m.from_location_id
            """).ToListAsync(cancellationToken);

        return [.. rows.Select(row => new RelocationPickFact(row.VariantId, row.LocationId, row.Lines, row.FirstAt))];
    }

    public async Task<IReadOnlyList<RelocationOpenTaskLineFact>> ListOpenTaskLinesAsync(
        Guid tenantId, Guid warehouseId, CancellationToken cancellationToken)
    {
        var rows = await dbContext.Database.SqlQuery<OpenLineRow>(
            $"""
            SELECT tl.from_location_id AS "FromLocationId", tl.to_location_id AS "ToLocationId", tl.variant_id AS "VariantId",
                   tl.handling_unit_id AS "HandlingUnitId"
            FROM wms.task_lines tl
            JOIN wms.tasks t ON t.id = tl.task_id
            WHERE t.tenant_id = {tenantId} AND t.warehouse_id = {warehouseId}
              AND t.status NOT IN ('Done','Cancelled') AND tl.line_status = 'Open'
            """).ToListAsync(cancellationToken);

        return
        [
            .. rows.Select(row => new RelocationOpenTaskLineFact(
                row.FromLocationId, row.ToLocationId, row.VariantId, row.HandlingUnitId)),
        ];
    }

    public async Task<IReadOnlyList<RelocationLocationFact>> ListLocationTraitsAsync(
        Guid tenantId, Guid warehouseId, CancellationToken cancellationToken)
    {
        var rows = await dbContext.Database.SqlQuery<LocationRow>(
            $"""
            SELECT id AS "Id", allows_picking AS "AllowsPicking", storage_classes AS "StorageClasses"
            FROM wms.locations
            WHERE tenant_id = {tenantId} AND warehouse_id = {warehouseId}
            """).ToListAsync(cancellationToken);

        return [.. rows.Select(row => new RelocationLocationFact(row.Id, row.AllowsPicking, row.StorageClasses))];
    }

    public async Task<IReadOnlyList<Guid>> ListHandlingUnitLocationsAsync(
        Guid tenantId, Guid warehouseId, CancellationToken cancellationToken) =>
        await dbContext.Database.SqlQuery<Guid>(
            $"""
            SELECT DISTINCT current_location_id AS "Value"
            FROM wms.handling_units
            WHERE tenant_id = {tenantId} AND warehouse_id = {warehouseId} AND status <> 'Closed'
              AND current_location_id IS NOT NULL
            """).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<RelocationVariantFact>> ListVariantTraitsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        if (variantIds.Count == 0)
        {
            return [];
        }

        var ids = variantIds.ToArray();
        var rows = await dbContext.Database.SqlQuery<VariantRow>(
            $"""
            SELECT variant_id AS "VariantId", storage_class AS "StorageClass", weight_kg AS "WeightKg", volume_m3 AS "VolumeM3"
            FROM wms.variant_profiles
            WHERE tenant_id = {tenantId} AND variant_id = ANY({ids})
            """).ToListAsync(cancellationToken);

        return [.. rows.Select(row => new RelocationVariantFact(row.VariantId, row.StorageClass, row.WeightKg, row.VolumeM3))];
    }
}
