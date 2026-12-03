using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

public sealed record ListReleasableOrdersQuery(Guid TenantId, string? Search, int Page, int PageSize) : IQuery<ReleasableOrderPageDto>;

/// <summary>«Pedidos por preparar»: los pedidos de Quotations <c>Open</c> y <c>NotPrepared</c> con el estado del inventario básico de cada uno,
/// para que la pantalla diga por qué uno no se puede liberar (spec T5 §7).</summary>
public sealed class ListReleasableOrdersHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWmsOrderReader orders,
    IDocumentStockStates stockStates)
    : IQueryHandler<ListReleasableOrdersQuery, ReleasableOrderPageDto>
{
    public async Task<ReleasableOrderPageDto> HandleAsync(ListReleasableOrdersQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(executionContext, query.TenantId, WmsPermissions.OutboundManage, ct: cancellationToken);

        var page = WmsPaging.NormalizePage(query.Page);
        var pageSize = WmsPaging.NormalizePageSize(query.PageSize);
        var term = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim();
        var (items, total) = await orders.ListReleasableAsync(query.TenantId, term, page, pageSize, cancellationToken);
        var states = await stockStates.FindStatusesAsync(
            query.TenantId, InventoryDocumentTypes.Order, [.. items.Select(item => item.OrderId)], cancellationToken);
        return new ReleasableOrderPageDto(
            [.. items.Select(item => new ReleasableOrderDto(
                item.OrderId,
                item.OrderNumber,
                item.Source,
                item.CustomerName,
                item.CarrierName,
                item.OrderDate,
                item.LineCount,
                item.Version,
                (states.TryGetValue(item.OrderId, out var state) ? state : DocumentStockStatus.None).ToString()))],
            page,
            pageSize,
            total);
    }
}

public sealed record ListOutboundOrdersQuery(
    Guid TenantId, Guid? WarehouseId, string? Status, string? Source, string? Search, int Page, int PageSize)
    : IQuery<OutboundOrderPageDto>;

/// <summary>Un estado o una fuente que no son un nombre exacto son un 422 <c>validation.failed</c> con la clave del campo.</summary>
public sealed class ListOutboundOrdersValidator : AbstractValidator<ListOutboundOrdersQuery>
{
    public ListOutboundOrdersValidator()
    {
        RuleFor(query => query.Status)
            .Must(status => Enum.GetNames<OutboundOrderStatus>().Contains(status, StringComparer.Ordinal))
            .When(query => !string.IsNullOrWhiteSpace(query.Status))
            .WithMessage($"The status must be one of: {string.Join(", ", Enum.GetNames<OutboundOrderStatus>())}.");
        RuleFor(query => query.Source)
            .Must(source => OutboundSources.All.Contains(source, StringComparer.Ordinal))
            .When(query => !string.IsNullOrWhiteSpace(query.Source))
            .WithMessage($"The source must be one of: {string.Join(", ", OutboundSources.All)}.");
    }
}

/// <summary>Los pedidos de salida, el más reciente primero. Un <c>warehouseId</c> que no es del tenant es 403 (nunca una página vacía).</summary>
public sealed class ListOutboundOrdersHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IOutboundOrderRepository outboundOrders,
    OutboundOrderComposer composer,
    IValidator<ListOutboundOrdersQuery> validator)
    : IQueryHandler<ListOutboundOrdersQuery, OutboundOrderPageDto>
{
    public async Task<OutboundOrderPageDto> HandleAsync(ListOutboundOrdersQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.DocumentRead, warehouseId: query.WarehouseId, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(query, cancellationToken);
        await WmsWarehouseFilter.EnsureOwnedAsync(warehouses, query.TenantId, query.WarehouseId, cancellationToken);

        var page = WmsPaging.NormalizePage(query.Page);
        var pageSize = WmsPaging.NormalizePageSize(query.PageSize);
        OutboundOrderStatus? status = string.IsNullOrWhiteSpace(query.Status) ? null : Enum.Parse<OutboundOrderStatus>(query.Status);
        var source = string.IsNullOrWhiteSpace(query.Source) ? null : query.Source;
        var term = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim();
        var (items, total) = await outboundOrders.ListAsync(query.TenantId, query.WarehouseId, status, source, term, page, pageSize, cancellationToken);
        return new OutboundOrderPageDto(await composer.ComposeSummariesAsync(items, cancellationToken), page, pageSize, total);
    }
}

public sealed record GetOutboundOrderQuery(Guid TenantId, Guid OutboundOrderId) : IQuery<OutboundOrderDto>;

/// <summary>La ficha del pedido de salida. Tenant y permiso antes de leer; el pedido se busca con el tenant del llamador (403, nunca 404, para
/// otro tenant).</summary>
public sealed class GetOutboundOrderHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IOutboundOrderRepository outboundOrders,
    OutboundOrderComposer composer)
    : IQueryHandler<GetOutboundOrderQuery, OutboundOrderDto>
{
    public async Task<OutboundOrderDto> HandleAsync(GetOutboundOrderQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(executionContext, query.TenantId, WmsPermissions.DocumentRead, ct: cancellationToken);

        var order = await outboundOrders.FindUntrackedAsync(query.TenantId, query.OutboundOrderId, cancellationToken)
            ?? throw WmsNotFound.OutboundOrder(query.OutboundOrderId);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.DocumentRead, order.OwnerId, order.WarehouseId, cancellationToken);
        return await composer.ComposeAsync(order, cancellationToken);
    }
}
