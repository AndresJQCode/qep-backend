using System.Diagnostics.CodeAnalysis;
using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>Spec T7 §6.1: el despacho. Ruta SK: la clave es <c>outbound-order:{id}:dispatch:{version}</c> y el header se ignora.</summary>
public sealed record DispatchOutboundOrderRequest(
    long Version,
    IReadOnlyList<Guid>? HandlingUnitIds,
    string? CarrierName,
    string? TrackingNumber,
    DateTimeOffset? OccurredAt,
    string? DeviceId) : IVersionedRequest;

public sealed record DispatchOutboundOrderCommand(
    Guid TenantId,
    Guid OutboundOrderId,
    long Version,
    IReadOnlyList<Guid> HandlingUnitIds,
    string? CarrierName,
    string? TrackingNumber,
    DateTimeOffset? OccurredAt,
    string? DeviceId) : ICommand<OutboundOrderDto>
{
    public static DispatchOutboundOrderCommand From(Guid tenantId, Guid id, DispatchOutboundOrderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(
            tenantId, id, request.Version, request.HandlingUnitIds ?? [], request.CarrierName, request.TrackingNumber, request.OccurredAt,
            string.IsNullOrWhiteSpace(request.DeviceId) ? null : request.DeviceId);
    }
}

public sealed class DispatchOutboundOrderValidator : AbstractValidator<DispatchOutboundOrderCommand>
{
    public const int MaxHandlingUnits = 100;

    public DispatchOutboundOrderValidator()
    {
        RuleFor(command => command.Version).GreaterThanOrEqualTo(0);
        RuleFor(command => command.HandlingUnitIds)
            .Must(ids => ids.Count is >= 1 and <= MaxHandlingUnits)
            .WithMessage($"Escanea entre 1 y {MaxHandlingUnits} placas.")
            .Must(ids => ids.Distinct().Count() == ids.Count)
            .WithMessage("Hay placas repetidas.");
        RuleFor(command => command.CarrierName)
            .Must(name => name is null || name.Trim().Length <= OutboundOrder.CarrierNameMaxLength)
            .WithMessage($"La transportadora tiene máximo {OutboundOrder.CarrierNameMaxLength} caracteres.")
            .MustNotHaveNullCharacter("La transportadora");
        RuleFor(command => command.TrackingNumber)
            .Must(number => number is null || number.Trim().Length <= OutboundOrder.TrackingNumberMaxLength)
            .WithMessage($"La guía tiene máximo {OutboundOrder.TrackingNumberMaxLength} caracteres.")
            .MustNotHaveNullCharacter("La guía");
        RuleFor(command => command.OccurredAt).NotNull();
        RuleFor(command => command.DeviceId!).MustBeADeviceId().When(command => command.DeviceId is not null);
    }
}

/// <summary>422 <c>wms.outbound.dispatch_mismatch</c> (spec T7 §5.8): las placas escaneadas no son exactamente las <c>Active</c> del pedido.
/// <c>missing</c> son las del pedido que no vinieron; <c>extra</c>, las que vinieron y no son suyas.</summary>
public sealed class OutboundDispatchMismatchException(IReadOnlyList<Guid> missing, IReadOnlyList<Guid> extra)
    : DomainException(WmsErrorCodes.OutboundDispatchMismatch, "Las placas escaneadas no son las del pedido: revisa las que faltan o sobran."),
      IHasProblemExtensions
{
    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } = new Dictionary<string, object?>
    {
        ["missing"] = missing,
        ["extra"] = extra,
    };
}

/// <summary>
/// <c>wms.shipment.dispatched.v1</c> (spec T7 §5.8): el pedido salió de la bodega. Sin consumidor en T7 (D-14). camelCase por nombre de parámetro,
/// como <see cref="OutboundPackedEvent"/>.
/// </summary>
[SuppressMessage("Naming", "CA1709:Identifiers should be cased correctly", Justification = "El payload del outbox va en camelCase por nombre de parámetro.")]
[SuppressMessage("Style", "IDE1006:Naming Styles", Justification = "El payload del outbox va en camelCase por nombre de parámetro.")]
public sealed record ShipmentDispatchedEvent(
    Guid tenantId,
    Guid outboundOrderId,
    Guid orderId,
    Guid warehouseId,
    DateTimeOffset dispatchedAt,
    Guid dispatchedBy,
    int handlingUnitCount,
    string? carrierName,
    string? trackingNumber,
    bool partial)
{
    public const string EventName = "wms.shipment.dispatched.v1";
}

