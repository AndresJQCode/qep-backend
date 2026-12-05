using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>Una fila de <c>GET /serials</c> tal como la devuelve el SQL: el rol y el estado llegan como texto.</summary>
internal sealed class SerialSearchSqlRow
{
    public Guid Id { get; set; }

    public string Serial { get; set; } = string.Empty;

    public Guid VariantId { get; set; }

    public Guid OwnerId { get; set; }

    public Guid LocationId { get; set; }

    public string LocationCode { get; set; } = string.Empty;

    public string LocationRole { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public Guid? HandlingUnitId { get; set; }

    public string? HandlingUnitCode { get; set; }
}

internal sealed class SerialUnitRepository(WmsDbContext dbContext) : ISerialUnitRepository
{
    private static readonly LocationRole[] ReentryRoles = [LocationRole.Supplier, LocationRole.Customer, LocationRole.Adjustment];

    public void Add(SerialUnit unit) => dbContext.Set<SerialUnit>().Add(unit);

    public async Task<IReadOnlyList<SerialUnit>> FindAsync(
        Guid tenantId, Guid variantId, IReadOnlyCollection<string> serials, CancellationToken ct)
    {
        var wanted = serials.Select(serial => serial.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        if (wanted.Length == 0)
        {
            return [];
        }

        var found = await dbContext.Set<SerialUnit>()
            .Where(unit => unit.TenantId == tenantId && unit.VariantId == variantId && wanted.Contains(unit.Serial))
            .ToListAsync(ct);

        // Una serie registrada en esta misma transacción (dos líneas del mismo documento) todavía no está en la base.
        var local = dbContext.Set<SerialUnit>().Local
            .Where(unit => unit.TenantId == tenantId && unit.VariantId == variantId && wanted.Contains(unit.Serial, StringComparer.Ordinal))
            .Where(unit => found.All(other => other.Id != unit.Id));
        return [.. found, .. local];
    }

    public async Task<IReadOnlyList<SerialInHand>> ListInHandAsync(Guid tenantId, Guid taskId, CancellationToken ct)
    {
        // Por IX_stock_movements_tenant_document: los movimientos de serie de la tarea, el último por serie (orden del servidor). El ledger los
        // agrega rastreados y se insertan al guardar: los de esta transacción (la toma que se está respondiendo) salen de Local.
        var saved = await dbContext.Set<StockMovement>()
            .AsNoTracking()
            .Where(movement => movement.TenantId == tenantId
                && movement.DocumentType == "Task"
                && movement.DocumentId == taskId
                && movement.SerialUnitId != null)
            .Select(movement => new { SerialUnitId = movement.SerialUnitId!.Value, movement.ToLocationId, movement.DocumentLineId, movement.RecordedAt, movement.Id })
            .ToListAsync(ct);
        var pending = dbContext.ChangeTracker.Entries<StockMovement>()
            .Where(entry => entry.State == EntityState.Added)
            .Select(entry => entry.Entity)
            .Where(movement => movement.TenantId == tenantId
                && movement.DocumentType == "Task"
                && movement.DocumentId == taskId
                && movement.SerialUnitId != null)
            .Select(movement => new { SerialUnitId = movement.SerialUnitId!.Value, movement.ToLocationId, movement.DocumentLineId, RecordedAt = DateTimeOffset.MaxValue, movement.Id });
        var movements = saved.Concat(pending).ToList();
        if (movements.Count == 0)
        {
            return [];
        }

        var last = movements
            .GroupBy(movement => movement.SerialUnitId)
            .Select(group => group.OrderByDescending(movement => movement.RecordedAt).ThenByDescending(movement => movement.Id).First())
            .ToList();
        var destinations = last.Select(movement => new LocationId(movement.ToLocationId)).Distinct().ToArray();
        var handling = (await dbContext.Set<Location>()
                .Where(location => location.TenantId == tenantId && destinations.Contains(location.Id) && location.Role == LocationRole.Handling)
                .Select(location => location.Id)
                .ToListAsync(ct))
            .Select(id => id.Value)
            .ToHashSet();
        var inHandling = last.Where(movement => handling.Contains(movement.ToLocationId)).ToList();
        if (inHandling.Count == 0)
        {
            return [];
        }

        // Rastreadas: si esta transacción ya las movió (la entrega), se ve su ubicación de ahora.
        var ids = inHandling.Select(movement => movement.SerialUnitId).ToArray();
        var units = (await dbContext.Set<SerialUnit>()
                .Where(unit => unit.TenantId == tenantId && ids.Contains(unit.Id))
                .ToListAsync(ct))
            .ToDictionary(unit => unit.Id);
        return
        [
            .. inHandling
                .Where(movement => units.TryGetValue(movement.SerialUnitId, out var unit) && unit.CurrentLocationId == movement.ToLocationId)
                .Select(movement =>
                {
                    var unit = units[movement.SerialUnitId];
                    return new SerialInHand(unit.Id, unit.Serial, unit.VariantId, movement.DocumentLineId);
                })
                .OrderBy(serial => serial.Serial, StringComparer.Ordinal),
        ];
    }

    public async Task<IReadOnlyList<SerialUnit>> ListInHandlingUnitsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> handlingUnitIds, CancellationToken ct)
    {
        var ids = handlingUnitIds.Distinct().Select(id => (Guid?)id).ToArray();
        if (ids.Length == 0)
        {
            return [];
        }

        var saved = await dbContext.Set<SerialUnit>()
            .Where(unit => unit.TenantId == tenantId && ids.Contains(unit.HandlingUnitId))
            .ToListAsync(ct);

        // Las rastreadas valen con su estado en memoria: una que esta transacción metió o sacó de la placa todavía no está guardada.
        var tracked = dbContext.ChangeTracker.Entries<SerialUnit>().Select(entry => entry.Entity).Where(unit => unit.TenantId == tenantId);
        return [.. saved.Concat(tracked).DistinctBy(unit => unit.Id).Where(unit => ids.Contains(unit.HandlingUnitId))];
    }

