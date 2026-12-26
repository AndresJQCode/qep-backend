using Modules.Invoicing.Application;
using Modules.Quotations.Application;

namespace Bootstrapper;

/// <summary>
/// El adaptador de <see cref="IInvoicingOrders"/> (spec 2026-12-15 facturas y tandas) sobre <see cref="IExternalOrderInvoicing"/> de
/// Quotations. Vive en Bootstrapper porque Invoicing no referencia a Quotations (<c>InvoicingLayerTests</c>) y sólo reenvía: las
/// precondiciones de la marca manual (anulado, ya facturado, sin pagar, sin datos del cliente), la marca y su lectura son de Quotations.
/// El <c>provider</c> que se guarda en el pedido es la clave de la factura (<c>Invoice.ProviderKey</c>): para las facturas que ya existían
/// vale <c>siigo</c>, el mismo valor con que se marcaban.
/// </summary>
internal sealed class InvoicingOrders(IExternalOrderInvoicing invoicing) : IInvoicingOrders
{
    public async Task<InvoicingOrderRef?> FindForInvoicingAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken)
    {
        var order = await invoicing.GetForInvoicingAsync(tenantId, orderId, cancellationToken);
        return order is null ? null : new InvoicingOrderRef(order.OrderId, order.Currency, order.CompanyId, order.Version);
    }

    public async Task<InvoicingOrderState?> FindStateAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken)
    {
        var state = await invoicing.GetStateAsync(tenantId, orderId, cancellationToken);
        return state is null
            ? null
            : new InvoicingOrderState(
                new InvoicingOrderRef(state.OrderId, state.Currency, state.CompanyId, state.Version), state.UnmetCode);
    }

    public Task<long?> GetVersionAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
        invoicing.GetVersionAsync(tenantId, orderId, cancellationToken);

    public Task MarkInvoicedAsync(
        Guid tenantId, Guid orderId, string provider, string number, string providerInvoiceId, Guid memberId, CancellationToken cancellationToken) =>
        invoicing.MarkInvoicedAsync(tenantId, orderId, provider, number, providerInvoiceId, memberId, cancellationToken);

    public Task<bool> IsMarkedInvoicedAsync(
        Guid tenantId, Guid orderId, string provider, string number, CancellationToken cancellationToken) =>
        invoicing.IsMarkedAsync(tenantId, orderId, provider, number, cancellationToken);

    public Task<bool> UnmarkInvoicedAsync(
        Guid tenantId, Guid orderId, string provider, string number, Guid memberId, CancellationToken cancellationToken) =>
        invoicing.RevertExternalInvoicingAsync(tenantId, orderId, provider, number, memberId, cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, InvoicingOrderLabel>> ListLabelsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken) =>
        (await invoicing.ListLabelsAsync(tenantId, orderIds, cancellationToken)).ToDictionary(
            label => label.Key, label => new InvoicingOrderLabel(label.Value.OrderNumber, label.Value.CustomerName));
}
