using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Siigo.Application.Invoicing;

/// <summary><c>GET …/orders/{orderId}/siigo-invoice/{invoiceId}/pdf</c> (<c>siigo.invoice.issue</c>).</summary>
public sealed record GetSiigoInvoicePdfQuery(Guid TenantId, Guid OrderId, Guid InvoiceId) : IQuery<SiigoInvoicePdfDto>;

/// <summary>El PDF de una factura, ya decodificado, con el nombre con que se descarga.</summary>
public sealed record SiigoInvoicePdfDto(byte[] Content, string FileName);

/// <summary>La fachada de la ruta vieja: autoriza y el PDF lo pide Facturación electrónica al proveedor de la factura. No se guarda.</summary>
public sealed class GetSiigoInvoicePdfHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ISiigoInvoicing invoicing) : IQueryHandler<GetSiigoInvoicePdfQuery, SiigoInvoicePdfDto>
{
    public async Task<SiigoInvoicePdfDto> HandleAsync(GetSiigoInvoicePdfQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await SiigoInvoiceSupport.AuthorizeAsync(executionContext, tenantModules, query.TenantId, cancellationToken);
        return await invoicing.GetPdfAsync(query.TenantId, query.OrderId, query.InvoiceId, cancellationToken);
    }
}