    public async Task<IReadOnlyList<ShippedSerial>> ListShippedAsync(Guid tenantId, Guid outboundOrderId, CancellationToken ct)
    {
        // Por IX_stock_movements_tenant_document; el despacho que se está respondiendo todavía no guardó sus movimientos (Local).
        var saved = await dbContext.Set<StockMovement>()
            .AsNoTracking()
            .Where(movement => movement.TenantId == tenantId
                && movement.DocumentType == InventoryDocumentTypes.OutboundOrder
                && movement.DocumentId == outboundOrderId
                && movement.Reason == MovementReason.Ship
                && movement.SerialUnitId != null)
            .Select(movement => new { SerialUnitId = movement.SerialUnitId!.Value, movement.DocumentLineId })
            .ToListAsync(ct);
        var pending = dbContext.ChangeTracker.Entries<StockMovement>()
            .Where(entry => entry.State == EntityState.Added)
            .Select(entry => entry.Entity)
            .Where(movement => movement.TenantId == tenantId
                && movement.DocumentType == InventoryDocumentTypes.OutboundOrder
                && movement.DocumentId == outboundOrderId
                && movement.Reason == MovementReason.Ship
                && movement.SerialUnitId != null)
            .Select(movement => new { SerialUnitId = movement.SerialUnitId!.Value, movement.DocumentLineId });
        var shipped = saved.Concat(pending).Distinct().ToList();
        if (shipped.Count == 0)
        {
            return [];
        }

        var ids = shipped.Select(movement => movement.SerialUnitId).Distinct().ToArray();
        var texts = await dbContext.Set<SerialUnit>()
            .Where(unit => unit.TenantId == tenantId && ids.Contains(unit.Id))
            .ToDictionaryAsync(unit => unit.Id, unit => unit.Serial, ct);
        return
        [
            .. shipped
                .Where(movement => texts.ContainsKey(movement.SerialUnitId))
                .Select(movement => new ShippedSerial(texts[movement.SerialUnitId], movement.DocumentLineId))
                .OrderBy(serial => serial.Serial, StringComparer.Ordinal),
        ];
    }

