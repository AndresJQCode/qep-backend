using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Un saldo que vuelve a almacenamiento: dónde está, de qué variante y lote, en qué placa (<c>null</c>: suelto) y cuánto.</summary>
public sealed record ReturnStock(Guid LocationId, Guid VariantId, Guid? LotId, Guid? HandlingUnitId, decimal Quantity);

/// <summary>
/// Spec T7 §5.11 (D-22): la devolución a almacenamiento de lo que un pedido de salida tiene en empaque o en el carril. <b>Un <c>Putaway</c> por
/// saldo</b>, del sistema y con el pedido como origen, desde la estación o el carril y, si estaba en una placa, con la placa de origen; confirmarlo
/// mueve <c>(origen, placa) → (bin, suelto)</c> y la placa que queda vacía se cierra en el ledger. El destino lo sugiere
/// <see cref="PutawaySuggester"/> al reclamar (T4). Las placas abiertas se sellan (<c>Active</c>): una <c>Building</c> nadie la va a cerrar ya, y el
/// ledger sólo cierra una <c>Active</c> que deja vacía. Orden de bloqueos (§7): quien llama ya tiene el documento y las tareas; acá
/// <c>task-seq</c> (<see cref="CreateAsync"/>) y luego las placas por id (<see cref="SealAsync"/>), siempre antes de los saldos.
/// </summary>
public sealed class OutboundReturns(
    IHandlingUnitRepository units,
    IWarehouseRepository warehouses,
    IWarehouseTaskRepository tasks,
    IWmsUnitOfWork unitOfWork,
    WmsNumberingDay numberingDay)
{
    /// <summary>Las placas vivas (no <c>Closed</c>) del pedido de salida.</summary>
    public async Task<IReadOnlyList<HandlingUnit>> BoxesOfAsync(OutboundOrder order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        return
        [
            .. (await units.ListBySourceAsync(order.TenantId, HandlingUnitSources.OutboundOrder, order.Id, cancellationToken))
                .Where(unit => unit.Status != HandlingUnitStatus.Closed),
        ];
    }

    /// <summary>Lo que hay dentro de esas placas, un saldo por placa, variante y lote.</summary>
    public async Task<IReadOnlyList<ReturnStock>> InBoxesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> boxIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(boxIds);
        return boxIds.Count == 0
            ? []
            : [
                .. (await units.ListContentsAsync(tenantId, boxIds, cancellationToken))
                    .Where(content => content.Quantity > 0m)
                    .Select(content => new ReturnStock(content.LocationId, content.VariantId, content.LotId, content.HandlingUnitId, content.Quantity)),
            ];
    }

    /// <summary>Lo del pedido en estaciones <c>Packing</c>, carriles <c>Shipping</c> y el muelle (T8 §5.6: lo cruzado que no salió de ahí): el contenido
    /// de sus placas vivas y sus filas sueltas (<paramref name="located"/>, leídas antes de soltarlas), una por ubicación, variante y lote.</summary>
    public async Task<IReadOnlyList<ReturnStock>> OfOrderAsync(
        OutboundOrder order, IReadOnlyList<Reservation> located, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(located);
        var warehouse = await warehouses.GetAsync(order.TenantId, new WarehouseId(order.WarehouseId), cancellationToken)
            ?? throw new InvalidOperationException($"The warehouse {order.WarehouseId} of outbound order {order.Id} does not exist.");
        var loose = located
            .Where(row => row.HandlingUnitId is null
                && (warehouse.IsReceiving(new LocationId(row.LocationId!.Value))
                    || warehouse.FindLocation(new LocationId(row.LocationId!.Value)) is { IsVirtual: false, Role: LocationRole.Packing or LocationRole.Shipping }))
            .GroupBy(row => (Location: row.LocationId!.Value, row.VariantId, Lot: row.LotId?.Value))
            .Select(group => new ReturnStock(group.Key.Location, group.Key.VariantId, group.Key.Lot, null, group.Sum(row => row.Quantity)));
        var boxes = await BoxesOfAsync(order, cancellationToken);
        return [.. (await InBoxesAsync(order.TenantId, [.. boxes.Select(unit => unit.Id)], cancellationToken)).Concat(loose)];
    }

    /// <summary>Un <c>Putaway</c> por saldo. Numera con <c>task-seq</c>: cada tarea se envía antes de numerar la siguiente (la numeración cuenta
    /// filas).</summary>
    public async Task CreateAsync(OutboundOrder order, IReadOnlyList<ReturnStock> stock, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(stock);
        foreach (var item in stock.OrderBy(item => item.LocationId).ThenBy(item => item.HandlingUnitId).ThenBy(item => item.VariantId))
        {
            var number = await tasks.NextNumberAsync(
                order.TenantId, await numberingDay.OfAsync(order.TenantId, now, cancellationToken), cancellationToken);
            tasks.Add(WarehouseTask.CreateReturnPutaway(
                order.TenantId,
                number,
                new WarehouseId(order.WarehouseId),
                new OwnerId(order.OwnerId),
                [WarehouseTaskLine.CreateReturn(
                    item.VariantId, item.LotId is { } lot ? new LotId(lot) : null, new LocationId(item.LocationId), item.Quantity, item.HandlingUnitId)],
                order.Id,
                now));
            await unitOfWork.FlushAsync(cancellationToken);
        }
    }

    /// <summary>Sella las placas abiertas, bloqueadas por id ascendente: una <c>Building</c> con saldo pasa a <c>Active</c> (la devolución la vacía y
    /// el ledger la cierra); una vacía se cierra ya.</summary>
    public async Task SealAsync(
        Guid tenantId, IReadOnlyCollection<Guid> boxIds, IReadOnlySet<Guid> stocked, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(boxIds);
        ArgumentNullException.ThrowIfNull(stocked);
        foreach (var id in boxIds.Distinct().Order())
        {
            if (!await units.LockAsync(tenantId, id, cancellationToken)
                || await units.GetAsync(tenantId, id, cancellationToken) is not { Status: HandlingUnitStatus.Building } unit)
            {
                continue;
            }

            if (stocked.Contains(id))
            {
                unit.CloseBox(hasStock: true, now);
            }
            else
            {
                unit.CloseWhenEmpty(now);
            }
        }
    }
}
