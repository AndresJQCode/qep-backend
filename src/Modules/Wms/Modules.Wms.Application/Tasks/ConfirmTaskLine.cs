using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

public sealed record ConfirmTaskLineCommand(
    Guid TenantId,
    Guid TaskId,
    Guid LineId,
    Guid LeaseToken,
    Guid FromLocationId,
    Guid ToLocationId,
    Guid? LotId,
    decimal Quantity,
    string? OverrideReason,
    DateTimeOffset? OccurredAt,
    string DeviceId,
    IReadOnlyList<string>? Serials = null) : ICommand<TaskDto>
{
    public static ConfirmTaskLineCommand From(Guid tenantId, Guid taskId, Guid lineId, ConfirmTaskLineRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new(
            tenantId,
            taskId,
            lineId,
            request.LeaseToken,
            request.FromLocationId,
            request.ToLocationId,
            request.LotId,
            request.Quantity,
            // Los textos van recortados como los mide el validador: la novedad SyncConflict guarda el comando entero.
            request.OverrideReason?.Trim(),
            request.OccurredAt,
            request.DeviceId?.Trim() ?? string.Empty,
            request.Serials.Trimmed());
    }
}

/// <summary>La ventana y el piso de <c>OccurredAt</c> no se miran aquí: los aplican la tarea y el ledger, con el código del ledger.</summary>
public sealed class ConfirmTaskLineValidator : AbstractValidator<ConfirmTaskLineCommand>
{
    public const int OverrideReasonMaxLength = 200;

    public ConfirmTaskLineValidator()
    {
        RuleFor(command => command.DeviceId).MustBeADeviceId();
        RuleFor(command => command.Quantity).GreaterThan(0m).FitsQuantityColumn();
        RuleFor(command => command.OverrideReason)
            .Must(reason => reason is null || reason.Trim().Length <= OverrideReasonMaxLength)
            .WithMessage($"The override reason has at most {OverrideReasonMaxLength} characters.")
            .Must(TextRules.HasNoNullCharacter)
            .WithMessage("El motivo del cambio tiene un carácter no válido.");
        RuleFor(command => command.OccurredAt).NotNull();
        RuleFor(command => command.Serials).MustBeSerials();
    }
}

