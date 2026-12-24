using BuildingBlocks.Application;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.Application;

/// <summary>El PDF de la factura actual de un cobro. <paramref name="FallbackName"/> es el nombre del archivo, sin extensión, de una sin
/// número.</summary>
public sealed record GetProjectChargeInvoicePdfQuery(Guid TenantId, Guid ProjectId, Guid ChargeId, string FallbackName = "factura")
    : IQuery<InvoicePdfDto>;

/// <summary>El PDF vive en el proveedor y no se guarda aquí. Sin una factura actual con PDF es 404 sin llamar al proveedor.</summary>
public sealed class GetProjectChargeInvoicePdfHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    InvoicingAccess access,
    IMembershipDirectory memberships,
    IInvoicingProjectCharges charges,
    IEnumerable<IInvoicingProvider> providers,
    IInvoiceRepository invoices) : IQueryHandler<GetProjectChargeInvoicePdfQuery, InvoicePdfDto>
{
    public async Task<InvoicePdfDto> HandleAsync(GetProjectChargeInvoicePdfQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await InvoiceSupport.AuthorizeAsync(executionContext, tenantModules, access, query.TenantId, cancellationToken);
        var key = new InvoicingProjectChargeKey(query.TenantId, query.ProjectId, query.ChargeId);
        await charges.EnsureAccessAsync(key, cancellationToken);
        _ = await memberships.FindActiveMembershipIdAsync(executionContext.SubjectId, query.TenantId, cancellationToken)
            ?? throw InvoicingAuthorization.Denied();

        var rows = await invoices.ListByProjectChargeAsync(query.TenantId, query.ChargeId, cancellationToken);
        var row = InvoiceSupport.Current(rows).FirstOrDefault(value => value.HasPdf)
            ?? throw new ResourceNotFoundException(
                InvoicingErrorCodes.InvoiceNotFound, "The project charge has no invoice with a PDF.");
        var content = await InvoiceSupport.LoadPdfAsync(providers, row, cancellationToken);
        return new InvoicePdfDto(content.ToArray(), InvoiceSupport.PdfFileNameOf(row, query.FallbackName));
    }
}
