using BuildingBlocks.Domain.Catalog;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Wms.Application;

namespace Bootstrapper;

/// <summary>
/// Quotations → Wms (puerto <see cref="IWmsOrderReader"/>), sólo lectura (spec T5 §5). Vive acá y no en ninguno de los dos módulos: el WMS nunca
/// referencia Quotations (<c>WmsLayerTests</c>) y el composition root es el único lugar donde ese acoplamiento es legítimo. Lee por
/// <see cref="IOrderRepository"/> y <see cref="IQuotationCustomerLookup"/>, así que no conoce columnas de Quotations. Una línea que no es de
/// producto físico (un servicio) viaja marcada y el pedido de salida la descarta.
/// </summary>
internal sealed class WmsOrderReader(IOrderRepository orders, IQuotationCustomerLookup customers) : IWmsOrderReader
{
    public async Task<(IReadOnlyList<WmsReleasableOrder> Items, int Total)> ListReleasableAsync(
        Guid tenantId, string? search, int page, int pageSize, CancellationToken cancellationToken)
    {
        var (found, total) = await orders.SearchAsync(
            tenantId,
            clientId: null,
            clientIds: null,
            advisorId: null,
            OrderStatus.Open,
            paymentStatus: null,
            OrderFulfillmentStatus.NotPrepared,
            invoiced: null,
            orderDateFrom: null,
            orderDateTo: null,
            orderNumber: string.IsNullOrWhiteSpace(search) ? null : search.Trim(),
            source: null,
            kind: null,
            wholesaleApproved: null,
            page,
            pageSize,
            cancellationToken);
        if (found.Count == 0)
        {
            return ([], total);
        }

        var names = await customers.FindNamesAsync(tenantId, [.. found.Select(order => order.ClientId).Distinct()], cancellationToken);
        var items = await orders.ListItemsForExportAsync(tenantId, [.. found.Select(order => order.Id)], cancellationToken);
        return (found.Select(order => new WmsReleasableOrder(
            order.Id.Value,
            order.OrderNumber,
            order.Source.ToString(),
            names.GetValueOrDefault(order.ClientId),
            order.CarrierName,
            order.OrderDate,
            items.GetValueOrDefault(order.Id, []).Count(item => item.Kind == ProductKind.Physical),
            order.Version)).ToList(), total);
    }

    public async Task<WmsSourceOrder?> GetAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken)
    {
        var order = await orders.FindUntrackedByIdAsync(tenantId, new OrderId(orderId), cancellationToken);
        if (order is null)
        {
            return null;
        }

        var names = await customers.FindNamesAsync(tenantId, [order.ClientId], cancellationToken);
        return new WmsSourceOrder(
            order.Id.Value,
            order.OrderNumber,
            order.Source.ToString(),
            Enum.Parse<WmsOrderStatus>(order.Status.ToString()),
            Enum.Parse<WmsOrderFulfillment>(order.FulfillmentStatus.ToString()),
            order.Version,
            names.GetValueOrDefault(order.ClientId),
            order.CarrierName,
            order.OrderDate,
            [.. order.Items
                .OrderBy(item => item.Position)
                .Select(item => new WmsOrderLine(item.Id.Value, item.VariantId, item.Quantity, item.Kind == ProductKind.Physical))]);
    }
}
