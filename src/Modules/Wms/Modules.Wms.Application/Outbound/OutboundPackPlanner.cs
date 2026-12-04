using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>
/// Spec T7 §5.4 (D-6, D-7): la <b>única</b> autoridad sobre el <c>Pack</c> de un pedido de salida, sin <c>task_dependencies</c>. Corre bajo el
/// candado <c>inventory-document:Order:{id}</c> de quien llama y dentro de su transacción: al final de <c>deliver</c> a una estación, tras el
/// faltante de un <c>Pack</c> y (T7c) al cerrar una <c>Exchange</c>. Siempre hace lo mismo:
/// <list type="number">
/// <item>Lo descubierto, <b>por cantidad</b>: por estación, variante y lote, lo suelto del pedido (asignaciones abiertas sin placa en una estación
/// <c>Packing</c>) menos lo que les falta a las líneas abiertas del <c>Pack</c> con esa clave. Por cantidad y no por fila: empacar y desempacar
/// parten las filas (las acciones del empacador mueven por fila, plan V-5), y una fila suelta sin línea que la apunte no siempre es mercancía nueva.
/// Lo que ya está en una placa no se vuelve a empacar.</item>
/// <item>Si hay un <c>Pack</c> abierto, se lo agrega (cualquier estado no terminal). Si no, lo crea <b>sólo</b> cuando el pedido llegó a
/// <c>Picked</c>: antes, lo entregado espera en la estación. Tope <see cref="WarehouseTask.MaxLines"/>: lo que no cabe lo toma el siguiente.</item>
/// </list>
/// <para>Quien llama ya tomó <c>task-seq</c> antes de su llamada al ledger (<c>deliver</c> lo toma desde T6), así que numerar acá no rompe el
/// orden de bloqueos. Primero se envía lo pendiente: las consultas leen la base.</para>
/// </summary>
public sealed class OutboundPackPlanner(
    IWarehouseTaskRepository tasks,
    IOutboundReservations reservations,
    IWarehouseRepository warehouses,
    IWmsUnitOfWork unitOfWork,
    WmsNumberingDay numberingDay)
{
    public async Task SyncAsync(OutboundOrder order, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (order.Status is OutboundOrderStatus.Cancelled or OutboundOrderStatus.Packed or OutboundOrderStatus.Staged
            or OutboundOrderStatus.Shipped)
        {
            return;
        }

        await unitOfWork.FlushAsync(cancellationToken);
        WarehouseTask? pack = null;
        if (await tasks.FindOpenPackIdAsync(order.TenantId, order.Id, cancellationToken) is { } packId)
        {
            await tasks.LockAsync(order.TenantId, packId, cancellationToken);
            pack = await tasks.GetAsync(order.TenantId, packId, cancellationToken)
                ?? throw new InvalidOperationException($"The open pack {packId} vanished under the document lock.");
        }

        if (pack is null && order.Status != OutboundOrderStatus.Picked)
        {
            return;
        }

        // T8 (plan V-9): lo que un CrossDock a medias ya dejó en la estación no cuenta como entregado hasta que cierra, y su cierre siempre vuelve a
        // pasar por acá. Empacarlo antes dejaría que un faltante de empaque soltara más de lo entregado.
        if (await tasks.HasCrossDockUnderwayAsync(order.TenantId, order.Id, cancellationToken))
        {
            return;
        }

        var openLines = pack?.Lines.Where(line => line.Status == TaskLineStatus.Open).ToList() ?? [];
        var pending = openLines
            .GroupBy(line => (Location: line.FromLocationId.Value, line.VariantId, Lot: line.LotId?.Value))
            .ToDictionary(group => group.Key, group => group.Sum(line => line.Remaining));
        var anchored = openLines.Where(line => line.ReservationId is not null).Select(line => line.ReservationId!.Value).ToHashSet();
        var warehouse = await warehouses.GetAsync(order.TenantId, new WarehouseId(order.WarehouseId), cancellationToken)
            ?? throw new InvalidOperationException($"The warehouse {order.WarehouseId} of outbound order {order.Id} does not exist.");
        var loose = (await reservations.ListOpenLocatedAsync(order.TenantId, order.OrderId, cancellationToken))
            .Where(reservation => reservation.HandlingUnitId is null)
            .Select(reservation => (Reservation: reservation, Location: warehouse.FindLocation(new LocationId(reservation.LocationId!.Value))))
            // Riesgo T8 #5: lo que espera cross-docking en el muelle no se empaca aunque al muelle le hayan puesto el rol de empaque.
            .Where(pair => pair.Location is { Role: LocationRole.Packing, IsVirtual: false } && pair.Location.Id != warehouse.ReceivingDockId)
            .GroupBy(pair => (Location: pair.Reservation.LocationId!.Value, pair.Reservation.VariantId, Lot: pair.Reservation.LotId?.Value))
            .Select(group =>
            {
                var rows = group.OrderBy(pair => anchored.Contains(pair.Reservation.Id) ? 1 : 0).ThenBy(pair => pair.Reservation.Id).ToList();
                var excess = rows.Sum(pair => pair.Reservation.Quantity) - pending.GetValueOrDefault(group.Key);
                return (Location: rows[0].Location!, Anchor: rows[0].Reservation, Excess: excess);
            })
            .Where(item => item.Excess > 0m)
            .OrderBy(item => item.Location.Path, StringComparer.Ordinal)
            .ThenBy(item => item.Anchor.Id)
            .ToList();
        if (loose.Count == 0)
        {
            return;
        }

        var room = WarehouseTask.MaxLines - (pack?.Lines.Count ?? 0);
        var lines = loose
            .Take(room)
            .Select(item => WarehouseTaskLine.CreatePack(
                item.Anchor.VariantId, item.Anchor.LotId, item.Location.Id, item.Excess, item.Anchor.Id))
            .ToList();
        if (lines.Count == 0)
        {
            return;
        }

        if (pack is not null)
        {
            pack.AddPackLines(lines);
            return;
        }

        var number = await tasks.NextNumberAsync(
            order.TenantId, await numberingDay.OfAsync(order.TenantId, now, cancellationToken), cancellationToken);
        tasks.Add(WarehouseTask.CreatePack(
            order.TenantId,
            number,
            new WarehouseId(order.WarehouseId),
            new OwnerId(order.OwnerId),
            lines,
            order.Id,
            order.DueAt,
            now));
    }
}
