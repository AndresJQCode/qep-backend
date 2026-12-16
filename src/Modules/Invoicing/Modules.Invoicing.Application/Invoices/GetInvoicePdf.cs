using BuildingBlocks.Application;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.Application;

/// <summary>El PDF de una factura del pedido (<c>invoicing.invoice.issue</c>). <paramref name="FallbackName"/> es el nombre del archivo,
/// sin extensión, de una factura sin número: lo decide quien publica la ruta.</summary>
public sealed record GetInvoicePdfQuery(Guid TenantId, Guid OrderId, Guid InvoiceId, string FallbackName = "factura")
    : IQuery<InvoicePdfDto>;

/// <summary>
/// El PDF de la factura, que vive en el proveedor y no se guarda aquí: se pide en cada descarga al proveedor de la fila con la conexión de la
/// fila. Mismo permiso que generar la factura y la misma doble capa (403, nunca 404). La fila tiene que ser de ese pedido y de ese tenant, y
/// existir en el proveedor con su id (<see cref="Invoice.HasPdf"/>): una rechazada, una pendiente o una resuelta a mano sin id no tienen PDF,
/// y ahí es 404 sin llamar al proveedor.
/// </summary>
public sealed class GetInvoicePdfHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    InvoicingAccess access,
    IEnumerable<IInvoicingProvider> providers,
    IInvoiceRepository invoices) : IQueryHandler<GetInvoicePdfQuery, InvoicePdfDto>
{
    public async Task<InvoicePdfDto> HandleAsync(GetInvoicePdfQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await InvoiceSupport.AuthorizeAsync(executionContext, tenantModules, access, query.TenantId, cancellationToken);

        var row = await InvoiceSupport.FindWithPdfAsync(invoices, query.TenantId, query.OrderId, query.InvoiceId, cancellationToken);
        var content = await InvoiceSupport.LoadPdfAsync(providers, row, cancellationToken);
        return new InvoicePdfDto(content.ToArray(), FileNameOf(row, query.FallbackName));
    }

    // El número es del proveedor (FV-1-123): se limpia lo que un nombre de archivo no admite, por si trae otra cosa.
    private static string FileNameOf(Invoice row, string fallbackName)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var name = new string([.. (row.Number ?? string.Empty).Where(character => !invalid.Contains(character))]).Trim();
        return $"{(name.Length > 0 ? name : fallbackName)}.pdf";
    }
}
