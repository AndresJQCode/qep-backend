using BuildingBlocks.Application;
using FluentValidation;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>Spec T7 §6.1: el empacador abre una placa en <c>LocationId</c>, la estación de alguna línea abierta del <c>Pack</c>. Ruta IK.</summary>
public sealed record OpenHandlingUnitRequest(Guid LeaseToken, Guid LocationId, DateTimeOffset? OccurredAt, string? DeviceId) : IIdempotentRequest;

/// <summary>Spec T7 §6.1: mete <c>Quantity</c> de la línea en la placa <c>Building</c> <c>HandlingUnitId</c>. La app puede mandar una unidad por
/// escaneo o la cantidad junta: el servidor no distingue. <c>LotId</c> es el escaneado; si la línea fija lote tiene que ser ése. Ruta IK.
/// Spec serie §6.5: <c>Serials</c>, obligatoria en una variante por serie, una por unidad, sueltas en la estación (D-5).</summary>
public sealed record PackTaskLineRequest(
    Guid LeaseToken,
    Guid HandlingUnitId,
    Guid? LotId,
    decimal Quantity,
    DateTimeOffset? OccurredAt,
    string? DeviceId,
    IReadOnlyList<string>? Serials = null) : IIdempotentRequest;

/// <summary>Spec T7 §6.1: saca <c>Quantity</c> de lo que la línea metió en la placa <c>Building</c> (el error de dedo). Ruta IK. Spec serie §6.5:
/// <c>Serials</c>, obligatoria en una variante por serie, cada una dentro de esa placa.</summary>
public sealed record UnpackTaskLineRequest(
    Guid LeaseToken,
    Guid HandlingUnitId,
    decimal Quantity,
    DateTimeOffset? OccurredAt,
    string? DeviceId,
    IReadOnlyList<string>? Serials = null) : IIdempotentRequest;

/// <summary>Spec T7 §6.1: «Cerrar caja». Con saldo queda <c>Active</c>; vacía, <c>Closed</c>. La etiqueta sale aparte. Ruta IK.</summary>
public sealed record CloseHandlingUnitRequest(Guid LeaseToken, DateTimeOffset? OccurredAt, string? DeviceId) : IIdempotentRequest;

public sealed record OpenHandlingUnitCommand(
    Guid TenantId, Guid TaskId, Guid LeaseToken, Guid LocationId, DateTimeOffset? OccurredAt, string DeviceId) : ICommand<TaskDto>
{
    public static OpenHandlingUnitCommand From(Guid tenantId, Guid taskId, OpenHandlingUnitRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(tenantId, taskId, request.LeaseToken, request.LocationId, request.OccurredAt, request.DeviceId ?? string.Empty);
    }
}

public sealed record PackTaskLineCommand(
    Guid TenantId,
    Guid TaskId,
    Guid LineId,
    Guid LeaseToken,
    Guid HandlingUnitId,
    Guid? LotId,
    decimal Quantity,
    DateTimeOffset? OccurredAt,
    string DeviceId,
    IReadOnlyList<string>? Serials = null) : ICommand<TaskDto>
{
    public static PackTaskLineCommand From(Guid tenantId, Guid taskId, Guid lineId, PackTaskLineRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(
            tenantId, taskId, lineId, request.LeaseToken, request.HandlingUnitId, request.LotId, request.Quantity, request.OccurredAt,
            request.DeviceId ?? string.Empty, request.Serials);
    }
}

public sealed record UnpackTaskLineCommand(
    Guid TenantId,
    Guid TaskId,
    Guid LineId,
    Guid LeaseToken,
    Guid HandlingUnitId,
    decimal Quantity,
    DateTimeOffset? OccurredAt,
    string DeviceId,
    IReadOnlyList<string>? Serials = null) : ICommand<TaskDto>
{
    public static UnpackTaskLineCommand From(Guid tenantId, Guid taskId, Guid lineId, UnpackTaskLineRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(
            tenantId, taskId, lineId, request.LeaseToken, request.HandlingUnitId, request.Quantity, request.OccurredAt,
            request.DeviceId ?? string.Empty, request.Serials);
    }
}

