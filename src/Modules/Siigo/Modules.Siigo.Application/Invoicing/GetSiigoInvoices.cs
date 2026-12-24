using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Siigo.Application.Invoicing;

/// <summary><c>GET …/orders/{orderId}/siigo-invoice</c> (<c>siigo.invoice.issue</c>).</summary>
public sealed record GetSiigoInvoicesQuery(Guid TenantId, Guid OrderId) : IQuery<IReadOnlyList<SiigoInvoiceDto>>;

/// <summary>La fachada de la ruta vieja: las facturas vigentes del pedido las lee Facturación electrónica.</summary>
public sealed class GetSiigoInvoicesHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ISiigoInvoicing invoicing) : IQueryHandler<GetSiigoInvoicesQuery, IReadOnlyList<SiigoInvoiceDto>>
{
    public async Task<IReadOnlyList<SiigoInvoiceDto>> HandleAsync(GetSiigoInvoicesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await SiigoInvoiceSupport.AuthorizeAsync(executionContext, tenantModules, query.TenantId, cancellationToken);
        return await invoicing.ListAsync(query.TenantId, query.OrderId, cancellationToken);
    }
}
