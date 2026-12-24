using BuildingBlocks.Application;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.Application;

/// <summary>La factura armada de un cobro de proyecto sin mandarla (<c>invoicing.invoice.issue</c> y <c>projects.billing.manage</c>).</summary>
public sealed record PreviewProjectChargeInvoiceQuery(Guid TenantId, Guid ProjectId, Guid ChargeId)
    : IQuery<ProjectChargeInvoicePreviewDto>;

/// <summary>Lo que falta es una respuesta y no un error. Las líneas, las retenciones y las observaciones son las del armado del proveedor.</summary>
public sealed class PreviewProjectChargeInvoiceHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    InvoicingAccess access,
    ProjectChargeInvoiceReader reader)
    : IQueryHandler<PreviewProjectChargeInvoiceQuery, ProjectChargeInvoicePreviewDto>
{
    public async Task<ProjectChargeInvoicePreviewDto> HandleAsync(
        PreviewProjectChargeInvoiceQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await InvoiceSupport.AuthorizeAsync(executionContext, tenantModules, access, query.TenantId, cancellationToken);

        var key = new InvoicingProjectChargeKey(query.TenantId, query.ProjectId, query.ChargeId);
        var reading = await reader.ReadAsync(key, cancellationToken);
        return new ProjectChargeInvoicePreviewDto(
            reading.Draft is { } draft ? DraftOf(reading.Charge, draft) : null,
            [.. reading.Missing.Select(value => new InvoiceMissingDto(value.Code, value.Reference, value.Label))],
            reading.TotalsMismatch);
    }

    // Los montos de la factura son los del cobro; las líneas, las retenciones y los pagos, los que armó el proveedor.
    private static ProjectChargeInvoiceDraftDto DraftOf(InvoicingProjectCharge charge, PreparedInvoice draft)
    {
        var withheld = draft.Detail.Withholdings.Sum(value => value.Amount);
        return new ProjectChargeInvoiceDraftDto(
            InvoiceKind.ProjectCharge.ToString(),
            charge.Currency,
            [.. draft.Detail.Lines.Select(line => new ProjectChargeInvoiceLineDto(
                line.Description, line.Quantity, line.Base, line.TaxPercentage, line.TaxAmount))],
            charge.Base,
            charge.TaxAmount,
            charge.Total,
            [.. draft.Detail.Withholdings.Select(value => new ProjectChargeInvoiceWithholdingDto(
                value.Name, value.Type, value.Percentage, value.Amount))],
            withheld,
            charge.Total - withheld,
            draft.Detail.Observations,
            [.. draft.Payments.Select(payment => new InvoiceDraftPaymentDto(
                payment.ProofId, payment.ProviderPaymentTypeId, payment.Value, payment.DueDate))]);
    }
}