    public async Task<SerialSearchPage> SearchAsync(SerialSearch search, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(search);
        var tenantId = search.TenantId;
        var warehouseId = search.WarehouseId;
        var variantId = search.VariantId;
        var locationId = search.LocationId;
        var handlingUnitId = search.HandlingUnitId;
        var serial = search.Serial;

        // Sólo tablas del módulo, por IX_serial_units_variant_serial (serie y variante) e IX_serial_units_key (ubicación y placa). La bodega
        // es la de la ubicación actual: una serie despachada está en el CUSTOMER de la bodega que la despachó.
        var total = await dbContext.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM wms.serial_units su
            JOIN wms.locations l ON l.id = su.current_location_id
            WHERE su.tenant_id = {tenantId}
              AND ({warehouseId}::uuid IS NULL OR l.warehouse_id = {warehouseId}::uuid)
              AND ({variantId}::uuid IS NULL OR su.variant_id = {variantId}::uuid)
              AND ({locationId}::uuid IS NULL OR su.current_location_id = {locationId}::uuid)
              AND ({handlingUnitId}::uuid IS NULL OR su.handling_unit_id = {handlingUnitId}::uuid)
              AND ({serial}::text IS NULL OR su.serial = {serial}::text)
            """).SingleAsync(ct);
        if (total == 0)
        {
            return new SerialSearchPage([], 0);
        }

        var rows = await dbContext.Database.SqlQuery<SerialSearchSqlRow>($"""
            SELECT su.id AS "Id", su.serial AS "Serial", su.variant_id AS "VariantId", su.owner_id AS "OwnerId",
                   su.current_location_id AS "LocationId", l.code AS "LocationCode", l.role AS "LocationRole", su.status AS "Status",
                   su.handling_unit_id AS "HandlingUnitId", hu.code AS "HandlingUnitCode"
            FROM wms.serial_units su
            JOIN wms.locations l ON l.id = su.current_location_id
            LEFT JOIN wms.handling_units hu ON hu.id = su.handling_unit_id
            WHERE su.tenant_id = {tenantId}
              AND ({warehouseId}::uuid IS NULL OR l.warehouse_id = {warehouseId}::uuid)
              AND ({variantId}::uuid IS NULL OR su.variant_id = {variantId}::uuid)
              AND ({locationId}::uuid IS NULL OR su.current_location_id = {locationId}::uuid)
              AND ({handlingUnitId}::uuid IS NULL OR su.handling_unit_id = {handlingUnitId}::uuid)
              AND ({serial}::text IS NULL OR su.serial = {serial}::text)
            ORDER BY su.serial, su.id
            OFFSET {search.Offset} LIMIT {search.Limit}
            """).ToListAsync(ct);

        return new SerialSearchPage(
            [
                .. rows.Select(row => new SerialSearchRow(
                    row.Id,
                    row.Serial,
                    row.VariantId,
                    row.OwnerId,
                    row.LocationId,
                    row.LocationCode,
                    row.LocationRole,
                    row.Status,
                    row.HandlingUnitId,
                    row.HandlingUnitCode)),
            ],
            total);
    }

    public async Task<IReadOnlySet<Guid>> ReentryLocationsAsync(Guid tenantId, IReadOnlyCollection<Guid> locationIds, CancellationToken ct)
    {
        if (locationIds.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var ids = locationIds.Select(id => new LocationId(id)).ToArray();
        var found = await dbContext.Set<Location>()
            .Where(location => location.TenantId == tenantId && ids.Contains(location.Id) && ReentryRoles.Contains(location.Role))
            .Select(location => location.Id)
            .ToListAsync(ct);
        return found.Select(id => id.Value).ToHashSet();
    }
}
