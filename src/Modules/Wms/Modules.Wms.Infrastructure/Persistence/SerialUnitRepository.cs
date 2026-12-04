using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Infrastructure.Persistence;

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