public sealed record CloseHandlingUnitCommand(
    Guid TenantId, Guid TaskId, Guid HandlingUnitId, Guid LeaseToken, DateTimeOffset? OccurredAt, string DeviceId) : ICommand<TaskDto>
{
    public static CloseHandlingUnitCommand From(Guid tenantId, Guid taskId, Guid handlingUnitId, CloseHandlingUnitRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(tenantId, taskId, handlingUnitId, request.LeaseToken, request.OccurredAt, request.DeviceId ?? string.Empty);
    }
}

/// <summary>La ventana y el piso de <c>OccurredAt</c> los aplican la tarea y el ledger, como en <c>confirm</c>.</summary>
public sealed class OpenHandlingUnitValidator : AbstractValidator<OpenHandlingUnitCommand>
{
    public OpenHandlingUnitValidator()
    {
        RuleFor(command => command.DeviceId).MustBeADeviceId();
        RuleFor(command => command.OccurredAt).NotNull();
    }
}

public sealed class PackTaskLineValidator : AbstractValidator<PackTaskLineCommand>
{
    public PackTaskLineValidator()
    {
        RuleFor(command => command.DeviceId).MustBeADeviceId();
        RuleFor(command => command.Quantity).GreaterThan(0m).LessThanOrEqualTo(PackRules.QuantityLimit);
        RuleFor(command => command.OccurredAt).NotNull();
        RuleFor(command => command.Serials).MustBeSerials();
    }
}

public sealed class UnpackTaskLineValidator : AbstractValidator<UnpackTaskLineCommand>
{
    public UnpackTaskLineValidator()
    {
        RuleFor(command => command.DeviceId).MustBeADeviceId();
        RuleFor(command => command.Quantity).GreaterThan(0m).LessThanOrEqualTo(PackRules.QuantityLimit);
        RuleFor(command => command.OccurredAt).NotNull();
        RuleFor(command => command.Serials).MustBeSerials();
    }
}

public sealed class CloseHandlingUnitValidator : AbstractValidator<CloseHandlingUnitCommand>
{
    public CloseHandlingUnitValidator()
    {
        RuleFor(command => command.DeviceId).MustBeADeviceId();
        RuleFor(command => command.OccurredAt).NotNull();
    }
}

/// <summary>Lo que comparten las acciones del empacador (spec T7 §5.4): el pedido de salida del <c>Pack</c>, la placa válida para la tarea y las
/// filas de asignación que se mueven.</summary>
public static class PackRules
{
    /// <summary>La columna es <c>numeric(18,6)</c>: una cantidad mayor desbordaría en la base.</summary>
    public const decimal QuantityLimit = 1_000_000_000_000m;

    /// <summary>La placa del cuerpo: del tenant, del pedido de salida del <c>Pack</c>, del dueño de la tarea y en <paramref name="station"/>; si
    /// no, 422 <c>wms.handling_unit.invalid</c>. La fila se bloquea antes de leerla (§7: placa antes que saldos).</summary>
    public static async Task<HandlingUnit> RequireUnitAsync(
        IHandlingUnitRepository units, WarehouseTask task, Guid handlingUnitId, Guid station, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(units);
        ArgumentNullException.ThrowIfNull(task);
        if (!await units.LockAsync(task.TenantId, handlingUnitId, cancellationToken)
            || await units.GetAsync(task.TenantId, handlingUnitId, cancellationToken) is not { } unit
            || unit.SourceType != HandlingUnitSources.OutboundOrder
            || unit.SourceId != task.SourceId
            || unit.OwnerId != task.OwnerId.Value
            || unit.CurrentLocationId != station)
        {
            throw new WmsDomainException(WmsErrorCodes.HandlingUnitInvalid, "Esa placa no es de este pedido ni de esta estación.");
        }

        return unit;
    }

    /// <summary>El pedido de salida de un <c>Pack</c>, rastreado.</summary>
    public static async Task<OutboundOrder> RequireOrderAsync(
        IOutboundOrderRepository outboundOrders, WarehouseTask task, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(outboundOrders);
        ArgumentNullException.ThrowIfNull(task);
        if (task.SourceType != TaskSourceType.OutboundOrder || task.SourceId is not { } outboundOrderId)
        {
            throw new InvalidOperationException($"Pack {task.Id} has no outbound order.");
        }

        return await outboundOrders.GetAsync(task.TenantId, outboundOrderId, cancellationToken)
            ?? throw new InvalidOperationException($"The outbound order {outboundOrderId} of pack {task.Id} does not exist.");
    }

