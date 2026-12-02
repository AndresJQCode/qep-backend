using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

public sealed record ReleaseOutboundOrderCommand(Guid TenantId, Guid OrderId, Guid WarehouseId, DateTimeOffset? DueAt)
    : ICommand<OutboundOrderDto>
{
    public static ReleaseOutboundOrderCommand From(Guid tenantId, ReleaseOutboundOrderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(tenantId, request.OrderId, request.WarehouseId, request.DueAt);
    }
}

public sealed class ReleaseOutboundOrderValidator : AbstractValidator<ReleaseOutboundOrderCommand>
{
    public ReleaseOutboundOrderValidator()
    {
        RuleFor(command => command.OrderId).NotEmpty();
        RuleFor(command => command.WarehouseId).NotEmpty();
    }
}

/// <summary>
/// Libera a mano un pedido de Quotations a la bodega (spec T5 §6.1). Ruta IK. Orden: permiso → validación → provisión del Self → transacción →
/// candado <c>inventory-document:Order:{id}</c> → ya liberado (409) → fila del inventario básico <c>Reserved</c> (422) → pedido <c>Open</c> y
/// <c>NotPrepared</c> (404/422) → versión al día (409) → bodega del tenant y activa → pedido de salida → <c>HandedToOutbound</c> → si la regla
/// de la fuente es <c>Rules</c>, asigna en la misma transacción → recibo IK → auditoría → guardar. Una bodega ajena es 403, nunca 404.
/// </summary>
public sealed class ReleaseOutboundOrderHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    WmsCaller caller,
    IWmsProvisioner provisioner,
    IWmsUnitOfWork unitOfWork,
    IOperationReceipts receipts,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    IOwnerRepository owners,
    IWarehouseRepository warehouses,
    IWmsOrderReader orders,
    IOutboundOrderRepository outboundOrders,
    IOutboundRuleRepository rules,
    IDocumentStockStates stockStates,
    OutboundAllocator allocator,
    OutboundOrderComposer composer,
    IValidator<ReleaseOutboundOrderCommand> validator)
    : ICommandHandler<ReleaseOutboundOrderCommand, OutboundOrderDto>
{
    private const int NameMaxLength = 200;

    public async Task<OutboundOrderDto> HandleAsync(ReleaseOutboundOrderCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.OutboundManage, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var member = await caller.RequireAsync(command.TenantId, cancellationToken);

        // S5: el Self lo escribe sólo el provisioner, que abre su propia transacción sobre el mismo contexto: va antes de la de aquí.
        await provisioner.EnsureAsync(command.TenantId, cancellationToken);
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockAsync($"inventory-document:{InventoryDocumentTypes.Order}:{command.OrderId:N}", cancellationToken);

        var existing = await outboundOrders.FindActiveByOrderAsync(command.TenantId, command.OrderId, cancellationToken);
        if (existing is not null)
        {
            throw new OutboundAlreadyReleasedException(existing.Id);
        }

        var state = await stockStates.FindAsync(command.TenantId, InventoryDocumentTypes.Order, command.OrderId, cancellationToken);
        if (state is not { Status: DocumentStockStatus.Reserved })
        {
            throw new OutboundStockStateInvalidException((state?.Status ?? DocumentStockStatus.None).ToString());
        }

        var order = await orders.GetAsync(command.TenantId, command.OrderId, cancellationToken)
            ?? throw WmsNotFound.SourceOrder(command.OrderId);
        if (order is not { Status: WmsOrderStatus.Open, Fulfillment: WmsOrderFulfillment.NotPrepared })
        {
            throw new OutboundOrderNotReleasableException(order.Status.ToString(), order.Fulfillment.ToString());
        }

        // Liberar con una foto vieja apartaría de menos o de más: el consumidor todavía no aplicó el último cambio del pedido.
        if (order.Version > state.LastVersion)
        {
            throw new ResourceConflictException(
                WmsErrorCodes.OutboundOrderEventPending, "El pedido cambió y el inventario todavía no aplicó el cambio: reintenta en unos segundos.");
        }

        var warehouse = await warehouses.GetAsync(command.TenantId, new WarehouseId(command.WarehouseId), cancellationToken)
            ?? throw WmsAuthorization.Denied();
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.OutboundManage, warehouseId: warehouse.Id.Value, ct: cancellationToken);
        if (!warehouse.IsActive)
        {
            throw new WmsDomainException(WmsErrorCodes.OutboundWarehouseInvalid, "La bodega está inactiva; actívala para liberar pedidos a ella.");
        }

        // Spec T5 §7: una bodega sin ubicaciones de picking activas no tiene nada que asignar. Sólo al liberar: la regla Auto puede guardarse
        // antes de que existan las ubicaciones, y el spec no la frena ahí.
        if (!warehouse.Locations.Any(location => location.Status == LocationStatus.Active && location.AllowsPicking && !location.IsVirtual))
        {
            throw new WmsDomainException(
                WmsErrorCodes.OutboundWarehouseInvalid, "La bodega no tiene ubicaciones de picking activas; crea una para liberar pedidos a ella.");
        }

        // Spec T6 D-14: sin estación de empaque activa no hay dónde entregar lo recogido.
        if (!OutboundPackingStations.HasActive(warehouse))
        {
            throw new WmsDomainException(
                WmsErrorCodes.OutboundWarehouseInvalid, "La bodega no tiene una estación de empaque activa; crea una para liberar pedidos a ella.");
        }

        var owner = await owners.GetSelfAsync(command.TenantId, cancellationToken);
        var now = clock.UtcNow;
        var outbound = OutboundOrder.Release(
            command.TenantId,
            warehouse.Id.Value,
            owner.Id.Value,
            order.Id,
            order.Number,
            Truncate(order.CustomerName),
            Truncate(order.CarrierName),
            order.Source,
            order.Version,
            command.DueAt,
            OutboundReleaseVia.Supervisor,
            member,
            [.. order.Lines.Select(line => new OutboundLineSnapshot(line.LineId, line.VariantId, line.Quantity, line.IsPhysical))],
            now);
        state.HandToOutbound(now);
        outboundOrders.Add(outbound);

        var rule = await rules.FindAsync(command.TenantId, outbound.Source, cancellationToken);
        if (rule?.AllocationMode == OutboundAllocationMode.Rules)
        {
            await allocator.AllocateAsync(outbound, new LedgerActor(executionContext.SubjectId, LedgerActorType.Human, null), cancellationToken);
        }

        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            OutboundReleased,
            Resources.OutboundOrder,
            outbound.Id.ToString(),
            new Dictionary<string, string?>
            {
                ["orderId"] = outbound.OrderId.ToString(),
                ["orderNumber"] = outbound.OrderNumber,
                ["source"] = outbound.Source,
                ["warehouseId"] = outbound.WarehouseId.ToString(),
                ["releasedVia"] = outbound.ReleasedVia.ToString(),
                ["status"] = outbound.Status.ToString(),
            },
            now);

        // Enviado antes de componer: la ficha lee las asignaciones recién creadas.
        await unitOfWork.FlushAsync(cancellationToken);
        var dto = await composer.ComposeAsync(outbound, cancellationToken);
        receipts.Record(dto);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return dto;
    }

    private static string? Truncate(string? value) =>
        value is { Length: > NameMaxLength } ? value[..NameMaxLength] : value;
}
