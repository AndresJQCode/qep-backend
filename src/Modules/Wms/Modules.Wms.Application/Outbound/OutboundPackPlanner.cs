using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>
/// Spec T7 §5.4 (D-6, D-7): la <b>única</b> autoridad sobre el <c>Pack</c> de un pedido de salida, sin <c>task_dependencies</c>. Corre bajo el
/// candado <c>inventory-document:Order:{id}</c> de quien llama y dentro de su transacción: al final de <c>deliver</c> a una estación, tras el
/// faltante de un <c>Pack</c> y (T7c) al cerrar una <c>Exchange</c>. Siempre hace lo mismo:
/// <list type="number">
/// <item>Lo descubierto: las asignaciones abiertas y <b>sueltas</b> del pedido en una estación <c>Packing</c> que ninguna línea abierta del
/// <c>Pack</c> abierto apunta (lo que ya está en una placa no se vuelve a empacar).</item>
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
        if (order.Status is OutboundOrderStatus.Cancelled or OutboundOrderStatus.Packed)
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

        var covered = pack?.Lines
            .Where(line => line.Status == TaskLineStatus.Open && line.ReservationId is not null)
            .Select(line => line.ReservationId!.Value)
            .ToHashSet() ?? [];
        var warehouse = await warehouses.GetAsync(order.TenantId, new WarehouseId(order.WarehouseId), cancellationToken)
            ?? throw new InvalidOperationException($"The warehouse {order.WarehouseId} of outbound order {order.Id} does not exist.");
        var uncovered = (await reservations.ListOpenLocatedAsync(order.TenantId, order.OrderId, cancellationToken))
            .Where(reservation => reservation.HandlingUnitId is null && !covered.Contains(reservation.Id))
            .Select(reservation => (Reservation: reservation, Location: warehouse.FindLocation(new LocationId(reservation.LocationId!.Value))))
            .Where(pair => pair.Location is { Role: LocationRole.Packing, IsVirtual: false })
            .OrderBy(pair => pair.Location!.Path, StringComparer.Ordinal)
            .ThenBy(pair => pair.Reservation.Id)
            .ToList();
        if (uncovered.Count == 0)
        {
            return;
        }

        var room = WarehouseTask.MaxLines - (pack?.Lines.Count ?? 0);
        var lines = uncovered
            .Take(room)
            .Select(pair => WarehouseTaskLine.CreatePack(
                pair.Reservation.VariantId, pair.Reservation.LotId, pair.Location!.Id, pair.Reservation.Quantity, pair.Reservation.Id))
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