    /// <summary>
    /// Plan V-5 y §5.4: las entradas del ledger que llevan <paramref name="quantity"/> de la variante y el lote de la línea de una clave a otra en
    /// la estación, <b>una por fila de asignación</b> del pedido que está en el origen (como la entrega de un <c>Pick</c>, V-21 de T6): empacar y
    /// desempacar en varias veces deja varias filas, y llevar sólo la de la línea dejaría al resto sin poder empacarse. Primero la fila de la
    /// línea; la última fila puede viajar a medias (el ledger la parte). <paramref name="fromUnit"/> y <paramref name="toUnit"/> son la placa de
    /// cada extremo (<c>null</c>: suelto). Si las filas no alcanzan, lo que dice la tarea y lo que dice la reserva se descuadraron: es un defecto.
    /// </summary>
    public static async Task<IReadOnlyList<(Reservation Row, decimal Quantity)>> RowsAsync(
        IOutboundReservations reservations,
        OutboundOrder order,
        WarehouseTaskLine line,
        Guid? fromUnit,
        decimal quantity,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reservations);
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(line);
        var rows = (await reservations.ListOpenLocatedAsync(order.TenantId, order.OrderId, cancellationToken))
            .Where(row => row.LocationId == line.FromLocationId.Value
                && row.HandlingUnitId == fromUnit
                && row.VariantId == line.VariantId
                && row.LotId == line.LotId)
            .OrderBy(row => row.Id == line.ReservationId ? 0 : 1)
            .ThenBy(row => row.Id)
            .ToList();
        var picked = new List<(Reservation, decimal)>();
        var left = quantity;
        foreach (var row in rows)
        {
            if (left <= 0m)
            {
                break;
            }

            var take = Math.Min(left, row.Quantity);
            picked.Add((row, take));
            left -= take;
        }

        return left > 0m ? throw new InvalidOperationException(
            $"Pack line {line.Id} needs {quantity} but the allocation rows of outbound order {order.Id} hold {quantity - left}.") : picked;
    }

    /// <summary>Las entradas del ledger de esas filas, motivo <c>Pack</c>, documento <c>("Task", pack, línea)</c>. Spec serie §6.5: las series
    /// escaneadas se reparten en orden entre las entradas (una por fila que viaja), tantas como la cantidad de cada una.</summary>
    public static IReadOnlyList<LedgerEntry> EntriesOf(
        WarehouseTask task,
        WarehouseTaskLine line,
        IReadOnlyList<(Reservation Row, decimal Quantity)> rows,
        Guid? fromUnit,
        Guid? toUnit,
        DateTimeOffset occurredAt,
        IReadOnlyList<Guid>? serialUnitIds = null)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(rows);
        var owner = task.OwnerId.Value;
        var station = line.FromLocationId.Value;
        var lot = line.LotId?.Value;
        var serials = serialUnitIds ?? [];
        var offset = 0;
        var entries = new List<LedgerEntry>(rows.Count);
        foreach (var item in rows)
        {
            // La resolución ya exigió una serie por unidad: con series, cada cantidad es entera.
            var count = serials.Count == 0 ? 0 : (int)item.Quantity;
            entries.Add(new LedgerEntry(
                new StockKey(owner, station, line.RequireVariant(), lot, StockStatus.Available, fromUnit),
                new StockKey(owner, station, line.RequireVariant(), lot, StockStatus.Available, toUnit),
                item.Quantity,
                null,
                MovementReason.Pack,
                new LedgerDocument("Task", task.Id, line.Id),
                occurredAt,
                carriesReservation: item.Row.Id,
                serialUnitIds: [.. serials.Skip(offset).Take(count)]));
            offset += count;
        }

        return entries;
    }
}

