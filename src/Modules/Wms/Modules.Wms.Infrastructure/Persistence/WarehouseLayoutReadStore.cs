using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// Las lecturas del plano (spec 2026-12-06 §4), sin rastreo y acotadas a tenant y bodega. Cada método es <b>una</b> consulta sin importar
/// cuántas ubicaciones haya: el árbol, el nivel y el estado los calcula <see cref="LayoutBinProjector"/> en memoria.
/// </summary>
internal sealed class WarehouseLayoutReadStore(WmsDbContext dbContext) : IWarehouseLayoutReadStore
{
    private sealed record StockRow(Guid LocationId, decimal OnHand, decimal Reserved, int HandlingUnitCount, Guid[] VariantIds);

    private sealed record BalanceRow(
        Guid VariantId, Guid? LotId, string? LotCode, string Status, decimal OnHand, decimal Reserved, Guid? HandlingUnitId);

    private sealed record UnitRow(Guid Id, string Code, string Status);

    public async Task<LayoutDto> GetLayoutAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken)
    {
        var layout = await dbContext.WarehouseLayouts
            .AsNoTracking()
            .Include(value => value.Elements)
            .SingleOrDefaultAsync(value => value.TenantId == tenantId && value.WarehouseId == warehouseId, cancellationToken);

        if (layout is null)
        {
            return new LayoutDto(0, null, []);
        }

        // Por nombre y luego por id: el orden es estable entre lecturas, que es lo que el visor compara al repintar.
        var elements = layout.Elements
            .OrderBy(element => element.Name, StringComparer.Ordinal)
            .ThenBy(element => element.Id)
            .Select(element => new LayoutElementDto(
                element.Id,
                element.Kind.ToString(),
                element.LocationId,
                element.Name,
                element.XM,
                element.ZM,
                element.WidthM,
                element.DepthM,
                element.HeightM,
                element.RotationDeg,
                element.Levels,
                element.Positions))
            .ToList();

        return new LayoutDto(layout.Version, new LayoutBuildingDto(layout.WidthM, layout.LengthM, layout.HeightM), elements);
    }

    public async Task<IReadOnlyList<LayoutLocationFact>> ListLocationsAsync(
        Guid tenantId, Guid warehouseId, CancellationToken cancellationToken)
    {
        var id = new WarehouseId(warehouseId);
        var rows = await dbContext.Locations
            .AsNoTracking()
            .Where(location => location.TenantId == tenantId && location.WarehouseId == id)
            .Select(location => new
            {
                location.Id,
                location.ParentId,
                location.Code,
                location.Path,
                location.Kind,
                location.Role,
                location.Status,
                location.IsVirtual,
                location.AllowsStorage,
                location.Capacity.MaxUnits,
                location.Capacity.MaxWeightKg,
                location.Capacity.MaxVolumeM3,
            })
            .ToListAsync(cancellationToken);

        return
        [
            .. rows.Select(row => new LayoutLocationFact(
                row.Id.Value,
                row.ParentId?.Value,
                row.Code,
                row.Path,
                row.Kind,
                row.Role,
                row.Status,
                row.IsVirtual,
                row.AllowsStorage,
                row.MaxUnits,
                row.MaxWeightKg,
                row.MaxVolumeM3)),
        ];
    }

    public async Task<IReadOnlyList<LayoutStockFact>> ListStockByLocationAsync(
        Guid tenantId, Guid warehouseId, CancellationToken cancellationToken)
    {
        var rows = await dbContext.Database.SqlQuery<StockRow>(
            $"""
            SELECT location_id AS "LocationId",
                   sum(on_hand) AS "OnHand",
                   sum(reserved) AS "Reserved",
                   count(DISTINCT handling_unit_id)::int AS "HandlingUnitCount",
                   array_agg(DISTINCT variant_id) AS "VariantIds"
            FROM wms.stock_balances
            WHERE tenant_id = {tenantId} AND warehouse_id = {warehouseId} AND on_hand <> 0
            GROUP BY location_id
            """).ToListAsync(cancellationToken);

        return [.. rows.Select(row => new LayoutStockFact(row.LocationId, row.OnHand, row.Reserved, row.HandlingUnitCount, row.VariantIds))];
    }

    public async Task<IReadOnlyList<LayoutBalanceFact>> ListBalancesAsync(
        Guid tenantId, Guid locationId, CancellationToken cancellationToken)
    {
        var rows = await dbContext.Database.SqlQuery<BalanceRow>(
            $"""
            SELECT b.variant_id AS "VariantId", b.lot_id AS "LotId", lot.code AS "LotCode", b.status AS "Status",
                   b.on_hand AS "OnHand", b.reserved AS "Reserved", b.handling_unit_id AS "HandlingUnitId"
            FROM wms.stock_balances b
            LEFT JOIN wms.lots lot ON lot.id = b.lot_id
            WHERE b.tenant_id = {tenantId} AND b.location_id = {locationId} AND b.on_hand <> 0
            ORDER BY b.variant_id, lot.code NULLS FIRST, b.status, b.id
            """).ToListAsync(cancellationToken);

        return
        [
            .. rows.Select(row => new LayoutBalanceFact(
                row.VariantId, row.LotId, row.LotCode, row.Status, row.OnHand, row.Reserved, row.HandlingUnitId)),
        ];
    }

    public async Task<IReadOnlyList<LayoutHandlingUnitFact>> ListHandlingUnitsAsync(
        Guid tenantId, Guid locationId, CancellationToken cancellationToken)
    {
        var rows = await dbContext.Database.SqlQuery<UnitRow>(
            $"""
            SELECT id AS "Id", code AS "Code", status AS "Status"
            FROM wms.handling_units
            WHERE tenant_id = {tenantId} AND current_location_id = {locationId} AND status <> 'Closed'
            ORDER BY code
            """).ToListAsync(cancellationToken);

        return [.. rows.Select(row => new LayoutHandlingUnitFact(row.Id, row.Code, row.Status))];
    }
}