/// <summary>
/// Spec T7 §5.8 (D-3, D-11, D-14): despacha un pedido <c>Packed</c> o <c>Staged</c> con todas sus placas <c>Active</c>. Orden: permiso → validación →
/// candado del documento → pedido → versión → <c>Stage</c> abierto (se cancela por el sistema: D-11, despachar desde la estación) → placas
/// escaneadas = placas del pedido → placas <c>FOR UPDATE</c> por id → <b>una</b> llamada al ledger: por cada fila de asignación de cada placa,
/// <c>(ubicación, placa) → (CUSTOMER, suelto)</c>, motivo <c>Ship</c>, documento <c>("OutboundOrder", id, línea)</c> (no <c>Order</c>: conserva
/// el freno de saldo negativo y no se confunde con el inventario básico) y el <c>ReservationShift</c> negativo de la fila en la misma clave →
/// reservas <c>Consumed</c> → placas <c>Closed</c> → pedido <c>Shipped</c> → evento, auditoría y recibo SK.
/// </summary>
public sealed class DispatchOutboundOrderHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWmsUnitOfWork unitOfWork,
    IdempotencyScope scope,
    IOperationReceipts receipts,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    WmsCaller caller,
    IOutboundOrderRepository outboundOrders,
    IOutboundReservations reservations,
    IHandlingUnitRepository units,
    IWarehouseTaskRepository tasks,
    IWarehouseRepository warehouses,
    IInventoryLedger ledger,
    IWmsEventPublisher events,
    TaskClosedNotifier closed,
    OutboundOrderComposer composer,
    IValidator<DispatchOutboundOrderCommand> validator)
    : ICommandHandler<DispatchOutboundOrderCommand, OutboundOrderDto>
{
    private const string StageCancelledReason = "Pedido despachado";

    public async Task<OutboundOrderDto> HandleAsync(DispatchOutboundOrderCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.ShipmentDispatch, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var key = scope.Key ?? throw new InvalidOperationException("Dispatching an outbound order must run behind the server idempotency key.");
        var occurredAt = command.OccurredAt!.Value;

        var orderId = await outboundOrders.FindSourceOrderIdAsync(command.TenantId, command.OutboundOrderId, cancellationToken)
            ?? throw WmsNotFound.OutboundOrder(command.OutboundOrderId);
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockAsync($"inventory-document:{InventoryDocumentTypes.Order}:{orderId:N}", cancellationToken);

        var order = await outboundOrders.GetAsync(command.TenantId, command.OutboundOrderId, cancellationToken)
            ?? throw WmsNotFound.OutboundOrder(command.OutboundOrderId);
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.ShipmentDispatch, order.OwnerId, order.WarehouseId, cancellationToken);
        if (order.Status is not (OutboundOrderStatus.Packed or OutboundOrderStatus.Staged))
        {
            throw new OutboundTransitionException(order.Status.ToString(), nameof(OutboundAction.Dispatch));
        }

        WmsVersions.Ensure(order.Version, command.Version);
        var now = clock.UtcNow;
        var actor = await caller.RequireAsync(command.TenantId, cancellationToken);
        await CancelOpenStageAsync(order, actor, now, cancellationToken);

        var boxes = (await units.ListBySourceAsync(order.TenantId, HandlingUnitSources.OutboundOrder, order.Id, cancellationToken))
            .Where(unit => unit.Status == HandlingUnitStatus.Active)
            .Select(unit => unit.Id)
            .ToHashSet();
        var scanned = command.HandlingUnitIds.ToHashSet();
        var missing = boxes.Where(id => !scanned.Contains(id)).Order().ToList();
        var extra = command.HandlingUnitIds.Where(id => !boxes.Contains(id)).ToList();
        if (missing.Count > 0 || extra.Count > 0)
        {
            throw new OutboundDispatchMismatchException(missing, extra);
        }

        var locked = new List<HandlingUnit>();
        foreach (var id in boxes.Order())
        {
            if (!await units.LockAsync(order.TenantId, id, cancellationToken)
                || await units.GetAsync(order.TenantId, id, cancellationToken) is not { } unit)
            {
                throw new InvalidOperationException($"The handling unit {id} of outbound order {order.Id} vanished under the document lock.");
            }

            locked.Add(unit);
        }

        var customer = await warehouses.GetVirtualLocationAsync(
                order.TenantId, new WarehouseId(order.WarehouseId), LocationRole.Customer, cancellationToken)
            ?? throw new InvalidOperationException($"Warehouse '{order.WarehouseId}' has no CUSTOMER location.");
        var rows = (await reservations.ListOpenLocatedAsync(order.TenantId, order.OrderId, cancellationToken))
            .Where(row => row.HandlingUnitId is { } unitId && boxes.Contains(unitId))
            .OrderBy(row => row.HandlingUnitId)
            .ThenBy(row => row.Id)
            .ToList();
        // Revisión final T7 G1/M2: una placa sólo se cierra en cero. Si alguna tiene algo que no es del pedido (lo que un Adjust soltó y su Putaway de
        // devolución no sacó), despachar la cerraría con saldo: no se despacha, antes de mover nada ni publicar el evento. finish ya lo impide
        // (PackFinishState.StockSettled); esto es el freno por si algo llega igual. Responde la transición inválida (código existente).
        var contents = await units.ListContentsAsync(order.TenantId, boxes, cancellationToken);
        if (contents.GroupBy(content => content.HandlingUnitId)
            .Any(box => box.Sum(content => content.Quantity) != rows.Where(row => row.HandlingUnitId == box.Key).Sum(row => row.Quantity)))
        {
            throw new OutboundTransitionException(order.Status.ToString(), nameof(OutboundAction.Dispatch));
        }

        var lineOf = order.Lines.ToDictionary(line => line.OrderLineId, line => line.Id);
        var entries = new List<LedgerEntry>();
        var shifts = new Dictionary<StockKey, decimal>();
        foreach (var row in rows)
        {
            var from = new StockKey(
                row.OwnerId, row.LocationId!.Value, row.VariantId, row.LotId?.Value, StockStatus.Available, row.HandlingUnitId);
            entries.Add(new LedgerEntry(
                from,
                new StockKey(row.OwnerId, customer.Id.Value, row.VariantId, row.LotId?.Value, StockStatus.Available),
                row.Quantity,
                null,
                MovementReason.Ship,
                new LedgerDocument(
                    InventoryDocumentTypes.OutboundOrder,
                    order.Id,
                    row.DemandLineId is { } demandLine && lineOf.TryGetValue(demandLine, out var lineId) ? lineId : null),
                occurredAt));
            shifts[from] = shifts.GetValueOrDefault(from) - row.Quantity;
            row.Consume();
        }

        if (entries.Count > 0)
        {
            await ledger.PostAsync(
                new LedgerBatch(
                    order.TenantId,
                    Guid.CreateVersion7(),
                    key,
                    new LedgerActor(actor, LedgerActorType.Human, command.DeviceId?.Trim()),
                    entries,
                    [.. shifts.Select(pair => new ReservationShift(pair.Key, pair.Value))]),
                cancellationToken);
        }

        foreach (var unit in locked)
        {
            unit.CloseWhenEmpty(now);
        }

        order.MarkShipped(actor, command.CarrierName, command.TrackingNumber, now);
        events.PublishShipmentDispatched(
            new ShipmentDispatchedEvent(
                order.TenantId, order.Id, order.OrderId, order.WarehouseId, now, actor, locked.Count, order.CarrierName, order.TrackingNumber,
                order.Partial),
            now);
        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            OutboundDispatched,
            Resources.OutboundOrder,
            order.Id.ToString(),
            new Dictionary<string, string?>
            {
                ["orderNumber"] = order.OrderNumber,
                ["handlingUnitCount"] = locked.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["trackingNumber"] = order.TrackingNumber,
            },
            now);

        await unitOfWork.FlushAsync(cancellationToken);
        var dto = await composer.ComposeAsync(order, cancellationToken);
        receipts.Record(dto);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return dto;
    }

    // D-11: despachar desde la estación cancela el Stage abierto en la misma transacción; sus líneas sin confirmar quedan Cancelled, sin stock
    // movido. Bloquea la fila antes que las placas y los saldos (§7).
    private async Task CancelOpenStageAsync(OutboundOrder order, Guid actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        foreach (var taskId in await tasks.ListOpenIdsBySourceAsync(order.TenantId, TaskSourceType.OutboundOrder, order.Id, cancellationToken))
        {
            if (!await tasks.LockAsync(order.TenantId, taskId, cancellationToken)
                || await tasks.GetAsync(order.TenantId, taskId, cancellationToken) is not { Type: WarehouseTaskType.Stage } stage
                || stage.Status is WarehouseTaskStatus.Done or WarehouseTaskStatus.Cancelled)
            {
                continue;
            }

            var before = stage.Status;
            stage.Cancel(StageCancelledReason, Guid.Empty, now);
            await closed.NotifyIfClosedAsync(before, new TaskClosed(stage, actor, null, now, now), cancellationToken);
        }
    }
}