/// <summary>
/// Spec T7 §5.4 paso 1: abre una placa <c>Building</c> en la estación de alguna línea abierta del <c>Pack</c> (si no, 422
/// <c>wms.task.location_invalid</c>). Sin ledger. Hecho <c>HandlingUnitOpened</c>. Ruta IK; el molde es <see cref="OperatorLineRunner.RunTaskAsync"/>.
/// </summary>
public sealed class OpenHandlingUnitHandler(
    OperatorLineRunner runner,
    IHandlingUnitRepository units,
    IWmsUnitOfWork unitOfWork,
    IClock clock,
    IValidator<OpenHandlingUnitCommand> validator)
    : ICommandHandler<OpenHandlingUnitCommand, TaskDto>
{
    public async Task<TaskDto> HandleAsync(OpenHandlingUnitCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await runner.AuthorizeAsync(command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var occurredAt = command.OccurredAt!.Value;

        return await runner.RunTaskAsync(
            new OperatorTaskRequest(command.TenantId, command.TaskId, command.LeaseToken, command.DeviceId, occurredAt, "open-box", command),
            async (context, ct) =>
            {
                var task = context.Task;
                if (task.Type != WarehouseTaskType.Pack)
                {
                    throw new TaskTransitionException(task.Status.ToString(), "open-box");
                }

                if (!task.Lines.Any(line => line.Status == TaskLineStatus.Open && line.FromLocationId.Value == command.LocationId))
                {
                    throw new WmsDomainException(
                        WmsErrorCodes.TaskLocationInvalid, "Abre la placa en la estación donde está lo que falta empacar.");
                }

                var unit = HandlingUnit.OpenBox(
                    task.TenantId, task.WarehouseId.Value, task.OwnerId.Value, command.LocationId, HandlingUnitSources.OutboundOrder,
                    task.SourceId, context.MemberId, clock.UtcNow);
                units.Add(unit);
                task.RecordBoxAction(
                    TaskEventKind.HandlingUnitOpened, context.MemberId, command.LeaseToken, command.DeviceId, unit.Id, clock.UtcNow,
                    occurredAt, context.MemberIsBusy);

                // La respuesta trae la placa nueva: el composer la lee de la base.
                await unitOfWork.FlushAsync(ct);
            },
            cancellationToken);
    }
}

/// <summary>
/// Spec T7 §5.4 paso 2: mete lo escaneado de la línea en una placa <c>Building</c> del mismo pedido y la misma estación. <b>Una</b> llamada al
/// ledger: <c>(estación, suelto) → (estación, placa)</c>, motivo <c>Pack</c>, con las asignaciones de las filas (entran a la placa, D-8).
/// La línea sigue a una fila que quede suelta. Ruta IK.
/// </summary>
public sealed class PackTaskLineHandler(
    OperatorLineRunner runner,
    IHandlingUnitRepository units,
    IOutboundOrderRepository outboundOrders,
    IOutboundReservations reservations,
    IInventoryLedger ledger,
    IClock clock,
    SerialResolver serials,
    IValidator<PackTaskLineCommand> validator)
    : ICommandHandler<PackTaskLineCommand, TaskDto>
{
    public async Task<TaskDto> HandleAsync(PackTaskLineCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await runner.AuthorizeAsync(command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var occurredAt = command.OccurredAt!.Value;

        return await runner.RunAsync(
            new OperatorLineRequest(
                command.TenantId, command.TaskId, command.LineId, command.LeaseToken, command.DeviceId, occurredAt, "pack", command,
                command.Quantity),
            (context, ct) => ApplyAsync(command, occurredAt, context, ct),
            cancellationToken);
    }

    private async Task ApplyAsync(
        PackTaskLineCommand command, DateTimeOffset occurredAt, OperatorLineContext context, CancellationToken cancellationToken)
    {
        var (task, line) = (context.Task, context.Line);
        if (task.Type != WarehouseTaskType.Pack)
        {
            throw new TaskTransitionException(task.Status.ToString(), "pack-line");
        }

        if (line.LotId is { } fixedLot && command.LotId is { } scanned && scanned != fixedLot.Value)
        {
            throw new WmsDomainException(WmsErrorCodes.TaskLotMismatch, "El lote escaneado no es el de la línea.");
        }

        var unit = await PackRules.RequireUnitAsync(units, task, command.HandlingUnitId, line.FromLocationId.Value, cancellationToken);
        unit.EnsureCanTakeForPacking();
        var order = await PackRules.RequireOrderAsync(outboundOrders, task, cancellationToken);
        task.PackLine(
            context.MemberId, command.LeaseToken, command.DeviceId, line.Id, command.Quantity, unit.Id, clock.UtcNow, occurredAt,
            context.MemberIsBusy);

        // Spec serie §6.5 (D-5): cada serie, suelta y disponible en la estación de la línea. Se escanean porque la estación es compartida.
        var serialUnitIds = await serials.ResolveAsync(
            command.TenantId,
            new StockKey(task.OwnerId.Value, line.FromLocationId.Value, line.RequireVariant(), line.LotId?.Value, StockStatus.Available),
            command.Quantity,
            command.Serials,
            cancellationToken);
        var rows = await PackRules.RowsAsync(reservations, order, line, null, command.Quantity, cancellationToken);
        var posting = await ledger.PostAsync(
            new LedgerBatch(
                command.TenantId,
                Guid.CreateVersion7(),
                context.OperationKey,
                new LedgerActor(context.MemberId, LedgerActorType.Human, command.DeviceId.Trim()),
                PackRules.EntriesOf(task, line, rows, null, unit.Id, occurredAt, serialUnitIds)),
            cancellationToken);

        // La línea sigue a lo que quedó suelto: el resto de la última fila (si viajó a medias) o la siguiente que no se movió.
        if (line.Status == TaskLineStatus.Open)
        {
            var last = rows[^1].Row;
            var anchor = posting.ReservationRests?.GetValueOrDefault(last.Id) is { } rest && rest != Guid.Empty
                ? rest
                : await NextLooseRowAsync(order, line, rows.Select(item => item.Row.Id).ToHashSet(), cancellationToken);
            if (anchor is { } next && next != line.ReservationId)
            {
                task.FollowReservationRest(line.Id, next);
            }
        }
    }

    private async Task<Guid?> NextLooseRowAsync(
        OutboundOrder order, WarehouseTaskLine line, HashSet<Guid> moved, CancellationToken cancellationToken) =>
        (await reservations.ListOpenLocatedAsync(order.TenantId, order.OrderId, cancellationToken))
            .Where(row => !moved.Contains(row.Id)
                && row.LocationId == line.FromLocationId.Value
                && row.HandlingUnitId is null
                && row.VariantId == line.VariantId
                && row.LotId == line.LotId)
            .OrderBy(row => row.Id)
            .Select(row => (Guid?)row.Id)
            .FirstOrDefault();
}

/// <summary>
/// Spec T7 §5.4 paso 3: el error de dedo antes de cerrar la placa. Sólo de una placa <c>Building</c> y no más de lo que la línea tiene en ella
/// (filas de la variante y el lote de la línea en esa placa; si no, 422 <c>wms.task.quantity_exceeds_remaining</c>). Ledger inverso, con las
/// asignaciones; la línea vuelve a <c>Open</c> y sigue a la fila que volvió suelta. Ruta IK.
/// </summary>
public sealed class UnpackTaskLineHandler(
    OperatorLineRunner runner,
    IHandlingUnitRepository units,
    IOutboundOrderRepository outboundOrders,
    IOutboundReservations reservations,
    IInventoryLedger ledger,
    IClock clock,
    SerialResolver serials,
    IValidator<UnpackTaskLineCommand> validator)
    : ICommandHandler<UnpackTaskLineCommand, TaskDto>
{
    public async Task<TaskDto> HandleAsync(UnpackTaskLineCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await runner.AuthorizeAsync(command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var occurredAt = command.OccurredAt!.Value;

        return await runner.RunAsync(
            new OperatorLineRequest(
                command.TenantId, command.TaskId, command.LineId, command.LeaseToken, command.DeviceId, occurredAt, "unpack", command,
                command.Quantity),
            (context, ct) => ApplyAsync(command, occurredAt, context, ct),
            cancellationToken);
    }

    private async Task ApplyAsync(
        UnpackTaskLineCommand command, DateTimeOffset occurredAt, OperatorLineContext context, CancellationToken cancellationToken)
    {
        var (task, line) = (context.Task, context.Line);
        if (task.Type != WarehouseTaskType.Pack)
        {
            throw new TaskTransitionException(task.Status.ToString(), "unpack-line");
        }

        var unit = await PackRules.RequireUnitAsync(units, task, command.HandlingUnitId, line.FromLocationId.Value, cancellationToken);
        unit.EnsureCanTakeForPacking();
        var order = await PackRules.RequireOrderAsync(outboundOrders, task, cancellationToken);
        var inUnit = (await reservations.ListOpenLocatedAsync(order.TenantId, order.OrderId, cancellationToken))
            .Where(row => row.LocationId == line.FromLocationId.Value
                && row.HandlingUnitId == unit.Id
                && row.VariantId == line.VariantId
                && row.LotId == line.LotId)
            .Sum(row => row.Quantity);
        if (command.Quantity > inUnit)
        {
            throw new WmsDomainException(
                WmsErrorCodes.TaskQuantityExceedsRemaining, "No puedes sacar más de lo que esta línea metió en la placa.");
        }

        task.UnpackLine(
            context.MemberId, command.LeaseToken, command.DeviceId, line.Id, command.Quantity, unit.Id, clock.UtcNow, occurredAt,
            context.MemberIsBusy);

        // Spec serie §6.5: cada serie, dentro de esa placa.
        var serialUnitIds = await serials.ResolveAsync(
            command.TenantId,
            new StockKey(task.OwnerId.Value, line.FromLocationId.Value, line.RequireVariant(), line.LotId?.Value, StockStatus.Available, unit.Id),
            command.Quantity,
            command.Serials,
            cancellationToken);
        var rows = await PackRules.RowsAsync(reservations, order, line, unit.Id, command.Quantity, cancellationToken);
        await ledger.PostAsync(
            new LedgerBatch(
                command.TenantId,
                Guid.CreateVersion7(),
                context.OperationKey,
                new LedgerActor(context.MemberId, LedgerActorType.Human, command.DeviceId.Trim()),
                PackRules.EntriesOf(task, line, rows, unit.Id, null, occurredAt, serialUnitIds)),
            cancellationToken);

        // Las filas que viajaron conservan su id y ahora están sueltas. Si el ancla de la línea sigue dentro de una placa, la línea pasa a la
        // primera fila que volvió.
        var moved = rows.Select(item => item.Row.Id).ToHashSet();
        if (line.ReservationId is { } current && !moved.Contains(current) && await IsInAUnitAsync(order, current, cancellationToken))
        {
            task.FollowReservationRest(line.Id, rows[0].Row.Id);
        }
    }

    private async Task<bool> IsInAUnitAsync(OutboundOrder order, Guid reservationId, CancellationToken cancellationToken) =>
        (await reservations.GetManyAsync(order.TenantId, [reservationId], cancellationToken)).GetValueOrDefault(reservationId) is not { } row
        || row.HandlingUnitId is not null
        || row.Status != ReservationStatus.Open;
}

/// <summary>
/// Spec T7 §5.4 paso 4: «Cerrar caja». Una placa <c>Building</c> del <c>Pack</c> con saldo queda <c>Active</c>; vacía, <c>Closed</c>. La respuesta
/// trae la placa con su código; la etiqueta sale por <c>POST /handling-units/labels</c>. Hecho <c>HandlingUnitClosed</c>. Ruta IK.
/// </summary>
public sealed class CloseHandlingUnitHandler(
    OperatorLineRunner runner,
    IHandlingUnitRepository units,
    IWmsUnitOfWork unitOfWork,
    IClock clock,
    IValidator<CloseHandlingUnitCommand> validator)
    : ICommandHandler<CloseHandlingUnitCommand, TaskDto>
{
    public async Task<TaskDto> HandleAsync(CloseHandlingUnitCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await runner.AuthorizeAsync(command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var occurredAt = command.OccurredAt!.Value;

        return await runner.RunTaskAsync(
            new OperatorTaskRequest(command.TenantId, command.TaskId, command.LeaseToken, command.DeviceId, occurredAt, "close-box", command),
            async (context, ct) =>
            {
                var task = context.Task;
                if (task.Type != WarehouseTaskType.Pack)
                {
                    throw new TaskTransitionException(task.Status.ToString(), "close-box");
                }

                if (!await units.LockAsync(task.TenantId, command.HandlingUnitId, ct)
                    || await units.GetAsync(task.TenantId, command.HandlingUnitId, ct) is not { } unit
                    || unit.SourceType != HandlingUnitSources.OutboundOrder
                    || unit.SourceId != task.SourceId)
                {
                    throw new WmsDomainException(WmsErrorCodes.HandlingUnitInvalid, "Esa placa no es de este pedido.");
                }

                var hasStock = (await units.ListContentsAsync(task.TenantId, [unit.Id], ct)).Count > 0;
                unit.CloseBox(hasStock, clock.UtcNow);
                task.RecordBoxAction(
                    TaskEventKind.HandlingUnitClosed, context.MemberId, command.LeaseToken, command.DeviceId, unit.Id, clock.UtcNow,
                    occurredAt, context.MemberIsBusy);

                // La respuesta trae la placa con su estado nuevo: el composer la lee de la base.
                await unitOfWork.FlushAsync(ct);
            },
            cancellationToken);
    }
}
