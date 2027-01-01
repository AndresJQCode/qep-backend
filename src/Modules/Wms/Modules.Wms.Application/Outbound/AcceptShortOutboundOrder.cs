using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>Spec T7 §6.1: renunciar a lo que falta de un pedido corto. <c>Note</c> es obligatoria (por qué se despacha con menos).</summary>
public sealed record AcceptShortOutboundOrderRequest(long Version, string? Note);

public sealed record AcceptShortOutboundOrderCommand(Guid TenantId, Guid OutboundOrderId, long Version, string Note) : ICommand<OutboundOrderDto>
{
    public static AcceptShortOutboundOrderCommand From(Guid tenantId, Guid id, AcceptShortOutboundOrderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(tenantId, id, request.Version, request.Note?.Trim() ?? string.Empty);
    }
}

public sealed class AcceptShortOutboundOrderValidator : AbstractValidator<AcceptShortOutboundOrderCommand>
{
    public const int NoteMaxLength = 500;

    public AcceptShortOutboundOrderValidator()
    {
        RuleFor(command => command.OutboundOrderId).NotEmpty();
        RuleFor(command => command.Version).GreaterThanOrEqualTo(0);
        RuleFor(command => command.Note).NotEmpty().MaximumLength(NoteMaxLength).MustNotHaveNullCharacter("La nota");
    }
}

/// <summary>422 <c>wms.outbound.partial_dispatch_disabled</c> (spec T7 §5.9): la empresa no tiene encendido el despacho parcial; el pedido corto
/// espera stock o se cancela (D-12).</summary>
public sealed class OutboundPartialDispatchDisabledException()
    : DomainException(
        WmsErrorCodes.OutboundPartialDispatchDisabled,
        "Tu empresa no tiene activo el despacho parcial: repón el stock o cancela el pedido.");

/// <summary>
/// Spec T7 §5.9 (O-4, D-12, D-13): el supervisor despacha un pedido corto con lo que hay. Orden: permiso → validación → candado del documento →
/// pedido → interruptor (422 <c>wms.outbound.partial_dispatch_disabled</c>) → versión → pedido <c>Short</c> (si no, la transición inválida) →
/// tareas abiertas del pedido por id: nada en la mano (422 <c>wms.task.stock_in_hand</c>) y ningún <c>Replenish</c> ni <c>CrossDock</c> (T8) abierto (la transición
/// inválida: lo que viene en camino todavía puede llegar) → cada línea renuncia a lo que no está asignado, su demanda restante se cierra (no se
/// va a despachar) → el pedido queda <c>Partial</c> y recalcula → <see cref="OutboundPackPlanner"/> crea el <c>Pack</c> si llegó a <c>Picked</c>
/// → auditoría <c>wms.outbound.short_accepted</c>. Sin ledger: lo asignado sigue donde está.
/// </summary>
public sealed class AcceptShortOutboundOrderHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    IWmsSettingsRepository settings,
    IOutboundOrderRepository outboundOrders,
    IWarehouseTaskRepository tasks,
    IDemandReservations demandReservations,
    OutboundPackPlanner packPlanner,
    OutboundOrderComposer composer,
    IValidator<AcceptShortOutboundOrderCommand> validator)
    : ICommandHandler<AcceptShortOutboundOrderCommand, OutboundOrderDto>
{
    public async Task<OutboundOrderDto> HandleAsync(AcceptShortOutboundOrderCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.OutboundManage, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        var orderId = await outboundOrders.FindSourceOrderIdAsync(command.TenantId, command.OutboundOrderId, cancellationToken)
            ?? throw WmsNotFound.OutboundOrder(command.OutboundOrderId);
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockAsync($"inventory-document:{InventoryDocumentTypes.Order}:{orderId:N}", cancellationToken);

        var order = await outboundOrders.GetAsync(command.TenantId, command.OutboundOrderId, cancellationToken)
            ?? throw WmsNotFound.OutboundOrder(command.OutboundOrderId);
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.OutboundManage, order.OwnerId, order.WarehouseId, cancellationToken);
        if ((await settings.FindAsync(command.TenantId, cancellationToken))?.PartialDispatchEnabled != true)
        {
            throw new OutboundPartialDispatchDisabledException();
        }

        WmsVersions.Ensure(order.Version, command.Version);
        if (order.Status != OutboundOrderStatus.Short)
        {
            throw new OutboundTransitionException(order.Status.ToString(), nameof(OutboundAction.AcceptShort));
        }

        await EnsureNothingInFlightAsync(order, cancellationToken);
        var waived = order.AcceptShort();
        foreach (var release in waived)
        {
            var line = order.Lines.Single(candidate => candidate.Id == release.LineId);
            await demandReservations.ShrinkAsync(
                order.TenantId, InventoryDocumentTypes.Order, order.OrderId, line.OrderLineId, release.Quantity, cancellationToken);
        }

        await demandReservations.EnqueueChangesAsync(cancellationToken);
        var now = clock.UtcNow;
        await packPlanner.SyncAsync(order, now, cancellationToken);
        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            OutboundShortAccepted,
            Resources.OutboundOrder,
            order.Id.ToString(),
            new Dictionary<string, string?>
            {
                ["orderNumber"] = order.OrderNumber,
                ["note"] = command.Note,
                ["waived"] = waived.Sum(release => release.Quantity).ToString(System.Globalization.CultureInfo.InvariantCulture),
            },
            now);

        await unitOfWork.FlushAsync(cancellationToken);
        var dto = await composer.ComposeAsync(order, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return dto;
    }

    // Por id, como manda el orden de bloqueos (§7): documento → tareas abiertas del pedido.
    private async Task EnsureNothingInFlightAsync(OutboundOrder order, CancellationToken cancellationToken)
    {
        foreach (var taskId in await tasks.ListOpenIdsBySourceAsync(order.TenantId, TaskSourceType.OutboundOrder, order.Id, cancellationToken))
        {
            if (!await tasks.LockAsync(order.TenantId, taskId, cancellationToken)
                || await tasks.GetAsync(order.TenantId, taskId, cancellationToken) is not { } task
                || task.Status is WarehouseTaskStatus.Done or WarehouseTaskStatus.Cancelled)
            {
                continue;
            }

            if (task.HasStockInHand)
            {
                throw new TaskStockInHandException(task.QuantityInHand);
            }

            if (task.Type is WarehouseTaskType.Replenish or WarehouseTaskType.CrossDock)
            {
                throw new OutboundTransitionException(order.Status.ToString(), nameof(OutboundAction.AcceptShort));
            }
        }
    }
}
