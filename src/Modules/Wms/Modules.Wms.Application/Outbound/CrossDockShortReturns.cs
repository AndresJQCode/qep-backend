using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>
/// Riesgo T8 #3 y R-a: lo que una línea corta de un <c>CrossDock</c> ya cerrado declaró que no estaba, y el <c>Count</c> del muelle sí encontró,
/// vuelve con un <c>Putaway</c> de devolución del pedido (<see cref="OutboundReturns"/>), como la cancelación (§5.6). El cierre de esa tarea ya soltó
/// su asignación y no lo devolvió (<see cref="CrossDockShorts"/>), así que sin esto quedaría <c>Available</c> en el muelle, donde ninguna asignación
/// lo toma (D-3) y ningún <c>Putaway</c> lo recoge. Una sola regla para los dos que lo ven: el conteo sin diferencia
/// (<see cref="CountVerificationHook"/>) y la contabilización del ajuste del conteo con diferencia (<see cref="PostAdjustmentHandler"/>).
/// <para>Por cada novedad <c>Available</c> sobre un <c>CrossDock</c> cerrado (<c>Done</c> o <c>Cancelled</c>): lo que faltaba menos lo que encontró,
/// sumado por pedido, sin pasar de lo <c>Available</c> del muelle que nadie tiene apartado. Abierto, la fila de la línea corta sigue apartada y el
/// <c>Putaway</c> quedaría trabado con <c>wms.stock.reserved</c>; lo devuelve su cierre (<see cref="CrossDockShorts.FoundByCountAsync"/>).</para>
/// <para>Numera con <c>task-seq</c>: quien llama no puede tener saldos bloqueados todavía (orden de bloqueos).</para>
/// </summary>
public sealed class CrossDockShortReturns(
    IStockReadQueries stock,
    IWarehouseTaskRepository tasks,
    IOutboundOrderRepository outboundOrders,
    OutboundReturns returns)
{
    /// <param name="dock">La clave <c>Available</c> del muelle que verificó el conteo.</param>
    /// <param name="incidents">Las novedades que ese conteo verificó sobre esa clave; las que no son de un <c>CrossDock</c> cerrado no cuentan.</param>
    /// <param name="pendingDelta">Lo que todavía va a cambiar en esa clave dentro de la misma transacción y no se ve en el saldo (el ajuste que se
    /// contabiliza después); cero si nada.</param>
    public async Task ReturnFoundAsync(
        Guid tenantId,
        StockKey dock,
        IEnumerable<Incident> incidents,
        decimal pendingDelta,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(incidents);
        var missingByOrder = new SortedDictionary<Guid, decimal>();
        foreach (var incident in incidents.Where(incident => (incident.StockStatus ?? StockStatus.Available) == StockStatus.Available))
        {
            var missing = (incident.ExpectedQty ?? 0m) - (incident.ActualQty ?? 0m);
            if (incident.SourceTaskId is not { } sourceId
                || missing <= 0m
                || await tasks.GetAsync(tenantId, sourceId, cancellationToken) is not
                {
                    Type: WarehouseTaskType.CrossDock,
                    SourceType: TaskSourceType.OutboundOrder,
                    SourceId: { } orderId,
                    Status: WarehouseTaskStatus.Done or WarehouseTaskStatus.Cancelled,
                })
            {
                continue;
            }

            missingByOrder[orderId] = missingByOrder.GetValueOrDefault(orderId) + missing;
        }

        if (missingByOrder.Count == 0)
        {
            return;
        }

        var available = await stock.FindUnreservedAsync(tenantId, dock with { Status = StockStatus.Available }, cancellationToken) + pendingDelta;
        foreach (var (orderId, missing) in missingByOrder)
        {
            var quantity = Math.Min(missing, available);
            if (quantity <= 0m || await outboundOrders.GetAsync(tenantId, orderId, cancellationToken) is not { } order)
            {
                continue;
            }

            await returns.CreateAsync(
                order, [new ReturnStock(dock.LocationId, dock.VariantId, dock.LotId, null, quantity)], now, cancellationToken);
            available -= quantity;
        }
    }
}
