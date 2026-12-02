using BuildingBlocks.Application;
using FluentValidation;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Spec T6 §6.3: los valores de <c>TaskDto.DeliveryKind</c>, por nombre. <c>Storage</c> (el pedido se canceló y se entrega a un bin)
/// llega con el Bloque 3.</summary>
public static class PickDeliveryKind
{
    public const string Packing = "Packing";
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
        return new(tenantId, taskId, request.LeaseToken, request.ToLocationId, request.OccurredAt, request.DeviceId ?? string.Empty);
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
/// si no, 422 <c>wms.task.location_invalid</c>; bloqueada o en conteo la frena el ledger). <b>Una</b> llamada al ledger con una entrada
/// por línea en mano, <c>HANDLING</c> → estación, con la asignación de la línea (el Bloque 3 la pasa a una entrada por fila en mano). La
/// tarea cierra si ya no queda nada por tomar ni en la mano. Ruta IK; el molde es <see cref="OperatorLineRunner.RunTaskAsync"/> (V-18).
/// </summary>
public sealed class DeliverTaskHandler(
    OperatorLineRunner runner,
    IWarehouseRepository warehouses,
    HandlingLocations handling,
    IInventoryLedger ledger,
    IClock clock,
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
        var destination = warehouse.FindLocation(new LocationId(command.ToLocationId));
        if (destination is null || destination.IsVirtual || destination.Role != LocationRole.Packing)
        {
            throw new WmsDomainException(
                WmsErrorCodes.TaskLocationInvalid, "Ese destino no sirve: entrega en una estación de empaque de la bodega.");
        }

        var from = await handling.RequireAsync(warehouse, cancellationToken);
        var delivered = task.Deliver(member, command.LeaseToken, command.DeviceId, clock.UtcNow, occurredAt, context.MemberIsBusy);

        var owner = task.OwnerId.Value;
        var entries = delivered
            .Select(item =>
            {
                var line = task.FindLine(item.LineId)!;
                var lot = line.LotId?.Value;
                return new LedgerEntry(
                    new StockKey(owner, from.Value, line.VariantId, lot, StockStatus.Available),
                    new StockKey(owner, destination.Id.Value, line.VariantId, lot, StockStatus.Available),
                    item.Quantity,
                    null,
                    TaskTypePolicy.MovementReasonOf(task.Type),
                    new LedgerDocument("Task", task.Id, line.Id),
                    occurredAt,
                    carriesReservation: line.ReservationId);
            })
            .ToList();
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
}