/// <summary>
/// Confirma parte o todo de una línea y mueve el stock (spec 2026-11-26 §6.8 y §7.9). Es el único camino por el que una tarea escribe
/// al ledger, con una sola llamada por transacción. Ruta IK. Orden de bloqueos: el operario, la tarea y, dentro del ledger, los saldos.
/// El molde común (clave, transacción, locks, lease, cierre, recibo) vive en <see cref="OperatorLineRunner"/>.
/// </summary>
public sealed class ConfirmTaskLineHandler(
    OperatorLineRunner runner,
    IWarehouseRepository warehouses,
    IInventoryLedger ledger,
    IClock clock,
    PutawaySuggester suggester,
    IHandlingUnitRepository units,
    IOutboundOrderRepository outboundOrders,
    IOutboundReservations reservations,
    HandlingUnitPutawayMover mover,
    SerialResolver serials,
    IValidator<ConfirmTaskLineCommand> validator)
    : ICommandHandler<ConfirmTaskLineCommand, TaskDto>
{
    public async Task<TaskDto> HandleAsync(ConfirmTaskLineCommand command, CancellationToken cancellationToken)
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
                "confirm",
                command,
                command.Quantity),
            (context, ct) => ApplyAsync(command, occurredAt, context, ct),
            cancellationToken);
    }

    private async Task ApplyAsync(
        ConfirmTaskLineCommand command, DateTimeOffset occurredAt, OperatorLineContext context, CancellationToken cancellationToken)
    {
        var (task, line, member) = (context.Task, context.Line, context.MemberId);

        // Una línea de conteo no se confirma, y una de dos pasos (T6, V-17) toma y entrega: el operario recibe la transición inválida y no
        // un location_mismatch confuso.
        // T7 §6.2 (plan V-8): un Pack se empaca con pack; su línea tiene la estación como origen y destino.
        if (TaskTypePolicy.ConfirmsByCount(task.Type) || TaskTypePolicy.IsTwoStep(task.Type) || task.Type == WarehouseTaskType.Pack)
        {
            throw new TaskTransitionException(task.Status.ToString(), "confirm-line");
        }

        // T7 §5.7 (plan V-7): la línea de un Stage no tiene destino planeado; el carril se escoge al confirmar y no es un «override».
        if (task.Type == WarehouseTaskType.Stage)
        {
            await StageAsync(command, occurredAt, context, cancellationToken);
            return;
        }

        // T4b §5.4: la línea de un Putaway de placa lleva la placa entera al bin.
        if (task.Type == WarehouseTaskType.Putaway && line.IsHandlingUnitLine)
        {
            await PutawayHandlingUnitAsync(command, occurredAt, context, cancellationToken);
            return;
        }

        var (to, overrideReason) = await ResolveDestinationAsync(task, line, command, cancellationToken);
        if (line.LotId is { } planned && command.LotId != planned.Value)
        {
            throw new WmsDomainException(WmsErrorCodes.TaskLotMismatch, "El lote escaneado no es el de la línea.");
        }

        var lot = line.LotId?.Value ?? command.LotId;
        task.ConfirmLine(
            member, command.LeaseToken, command.DeviceId, line.Id, command.Quantity, clock.UtcNow, occurredAt, context.MemberIsBusy);

        var owner = task.OwnerId.Value;
        // T7 §5.11: la línea de un Putaway de devolución sale de su placa de origen y llega suelta (la placa se rompe).
        var from = new StockKey(owner, line.FromLocationId.Value, line.RequireVariant(), lot, line.StockStatus, line.HandlingUnitId);
        // Spec serie §6.2: las series escaneadas, una por unidad, desde el origen de la línea (obligatorias en una variante por serie). La línea
        // que sale de una placa (la devolución de un pedido cancelado, §6.6) no las pide: sin series, el ledger le da todas las de la placa en
        // esa clave (§5.4), y si la cantidad no las cubre todas responde wms.serial.required (quien mueve una parte escanea).
        IReadOnlyList<Guid> serialUnitIds = line.HandlingUnitId is not null && command.Serials is not { Count: > 0 }
            ? []
            : await serials.ResolveAsync(command.TenantId, from, command.Quantity, command.Serials, cancellationToken);
        var entry = new LedgerEntry(
            from,
            new StockKey(owner, to, line.RequireVariant(), lot, await ExchangeRules.DestinationStatusAsync(warehouses, task, line, to, cancellationToken)),
            command.Quantity,
            null,
            TaskTypePolicy.MovementReasonOf(task.Type),
            new LedgerDocument("Task", task.Id, line.Id),
            occurredAt,
            overrideReason: overrideReason,
            // Un reabastecimiento lleva la asignación con la mercancía: del bin de reserva al de picking en una sola llamada (spec T5 §5.5). La
            // línea «traer» de una Exchange (T7 §5.10) también: lleva la asignación de A del bin del pick a la estación. Y un CrossDock (T8 §5.4): del
            // muelle a la estación.
            carriesReservation: task.Type is WarehouseTaskType.Replenish or WarehouseTaskType.Exchange or WarehouseTaskType.CrossDock
                ? line.ReservationId
                : null,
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

        // «El resto sigue con nueva sugerencia» (spec T4 §5.3 y diseño general §7.2): tras una confirmación parcial de un almacenamiento
        // dirigido, la ocupación cambió. Va después de la llamada al ledger, que es lo último que bloquea; leer no bloquea.
        if (task.Type == WarehouseTaskType.Putaway && line.Status == TaskLineStatus.Open)
        {
            await suggester.SuggestLineAsync(task, line, new HashSet<LocationId>(), cancellationToken);
        }
    }

    /// <summary>
    /// T7 §5.7: lleva la placa entera de la línea a un carril. El destino es una ubicación de la bodega, física, <c>Active</c> y de rol
    /// <c>Shipping</c> (si no, 422 <c>wms.task.location_invalid</c>); la cantidad es 1 (una placa). Placa <c>FOR UPDATE</c> → <c>MoveTo</c> → una
    /// llamada al ledger con una entrada por fila de asignación dentro de la placa, <c>(estación, placa) → (carril, placa)</c>, motivo
    /// <c>Stage</c>, cada fila viajando con su mercancía (lo que no tuviera fila viaja sin reserva).
    /// </summary>
    private async Task StageAsync(
        ConfirmTaskLineCommand command, DateTimeOffset occurredAt, OperatorLineContext context, CancellationToken cancellationToken)
    {
        var (task, line, member) = (context.Task, context.Line, context.MemberId);
        if (command.FromLocationId != line.FromLocationId.Value)
        {
            throw Mismatch("El origen escaneado no es el de la línea.");
        }

        var warehouse = await warehouses.GetAsync(command.TenantId, task.WarehouseId, cancellationToken)
            ?? throw WmsNotFound.Warehouse(task.WarehouseId.Value);
        var lane = warehouse.FindLocation(new LocationId(command.ToLocationId));
        if (lane is null || lane.IsVirtual || lane.Status != LocationStatus.Active || lane.Role != LocationRole.Shipping)
        {
            throw new WmsDomainException(
                WmsErrorCodes.TaskLocationInvalid, "Ese destino no sirve: escanea un carril de despacho activo de la bodega.");
        }

        var unitId = line.HandlingUnitId ?? throw new InvalidOperationException($"Stage line {line.Id} has no handling unit.");
        if (!await units.LockAsync(task.TenantId, unitId, cancellationToken)
            || await units.GetAsync(task.TenantId, unitId, cancellationToken) is not { } unit)
        {
            throw new InvalidOperationException($"The handling unit {unitId} of stage line {line.Id} does not exist.");
        }

        task.ConfirmLine(member, command.LeaseToken, command.DeviceId, line.Id, command.Quantity, clock.UtcNow, occurredAt, context.MemberIsBusy);
        var from = unit.CurrentLocationId;
        unit.MoveTo(lane.Id.Value);

        var order = task.SourceId is { } outboundOrderId
            ? await outboundOrders.FindUntrackedAsync(task.TenantId, outboundOrderId, cancellationToken)
            : null;
        var rows = order is null
            ? []
            : (await reservations.ListOpenLocatedAsync(task.TenantId, order.OrderId, cancellationToken))
                .Where(row => row.HandlingUnitId == unitId)
                .ToList();
        var contents = await units.ListContentsAsync(task.TenantId, [unitId], cancellationToken);
        var owner = task.OwnerId.Value;
        var document = new LedgerDocument("Task", task.Id, line.Id);
        var reason = TaskTypePolicy.MovementReasonOf(task.Type);
        var entries = new List<LedgerEntry>();
        foreach (var content in contents)
        {
            var key = (content.VariantId, content.LotId);
            var carried = rows.Where(row => row.VariantId == key.VariantId && row.LotId?.Value == key.LotId).ToList();
            foreach (var row in carried)
            {
                entries.Add(new LedgerEntry(
                    new StockKey(owner, from, content.VariantId, content.LotId, StockStatus.Available, unitId),
                    new StockKey(owner, lane.Id.Value, content.VariantId, content.LotId, StockStatus.Available, unitId),
                    row.Quantity, null, reason, document, occurredAt, carriesReservation: row.Id));
            }

            var free = content.Quantity - carried.Sum(row => row.Quantity);
            if (free > 0m)
            {
                entries.Add(new LedgerEntry(
                    new StockKey(owner, from, content.VariantId, content.LotId, StockStatus.Available, unitId),
                    new StockKey(owner, lane.Id.Value, content.VariantId, content.LotId, StockStatus.Available, unitId),
                    free, null, reason, document, occurredAt));
            }
        }

        if (entries.Count == 0)
        {
            return;
        }

        await ledger.PostAsync(
            new LedgerBatch(
                command.TenantId,
                Guid.CreateVersion7(),
                context.OperationKey,
                new LedgerActor(member, LedgerActorType.Human, command.DeviceId.Trim()),
                entries),
            cancellationToken);
    }

    /// <summary>
    /// T4b §5.4 (D-1 opción C): la placa entera del muelle a un bin. El destino se resuelve como en T4 (una sugerida sin motivo; otra con motivo,
    /// física, de la bodega, que admita almacenamiento y distinta del muelle); la cantidad es 1 (una placa) y no lleva lote. Placa
    /// <c>FOR UPDATE</c> y comprobación de lista antes de los saldos (<see cref="HandlingUnitPutawayMover"/>), y una sola llamada al ledger que la
    /// desarma en el bin.
    /// </summary>
    private async Task PutawayHandlingUnitAsync(
        ConfirmTaskLineCommand command, DateTimeOffset occurredAt, OperatorLineContext context, CancellationToken cancellationToken)
    {
        var (task, line, member) = (context.Task, context.Line, context.MemberId);
        var (to, overrideReason) = await ResolveDestinationAsync(task, line, command, cancellationToken);
        if (command.Quantity != line.QuantityPlanned)
        {
            throw new WmsDomainException(WmsErrorCodes.TaskLineInvalid, "Una placa se confirma entera: la cantidad es 1.");
        }

        if (command.LotId is not null)
        {
            throw new WmsDomainException(WmsErrorCodes.TaskLotMismatch, "La línea de una placa no lleva lote: se mueve todo lo que tiene.");
        }

        var unitId = line.HandlingUnitId ?? throw new InvalidOperationException($"Handling unit putaway line {line.Id} has no handling unit.");
        var locked = await mover.LockReadyAsync(task.TenantId, unitId, line.FromLocationId.Value, cancellationToken);
        task.ConfirmLine(member, command.LeaseToken, command.DeviceId, line.Id, command.Quantity, clock.UtcNow, occurredAt, context.MemberIsBusy);
        await mover.MoveToBinAsync(
            command.TenantId,
            task.OwnerId.Value,
            locked,
            to,
            new LedgerDocument("Task", task.Id, line.Id),
            overrideReason,
            occurredAt,
            new LedgerActor(member, LedgerActorType.Human, command.DeviceId.Trim()),
            context.OperationKey,
            cancellationToken);
    }

    // El origen es siempre el planeado. Otro destino exige motivo, un tipo que lo admita y una ubicación física de la bodega que
    // admita almacenamiento. Escanear una ubicación sugerida (la planeada o una de las alternativas de un Putaway) no pide motivo.
    private async Task<(Guid To, string? OverrideReason)> ResolveDestinationAsync(
        WarehouseTask task, WarehouseTaskLine line, ConfirmTaskLineCommand command, CancellationToken cancellationToken)
    {
        if (command.FromLocationId != line.FromLocationId.Value)
        {
            throw Mismatch("El origen escaneado no es el de la línea.");
        }

        // T8 §5.4: la línea de un CrossDock no tiene destino planeado; la estación se escoge al confirmar y no es un «override».
        if (task.Type == WarehouseTaskType.CrossDock)
        {
            return (await RequireStationAsync(task, command.ToLocationId, cancellationToken), null);
        }

        if (line.IsSuggested(new LocationId(command.ToLocationId)))
        {
            return (command.ToLocationId, null);
        }

        var reason = string.IsNullOrWhiteSpace(command.OverrideReason) ? null : command.OverrideReason.Trim();
        if (reason is null || !TaskTypePolicy.AllowsDestinationOverride(task.Type))
        {
            throw Mismatch("El destino escaneado no es el de la línea. Para usar otro, escribe el motivo.");
        }

        var warehouse = await warehouses.GetAsync(command.TenantId, task.WarehouseId, cancellationToken)
            ?? throw WmsNotFound.Warehouse(task.WarehouseId.Value);
        var destination = warehouse.FindLocation(new LocationId(command.ToLocationId));
        if (destination is null || destination.IsVirtual || !destination.AllowsStorage || destination.Id == line.FromLocationId)
        {
            throw new WmsDomainException(
                WmsErrorCodes.TaskLocationInvalid,
                "Ese destino no sirve: tiene que ser otra ubicación física de la bodega que admita almacenamiento.");
        }

        return (command.ToLocationId, reason);
    }

    private async Task<Guid> RequireStationAsync(WarehouseTask task, Guid locationId, CancellationToken cancellationToken)
    {
        var warehouse = await warehouses.GetAsync(task.TenantId, task.WarehouseId, cancellationToken)
            ?? throw WmsNotFound.Warehouse(task.WarehouseId.Value);
        return warehouse.IsPackingStation(new LocationId(locationId))
            ? locationId
            : throw new WmsDomainException(
                WmsErrorCodes.TaskLocationInvalid, "Ese destino no sirve: escanea una estación de empaque activa de la bodega.");
    }

    private static WmsDomainException Mismatch(string message) => new(WmsErrorCodes.TaskLocationMismatch, message);
}
