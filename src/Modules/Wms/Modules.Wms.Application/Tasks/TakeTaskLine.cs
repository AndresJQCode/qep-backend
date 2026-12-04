using BuildingBlocks.Application;
using FluentValidation;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

public sealed record TakeTaskLineCommand(
    Guid TenantId,
    Guid TaskId,
    Guid LineId,
    Guid LeaseToken,
    Guid FromLocationId,
    Guid? LotId,
    decimal Quantity,
    DateTimeOffset? OccurredAt,
    string DeviceId,
    IReadOnlyList<string>? Serials = null) : ICommand<TaskDto>
{
    public static TakeTaskLineCommand From(Guid tenantId, Guid taskId, Guid lineId, TakeTaskLineRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(
            tenantId,
            taskId,
            lineId,
            request.LeaseToken,
            request.FromLocationId,
            request.LotId,
            request.Quantity,
            request.OccurredAt,
            request.DeviceId ?? string.Empty,
            request.Serials);
    }
}

/// <summary>Que la cantidad no supere lo que falta tomar, el lote de la línea y la ventana y el piso de <c>OccurredAt</c> los decide el
/// dominio, que ve la línea y la tarea.</summary>
public sealed class TakeTaskLineValidator : AbstractValidator<TakeTaskLineCommand>
{
    // La columna es numeric(18,6): una cantidad mayor desbordaría en la base (como en short).
    private const decimal QuantityLimit = 1_000_000_000_000m;

    public TakeTaskLineValidator()
    {
        RuleFor(command => command.DeviceId).MustBeADeviceId();
        RuleFor(command => command.Quantity).GreaterThan(0m).LessThanOrEqualTo(QuantityLimit);
        RuleFor(command => command.OccurredAt).NotNull();
        RuleFor(command => command.Serials).MustBeSerials();
    }
}

/// <summary>
/// Spec T6 §5.5.1: el operario toma parte o todo de una línea de un <c>Pick</c>: sale del bin hacia <c>HANDLING</c> en <b>una</b> llamada
/// al ledger, con la asignación de la línea viajando con la mercancía (si la toma es parcial, la línea sigue al resto). Lo tomado no
/// cierra la tarea: queda en la mano hasta entregar. Ruta IK; el molde (locks, lease, DA-32, recibo) es el de <see cref="OperatorLineRunner"/>.
/// </summary>
public sealed class TakeTaskLineHandler(
    OperatorLineRunner runner,
    HandlingLocations handling,
    IInventoryLedger ledger,
    IOutboundOrderRepository outboundOrders,
    IClock clock,
    SerialResolver serials,
    IValidator<TakeTaskLineCommand> validator)
    : ICommandHandler<TakeTaskLineCommand, TaskDto>
{
    public async Task<TaskDto> HandleAsync(TakeTaskLineCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await runner.AuthorizeAsync(command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var occurredAt = command.OccurredAt!.Value;

        return await runner.RunAsync(
            new OperatorLineRequest(
                command.TenantId,
                command.TaskId,
                command.LineId,
                command.LeaseToken,
                command.DeviceId,
                occurredAt,
                "take",
                command,
                command.Quantity),
            (context, ct) => ApplyAsync(command, occurredAt, context, ct),
            cancellationToken);
    }

    private async Task ApplyAsync(
        TakeTaskLineCommand command, DateTimeOffset occurredAt, OperatorLineContext context, CancellationToken cancellationToken)
    {
        var (task, line, member) = (context.Task, context.Line, context.MemberId);
        if (!TaskTypePolicy.IsTwoStep(task.Type))
        {
            throw new TaskTransitionException(task.Status.ToString(), "take-line");
        }

        if (command.FromLocationId != line.FromLocationId.Value)
        {
            throw new WmsDomainException(WmsErrorCodes.TaskLocationMismatch, "La ubicación escaneada no es la de la línea.");
        }

        // Lo que entra a HANDLING es la clave de la línea, la que la entrega va a sacar de ahí (la línea no guarda otro lote): en un Pick el lote
        // lo fija la asignación, así que un lote escaneado sobre una línea sin lote no tiene con qué cuadrar.
        if (line.LotId is null && command.LotId is not null)
        {
            throw new WmsDomainException(WmsErrorCodes.TaskLotMismatch, "El lote escaneado no es el de la línea.");
        }

        var to = await handling.RequireAsync(command.TenantId, task.WarehouseId, cancellationToken);
        task.TakeLine(
            member,
            command.LeaseToken,
            command.DeviceId,
            line.Id,
            command.Quantity,
            command.LotId is { } scanned ? new LotId(scanned) : null,
            clock.UtcNow,
            occurredAt,
            context.MemberIsBusy);

        // Spec serie §6.4: cada serie escaneada, suelta en el bin de la línea, en su estado y del dueño (después de la transición, como en
        // confirm: una toma que la tarea no admite responde eso antes que la serie). Sin bloqueo, para responder con el texto que falló; el
        // ledger vuelve a verificar bajo el candado.
        var lot = line.LotId?.Value;
        var owner = task.OwnerId.Value;
        var from = new StockKey(owner, line.FromLocationId.Value, line.RequireVariant(), lot, line.StockStatus);
        var serialUnitIds = await serials.ResolveAsync(command.TenantId, from, command.Quantity, command.Serials, cancellationToken);

        var entry = new LedgerEntry(
            from,
            new StockKey(owner, to.Value, line.RequireVariant(), lot, TaskTypePolicy.DestinationStatus(task.Type, line.StockStatus)),
            command.Quantity,
            null,
            TaskTypePolicy.MovementReasonOf(task.Type),
            new LedgerDocument("Task", task.Id, line.Id),
            occurredAt,
            carriesReservation: line.ReservationId,
            serialUnitIds: serialUnitIds);
        await runner.LockNumberingBeforeLedgerAsync(context, cancellationToken);
        var posting = await ledger.PostAsync(
            new LedgerBatch(
                command.TenantId,
                Guid.CreateVersion7(),
                context.OperationKey,
                new LedgerActor(member, LedgerActorType.Human, command.DeviceId.Trim()),
                [entry]),
            cancellationToken);
        ReplenishReservations.FollowTheRest(task, line, posting);

        // T6 §5.11: con algo en la mano el pedido está en Picking. El molde ya tomó el candado del documento.
        if (task.SourceType == TaskSourceType.OutboundOrder
            && task.SourceId is { } outboundOrderId
            && await outboundOrders.GetAsync(command.TenantId, outboundOrderId, cancellationToken) is { } order)
        {
            order.ObservePicking(anyTaken: true);
        }
    }
}
