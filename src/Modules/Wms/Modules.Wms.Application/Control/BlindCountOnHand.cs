using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>
/// El saldo que ve un conteo ciego de <c>key</c>: el de cada estado que <see cref="BlindCount.StatusesCountedWith"/> cuenta junto con el suyo, en la
/// misma ubicación, variante, lote y dueño. Lo leen el conteo al cerrarse (<see cref="CountVerificationHook"/>) y la frescura del ajuste
/// (<see cref="CountVarianceFreshness"/>): si una sumara estados distintos de la otra, todo ajuste del muelle saldría viejo. Si la ubicación es el
/// muelle de recepción lo decide <see cref="AtReceivingDockAsync"/>, con la misma regla que la recepción (<c>Warehouse.IsReceiving</c>).
/// </summary>
public static class BlindCountOnHand
{
    /// <summary>Si la ubicación es el muelle de recepción de su bodega (<c>receiving_dock_id</c> o rol <c>Receiving</c>). Lee la bodega sin
    /// bloquearla: el muelle sólo cambia al editar la bodega, no en una operación de inventario.</summary>
    public static async Task<bool> AtReceivingDockAsync(
        IWarehouseRepository warehouses, Guid tenantId, Guid warehouseId, Guid locationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(warehouses);
        return await warehouses.GetAsync(tenantId, new WarehouseId(warehouseId), cancellationToken) is { } warehouse
            && warehouse.IsReceiving(new LocationId(locationId));
    }

    /// <summary>Las claves que cuenta un conteo de <paramref name="key"/>, empezando por la suya.</summary>
    public static IReadOnlyList<StockKey> KeysOf(StockKey key, bool atReceivingDock) =>
        [.. BlindCount.StatusesCountedWith(key.Status, atReceivingDock).Select(status => key with { Status = status })];

    /// <summary>Si el sistema no tiene nada de ese dueño y variante en esa ubicación: en ningún lote, estado ni placa. Es cuando un conteo
    /// en cero de una variante por lote no necesita decir el lote.</summary>
    public static async Task<bool> HasNoneAsync(
        IStockReadQueries stock, Guid tenantId, Guid ownerId, Guid locationId, Guid variantId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stock);
        var balances = await stock.ListByLocationsAsync(tenantId, [locationId], cancellationToken);
        return !balances.Any(balance => balance.Key.OwnerId == ownerId && balance.Key.VariantId == variantId);
    }

    public static async Task<IReadOnlyDictionary<StockStatus, decimal>> ReadAsync(
        IStockReadQueries stock, Guid tenantId, StockKey key, bool atReceivingDock, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stock);
        var onHand = new Dictionary<StockStatus, decimal>();
        foreach (var counted in KeysOf(key, atReceivingDock))
        {
            onHand[counted.Status] = await stock.FindOnHandAsync(tenantId, counted, cancellationToken);
        }

        return onHand;
    }
}
