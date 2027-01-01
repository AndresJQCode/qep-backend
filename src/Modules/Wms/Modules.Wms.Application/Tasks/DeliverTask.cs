using BuildingBlocks.Application;
using FluentValidation;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Spec T6 §6.3: los valores de <c>TaskDto.DeliveryKind</c>, por nombre.</summary>
public static class PickDeliveryKind
{
    /// <summary>A una estación de empaque de la bodega, con la asignación del pedido.</summary>
    public const string Packing = "Packing";

    /// <summary>T6 §5.9 (D-8): el pedido de salida se canceló; lo que está en la mano vuelve a un bin de almacenamiento, sin asignación.</summary>
    public const string Storage = "Storage";
}

public sealed record DeliverTaskCommand(
    Guid TenantId,
    Guid TaskId,
    Guid LeaseToken,
    Guid ToLocationId,
    DateTimeOffset? OccurredAt,
    string DeviceId) : ICommand<TaskDto>
{
    public static DeliverTaskCommand From(Guid tenantId, Guid taskId, DeliverTaskRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(tenantId, taskId, request.LeaseToken, request.ToLocationId, request.OccurredAt, request.DeviceId?.Trim() ?? string.Empty);
    }
}

/// <summary>La ventana y el piso de <c>OccurredAt</c> los aplican la tarea y el ledger, como en <c>confirm</c>.</summary>
public sealed class DeliverTaskValidator : AbstractValidator<DeliverTaskCommand>
{
    public DeliverTaskValidator()
    {
        RuleFor(command => command.DeviceId).MustBeADeviceId();
        RuleFor(command => command.OccurredAt).NotNull();
    }
}

