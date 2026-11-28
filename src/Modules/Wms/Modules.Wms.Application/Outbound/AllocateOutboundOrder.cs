using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Inventory;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

public sealed record AllocateOutboundOrderCommand(Guid TenantId, Guid OutboundOrderId, long Version) : ICommand<OutboundOrderDto>;

public sealed class AllocateOutboundOrderValidator : AbstractValidator<AllocateOutboundOrderCommand>
{
    public AllocateOutboundOrderValidator()
    {
        RuleFor(command => command.OutboundOrderId).NotEmpty();
        RuleFor(command => command.Version).GreaterThanOrEqualTo(0);
    }
}

/// <summary>
/// Asigna a mano lo que falta del pedido de salida (spec T5 §6.3): la misma estrategia que la regla <c>Rules</c>, sólo sobre lo que falta
/// (<c>pedido - asignado - esperando</c>). Es idempotente por construcción: repetirla sobre un pedido <c>Short</c> con stock nuevo aparta sólo
/// lo que faltaba. El pedido tiene que estar <c>Pending</c> o <c>Short</c> (422 <c>wms.outbound.invalid_transition</c>). Tomar el candado del
/// documento exige conocer el pedido de Quotations, así que se lee su id antes y el pedido se carga ya bajo el candado.
/// </summary>
public sealed class AllocateOutboundOrderHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    IOutboundOrderRepository outboundOrders,
    OutboundAllocator allocator,
    OutboundOrderComposer composer,
    IValidator<AllocateOutboundOrderCommand> validator)
    : ICommandHandler<AllocateOutboundOrderCommand, OutboundOrderDto>
{
    public async Task<OutboundOrderDto> HandleAsync(AllocateOutboundOrderCommand command, CancellationToken cancellationToken)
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
        WmsVersions.Ensure(order.Version, command.Version);
        order.EnsureCanAllocate();

        var allocated = await allocator.AllocateAsync(
            order, new LedgerActor(executionContext.SubjectId, LedgerActorType.Human, null), cancellationToken);
        if (allocated > 0m)
        {
            auditRecorder.Record(
                command.TenantId,
                executionContext.SubjectId,
                WmsActorType.Human,
                OutboundAllocated,
                Resources.OutboundOrder,
                order.Id.ToString(),
                new Dictionary<string, string?>
                {
                    ["orderNumber"] = order.OrderNumber,
                    ["quantityAllocated"] = allocated.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["status"] = order.Status.ToString(),
                },
                clock.UtcNow);
        }

        await unitOfWork.FlushAsync(cancellationToken);
        var dto = await composer.ComposeAsync(order, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return dto;
    }
}
