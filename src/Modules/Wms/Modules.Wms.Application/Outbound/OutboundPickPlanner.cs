using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>
/// Spec T6 §5.6 (D-2, D-3): la <b>única</b> autoridad que sincroniza el <c>Pick</c> de un pedido de salida con sus asignaciones. Corre bajo el
/// candado <c>inventory-document:Order:{id}</c> de quien llama y dentro de su transacción, al final de una pasada de asignación
/// (<see cref="OutboundAllocator"/>), al cerrar un <c>Replenish</c> (<see cref="OutboundReplenishClosedHook"/>), en el faltante de un <c>Pick</c> y
/// al cerrar un <c>Pick</c> (<see cref="OutboundPickClosedHook"/>). Siempre hace lo mismo:
/// <list type="number">
/// <item>Lo descubierto: las asignaciones abiertas del pedido en ubicaciones con <c>allows_picking</c> (ni <c>HANDLING</c>, ni empaque, ni reserva)
/// que ninguna línea abierta del <c>Pick</c> abierto apunta.</item>
/// <item>Lo agrega al <c>Pick</c> abierto (cualquier estado no terminal) o crea uno, con las líneas por ruta (<c>path</c>) y hasta
/// <see cref="WarehouseTask.MaxLines"/>: lo que no cabe espera al siguiente, que crea el cierre de éste (nunca hay dos abiertos:
/// <c>IX_tasks_open_pick</c>).</item>
/// <item>Un <c>Pick</c> <c>Planned</c>/<c>Ready</c> espera <c>Blocked(WaitingReplenishment)</c> mientras el pedido tenga un <c>Replenish</c> abierto y
/// vuelve al pool cuando ya no hay ninguno; uno asignado o en curso no se bloquea.</item>
/// <item>Al final, <see cref="OutboundOrder.ObservePicking"/> con lo que el <c>Pick</c> abierto tiene tomado.</item>
/// </list>
/// <para>El número de un <c>Pick</c> nuevo lo trae quien llama (<see cref="OutboundAllocator"/> lo pide con los de sus <c>Replenish</c>, antes de
/// bloquear saldos) o se pide acá: entonces quien llama ya tomó <c>task-seq</c> antes de su llamada al ledger (§5.6.5). Primero se envía lo
/// pendiente de la transacción (asignaciones nuevas, filas que el ledger partió, la tarea que acaba de cerrar): las consultas leen la base.</para>
/// </summary>
public sealed class OutboundPickPlanner(
    IWarehouseTaskRepository tasks,
    IOutboundReservations reservations,
    IWarehouseRepository warehouses,
    HandlingLocations handling,
    IWmsUnitOfWork unitOfWork,
    WmsNumberingDay numberingDay)
{
    public async Task SyncAsync(OutboundOrder order, string? reservedNumber, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (order.Status == OutboundOrderStatus.Cancelled)
        {
            return;
        }

        await unitOfWork.FlushAsync(cancellationToken);
        WarehouseTask? pick = null;
        if (await tasks.FindOpenPickIdAsync(order.TenantId, order.Id, cancellationToken) is { } pickId)
        {
            // §7: la fila antes de cargarla, también cuando no es la tarea del camino.
            await tasks.LockAsync(order.TenantId, pickId, cancellationToken);
            pick = await tasks.GetAsync(order.TenantId, pickId, cancellationToken)
                ?? throw new InvalidOperationException($"The open pick {pickId} vanished under the document lock.");
        }

        var covered = pick?.Lines
            .Where(line => line.Status == TaskLineStatus.Open && line.ReservationId is not null)
            .Select(line => line.ReservationId!.Value)
            .ToHashSet() ?? [];
        // T7 §5.10: la asignación de lo correcto que volvió al bin del pick la trae la Exchange, no otro Pick.
        covered.UnionWith(await tasks.ListOpenLineReservationsAsync(order.TenantId, order.Id, WarehouseTaskType.Exchange, cancellationToken));
        // T8: la asignación de un CrossDock abierto la lleva él (o la suelta su cierre, si su línea ya se canceló o quedó corta), aunque el muelle
        // admita picking. Por eso cuentan todas sus líneas y no sólo las abiertas.
        covered.UnionWith((await tasks.ListOfOrderAsync(order.TenantId, order.Id, WarehouseTaskType.CrossDock, cancellationToken))
            .Where(task => task.Status is not (WarehouseTaskStatus.Done or WarehouseTaskStatus.Cancelled))
            .SelectMany(task => task.Lines)
            .Where(line => line.ReservationId is not null)
            .Select(line => line.ReservationId!.Value));
        var warehouse = await warehouses.GetAsync(order.TenantId, new WarehouseId(order.WarehouseId), cancellationToken)
            ?? throw new InvalidOperationException($"The warehouse {order.WarehouseId} of outbound order {order.Id} does not exist.");
        var uncovered = (await reservations.ListOpenLocatedAsync(order.TenantId, order.OrderId, cancellationToken))
            .Where(reservation => !covered.Contains(reservation.Id))
            .Select(reservation => (Reservation: reservation, Location: warehouse.FindLocation(new LocationId(reservation.LocationId!.Value))))
            .Where(pair => pair.Location is { AllowsPicking: true, IsVirtual: false })
            .OrderBy(pair => pair.Location!.Path, StringComparer.Ordinal)
            .ThenBy(pair => pair.Reservation.Id)
            .ToList();

        if (uncovered.Count > 0)
        {
            var room = WarehouseTask.MaxLines - (pick?.Lines.Count ?? 0);
            var lines = uncovered
                .Take(room)
                .Select(pair => WarehouseTaskLine.CreatePick(
                    pair.Reservation.VariantId,
                    pair.Reservation.LotId,
                    pair.Location!.Id,
                    pair.Reservation.Quantity,
                    pair.Reservation.Id))
                .ToList();
            if (pick is not null)
            {
                if (lines.Count > 0)
                {
                    pick.AddPickLines(lines);
                }
            }
            else
            {
                // V-20: un pod viejo pudo crear la bodega sin HANDLING; el Pick la necesita al tomar.
                await handling.RequireAsync(warehouse, cancellationToken);
                var number = reservedNumber
                    ?? await tasks.NextNumberAsync(order.TenantId, await numberingDay.OfAsync(order.TenantId, now, cancellationToken), cancellationToken);
                pick = WarehouseTask.CreatePick(
                    order.TenantId,
                    number,
                    new WarehouseId(order.WarehouseId),
                    new OwnerId(order.OwnerId),
                    lines,
                    order.Id,
                    order.DueAt,
                    now);
                tasks.Add(pick);
            }
        }

        if (pick is not null)
        {
            await SyncWaitingAsync(order, pick, now, cancellationToken);
        }

        order.ObservePicking(pick?.Lines.Any(line => line.QuantityTaken > 0m) ?? false);
    }

    // D-2: sin filas de dependencia. Sólo un Pick que nadie tiene en camino espera la reposición.
    private async Task SyncWaitingAsync(OutboundOrder order, WarehouseTask pick, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var waits = pick.Status is WarehouseTaskStatus.Planned or WarehouseTaskStatus.Ready or WarehouseTaskStatus.Blocked
            && await tasks.HasOpenReplenishAsync(order.TenantId, order.Id, cancellationToken);
        if (waits && pick.Status is WarehouseTaskStatus.Planned or WarehouseTaskStatus.Ready)
        {
            pick.Block(TaskBlockedReason.WaitingReplenishment, Guid.Empty, now);
        }
        else if (!waits && pick is { Status: WarehouseTaskStatus.Blocked, BlockedReason: TaskBlockedReason.WaitingReplenishment })
        {
            pick.Unblock(now);
        }
    }
}
