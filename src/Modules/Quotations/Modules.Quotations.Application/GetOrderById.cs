using BuildingBlocks.Application;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

public sealed record GetOrderByIdQuery(Guid TenantId, Guid OrderId) : IQuery<OrderDetailDto>;

public sealed class GetOrderByIdHandler(
    IOrderRepository orderRepository,
    IQuotationRepository quotationRepository,
    IExecutionContext executionContext)
    : IQueryHandler<GetOrderByIdQuery, OrderDetailDto>
{
    public async Task<OrderDetailDto> HandleAsync(
        GetOrderByIdQuery query,
        CancellationToken cancellationToken)
    {
        QuotationsAuthorization.EnsureAuthorized(
            executionContext, query.TenantId, OrdersPermissions.OrderRead);

        var order = await orderRepository.FindUntrackedByIdAsync(
            query.TenantId, new OrderId(query.OrderId), cancellationToken)
            ?? throw OrderNotFound.ById(query.OrderId);

        return await OrderDetails.LoadAsync(
            orderRepository, quotationRepository, query.TenantId, order, cancellationToken);
    }
}

/// <summary>Arma el <see cref="OrderDetailDto"/> de un pedido ya cargado: el número de la cotización
/// de origen (si la hay) y el historial. Lo comparten el detalle y los handlers que devuelven el
/// pedido después de guardarlo.</summary>
internal static class OrderDetails
{
    public static async Task<OrderDetailDto> LoadAsync(
        IOrderRepository orders,
        IQuotationRepository quotations,
        Guid tenantId,
        Order order,
        CancellationToken cancellationToken)
    {
        var quotation = order.QuotationId is { } quotationId
            ? await quotations.FindUntrackedAsync(tenantId, quotationId, cancellationToken)
            : null;
        var entries = await orders.ListHistoryAsync(tenantId, order.Id, cancellationToken);
        // Un guardado de productos deja un `ItemsChanged` por línea: aquí se une en una entrada (spec 2026-12-03).
        var history = HistoryGrouping.Merge(
            entries.Select(entry => new HistoryGrouping.Row(
                entry.Id.Value, entry.EventType.ToString(), entry.EventAt, entry.MemberId?.Value, entry.Details)),
            OrderHistoryEventType.ItemsChanged.ToString());
        return new OrderDetailDto(
            order.ToDto(),
            quotation?.QuotationNumber,
            history.Select(row => new OrderHistoryEntryDto(row.Id, row.EventType, row.EventAt, row.MemberId, row.Details)).ToArray(),
            quotation?.CreatedAt);
    }
}
