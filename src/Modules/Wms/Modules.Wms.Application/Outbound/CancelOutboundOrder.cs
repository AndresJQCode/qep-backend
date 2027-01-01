using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

public sealed record CancelOutboundOrderCommand(Guid TenantId, Guid OutboundOrderId, string Reason, long Version) : ICommand<OutboundOrderDto>
{
    public static CancelOutboundOrderCommand From(Guid tenantId, Guid id, CancelOutboundOrderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(tenantId, id, request.Reason?.Trim() ?? string.Empty, request.Version);
    }
}

public sealed class CancelOutboundOrderValidator : AbstractValidator<CancelOutboundOrderCommand>
{
    public const int ReasonMaxLength = 500;

    public CancelOutboundOrderValidator()
    {
        RuleFor(command => command.OutboundOrderId).NotEmpty();
        RuleFor(command => command.Reason).NotEmpty().MaximumLength(ReasonMaxLength).MustNotHaveNullCharacter("El motivo");
        RuleFor(command => command.Version).GreaterThanOrEqualTo(0);
    }
}

/// <summary>
/// Cancela un pedido de salida (spec T5 §6.5): libera todo lo apartado y deja el inventario básico en <c>Released</c>
/// (<see cref="OutboundCancellation"/>). Si ya estaba cancelado responde igual, sin tocar nada (idempotente). Orden: permiso → validación →
/// candado del documento → pedido → versión → cancelación → auditoría.
/// </summary>
public sealed class CancelOutboundOrderHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    IOutboundOrderRepository outboundOrders,
    OutboundCancellation cancellation,
    OutboundOrderComposer composer,
    IValidator<CancelOutboundOrderCommand> validator)
    : ICommandHandler<CancelOutboundOrderCommand, OutboundOrderDto>
{
    public async Task<OutboundOrderDto> HandleAsync(CancelOutboundOrderCommand command, CancellationToken cancellationToken)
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
        if (order.Status == OutboundOrderStatus.Cancelled)
        {
            return await composer.ComposeAsync(order, cancellationToken);
        }

        WmsVersions.Ensure(order.Version, command.Version);
        await cancellation.CancelAsync(
            order, command.Reason, new LedgerActor(executionContext.SubjectId, LedgerActorType.Human, null), cancellationToken);
        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            OutboundCancelled,
            Resources.OutboundOrder,
            order.Id.ToString(),
            new Dictionary<string, string?>
            {
                ["orderNumber"] = order.OrderNumber,
                ["reason"] = command.Reason,
            },
            clock.UtcNow);

        await unitOfWork.FlushAsync(cancellationToken);
        var dto = await composer.ComposeAsync(order, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return dto;
    }
}