/// <summary>
/// Spec T6 §5.5.3: el operario entrega todo lo que tiene en la mano en una estación de empaque de la bodega (física, rol <c>Packing</c>;
/// si no, 422 <c>wms.task.location_invalid</c>; bloqueada o en conteo la frena el ledger). <b>Una</b> llamada al ledger, <c>HANDLING</c> →
/// estación. La tarea cierra si ya no queda nada por tomar ni en la mano. Ruta IK; el molde es <see cref="OperatorLineRunner.RunTaskAsync"/>
/// (V-18).
/// <para>Un <c>Pick</c> de un pedido de salida (T6 §5.7, V-21) entrega <b>una entrada por fila de asignación en la mano</b>: una línea tomada
/// en varias veces deja varias filas en <c>HANDLING</c> (la línea sigue al resto que quedó en el bin, no a lo que viajó), así que llevar la
/// fila de la línea intentaría sacar del bin desde <c>HANDLING</c>. Las filas son las abiertas del pedido en <c>HANDLING</c> (un solo
/// <c>Pick</c> abierto por pedido: todo lo de ahí es de éste); cada entrada mueve la clave exacta de su fila (su lote), que es la que entró a
/// la mano. Por línea del pedido lo de las filas tiene que cuadrar con lo que el <c>Pick</c> tiene en la mano: si no, es un defecto. Después
/// del ledger sube <c>quantity_picked</c> de cada línea del pedido.</para>
/// </summary>
public sealed class DeliverTaskHandler(
    OperatorLineRunner runner,
    IWarehouseRepository warehouses,
    HandlingLocations handling,
    IInventoryLedger ledger,
    IOutboundOrderRepository outboundOrders,
    IOutboundReservations reservations,
    OutboundPackPlanner packPlanner,
    IClock clock,
    ISerialUnitRepository serialUnits,
    IValidator<DeliverTaskCommand> validator)
    : ICommandHandler<DeliverTaskCommand, TaskDto>
{
    public async Task<TaskDto> HandleAsync(DeliverTaskCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await runner.AuthorizeAsync(command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var occurredAt = command.OccurredAt!.Value;

        return await runner.RunTaskAsync(
            new OperatorTaskRequest(
                command.TenantId, command.TaskId, command.LeaseToken, command.DeviceId, occurredAt, "deliver", command),
            (context, ct) => ApplyAsync(command, occurredAt, context, ct),
            cancellationToken);
    }

    private async Task ApplyAsync(
        DeliverTaskCommand command, DateTimeOffset occurredAt, OperatorTaskContext context, CancellationToken cancellationToken)
    {
        var (task, member) = (context.Task, context.MemberId);
        if (!TaskTypePolicy.IsTwoStep(task.Type))
        {
            throw new TaskTransitionException(task.Status.ToString(), "deliver");
        }

        var warehouse = await warehouses.GetAsync(command.TenantId, task.WarehouseId, cancellationToken)
            ?? throw WmsNotFound.Warehouse(task.WarehouseId.Value);
        var order = task.SourceType == TaskSourceType.OutboundOrder && task.SourceId is { } outboundOrderId
            ? await outboundOrders.GetAsync(command.TenantId, outboundOrderId, cancellationToken)
            : null;
        // T6 §5.9 (D-8): con el pedido cancelado, su cancelación ya soltó las filas de la mano; lo tomado vuelve a almacenamiento sin
        // asignación y no cuenta como entregado.
        var toStorage = order?.Status == OutboundOrderStatus.Cancelled;
        var destination = warehouse.FindLocation(new LocationId(command.ToLocationId));
        if (toStorage)
        {
            if (destination is null || destination.IsVirtual || destination.Status != LocationStatus.Active || !destination.AllowsStorage
                || destination.Id == warehouse.HandlingLocationId)
            {
                throw new WmsDomainException(
                    WmsErrorCodes.TaskLocationInvalid, "El pedido se canceló: devuelve lo que tienes en la mano a un bin de almacenamiento de la bodega.");
            }
        }
        // Riesgo T8 #5: el muelle de la bodega no es estación aunque le editen el rol (Warehouse.IsPackingStation).
        else if (destination is null || destination.IsVirtual || destination.Role != LocationRole.Packing || destination.Id == warehouse.ReceivingDockId)
        {
            throw new WmsDomainException(
                WmsErrorCodes.TaskLocationInvalid, "Ese destino no sirve: entrega en una estación de empaque de la bodega.");
        }

        var from = await handling.RequireAsync(warehouse, cancellationToken);
        var delivered = task.Deliver(member, command.LeaseToken, command.DeviceId, clock.UtcNow, occurredAt, context.MemberIsBusy);

        // Spec serie §6.4: la entrega mueve las series que la tarea tiene en la mano, repartidas por variante entre las entradas (sin cuerpo nuevo).
        var serials = new SerialsInHandPool(await serialUnits.ListInHandAsync(command.TenantId, task.Id, cancellationToken), task.Id);

        if (order is not null && !toStorage)
        {
            var picked = await DeliverRowsAsync(command, occurredAt, context, order, from, destination.Id, delivered, serials, cancellationToken);
            foreach (var (orderLineId, quantity) in picked)
            {
                order.ApplyPicked(orderLineId, quantity);
            }

            order.ObservePicking(task.Lines.Any(line => line.QuantityTaken > 0m));

            // T7 §5.4 (D-6, D-7): lo entregado en empaque pasa al Pack del pedido; task-seq ya se tomó antes del ledger.
            await packPlanner.SyncAsync(order, clock.UtcNow, cancellationToken);
            return;
        }

        var owner = task.OwnerId.Value;
        var entries = delivered
            .Select(item =>
            {
                var line = task.FindLine(item.LineId)!;
                var lot = line.LotId?.Value;
                return new LedgerEntry(
                    new StockKey(owner, from.Value, line.RequireVariant(), lot, StockStatus.Available),
                    new StockKey(owner, destination.Id.Value, line.RequireVariant(), lot, StockStatus.Available),
                    item.Quantity,
                    null,
                    TaskTypePolicy.MovementReasonOf(task.Type),
                    new LedgerDocument("Task", task.Id, line.Id),
                    occurredAt,
                    carriesReservation: toStorage ? null : line.ReservationId,
                    serialUnitIds: serials.Take(line.RequireVariant(), item.Quantity));
            })
            .ToList();
        serials.EnsureAllDelivered();
        await runner.LockNumberingBeforeLedgerAsync(context, cancellationToken);
        await ledger.PostAsync(
            new LedgerBatch(
                command.TenantId,
                Guid.CreateVersion7(),
                context.OperationKey,
                new LedgerActor(member, LedgerActorType.Human, command.DeviceId.Trim()),
                entries),
            cancellationToken);
    }

    // Una entrada por fila en la mano, con su asignación; devuelve lo entregado por línea del pedido de salida.
    private async Task<IReadOnlyDictionary<Guid, decimal>> DeliverRowsAsync(
        DeliverTaskCommand command,
        DateTimeOffset occurredAt,
        OperatorTaskContext context,
        OutboundOrder order,
        LocationId handlingId,
        LocationId destination,
        IReadOnlyList<DeliveredLine> delivered,
        SerialsInHandPool serials,
        CancellationToken cancellationToken)
    {
        var task = context.Task;
        var lines = delivered.Select(item => (Line: task.FindLine(item.LineId)!, item.Quantity)).ToList();
        // La fila de cada línea (la del resto en el bin, la que viajó entera o una ya cerrada) dice de qué línea del pedido es.
        var ofLine = await reservations.GetManyAsync(
            command.TenantId,
            [.. lines.Where(item => item.Line.ReservationId is not null).Select(item => item.Line.ReservationId!.Value)],
            cancellationToken);
        var inHand = (await reservations.ListOpenLocatedAsync(command.TenantId, order.OrderId, cancellationToken))
            .Where(row => row.LocationId == handlingId.Value)
            .ToList();

        Guid OrderLineOf(Guid? demandLineId) =>
            order.Lines.FirstOrDefault(line => line.OrderLineId == demandLineId)?.Id
            ?? throw new InvalidOperationException($"Pick {task.Id} carries stock of a line that is not in outbound order {order.Id}.");

        var expected = new Dictionary<Guid, decimal>();
        var documentLine = new Dictionary<(Guid OrderLine, Guid Variant, Guid? Lot), Guid>();
        foreach (var (line, quantity) in lines)
        {
            if (line.ReservationId is not { } reservationId || !ofLine.TryGetValue(reservationId, out var reservation))
            {
                throw new InvalidOperationException($"Line {line.Id} of pick {task.Id} has stock in hand without its allocation.");
            }

            var orderLine = OrderLineOf(reservation.DemandLineId);
            expected[orderLine] = expected.GetValueOrDefault(orderLine) + quantity;
            documentLine.TryAdd((orderLine, line.RequireVariant(), line.LotId?.Value), line.Id);
        }

        var carried = new Dictionary<Guid, decimal>();
        foreach (var row in inHand)
        {
            var orderLine = OrderLineOf(row.DemandLineId);
            carried[orderLine] = carried.GetValueOrDefault(orderLine) + row.Quantity;
        }

        if (expected.Count != carried.Count || expected.Any(pair => carried.GetValueOrDefault(pair.Key) != pair.Value))
        {
            throw new InvalidOperationException(
                $"Pick {task.Id} has {string.Join(", ", expected.Select(pair => $"{pair.Key}={pair.Value}"))} in hand but HANDLING holds "
                + $"{string.Join(", ", carried.Select(pair => $"{pair.Key}={pair.Value}"))} for outbound order {order.Id}.");
        }

        var owner = task.OwnerId.Value;
        var entries = inHand
            .Select(row =>
            {
                var orderLine = OrderLineOf(row.DemandLineId);
                var lot = row.LotId?.Value;
                return new LedgerEntry(
                    new StockKey(owner, handlingId.Value, row.VariantId, lot, StockStatus.Available),
                    new StockKey(owner, destination.Value, row.VariantId, lot, StockStatus.Available),
                    row.Quantity,
                    null,
                    TaskTypePolicy.MovementReasonOf(task.Type),
                    new LedgerDocument("Task", task.Id, documentLine.TryGetValue((orderLine, row.VariantId, lot), out var lineId) ? lineId : null),
                    occurredAt,
                    carriesReservation: row.Id,
                    serialUnitIds: serials.Take(row.VariantId, row.Quantity));
            })
            .ToList();
        serials.EnsureAllDelivered();
        await runner.LockNumberingBeforeLedgerAsync(context, cancellationToken);
        await ledger.PostAsync(
            new LedgerBatch(
                command.TenantId,
                Guid.CreateVersion7(),
                context.OperationKey,
                new LedgerActor(context.MemberId, LedgerActorType.Human, command.DeviceId.Trim()),
                entries),
            cancellationToken);
        return expected;
    }
}

/// <summary>Spec serie §6.4: las series en la mano de un <c>Pick</c>, que la entrega reparte en orden por variante entre sus entradas. Si no cuadran
/// con lo que la tarea tiene en la mano es un defecto (<see cref="InvalidOperationException"/>), no un 422.</summary>
internal sealed class SerialsInHandPool(IReadOnlyList<SerialInHand> inHand, Guid taskId)
{
    private readonly Dictionary<Guid, Queue<Guid>> _byVariant = inHand
        .GroupBy(serial => serial.VariantId)
        .ToDictionary(group => group.Key, group => new Queue<Guid>(group.Select(serial => serial.Id)));

    /// <summary>Las series de <paramref name="quantity"/> unidades de esa variante; vacío si la variante no tiene series en la mano.</summary>
    public IReadOnlyList<Guid> Take(Guid variantId, decimal quantity)
    {
        if (!_byVariant.TryGetValue(variantId, out var queue))
        {
            return [];
        }

        if (quantity != decimal.Truncate(quantity) || queue.Count < quantity)
        {
            throw new InvalidOperationException(
                $"Pick {taskId} delivers {quantity} of variant {variantId} but has {queue.Count} serials of it in HANDLING.");
        }

        return [.. Enumerable.Range(0, (int)quantity).Select(_ => queue.Dequeue())];
    }

    public void EnsureAllDelivered()
    {
        if (_byVariant.Values.Any(queue => queue.Count > 0))
        {
            throw new InvalidOperationException($"Pick {taskId} leaves serials in HANDLING that its delivery does not move.");
        }
    }
}
