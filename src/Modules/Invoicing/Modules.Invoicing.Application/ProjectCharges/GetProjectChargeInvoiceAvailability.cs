using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.Application;

/// <summary>Si la factura de un cobro de proyecto se puede emitir (<c>invoicing.invoice.issue</c> y <c>projects.billing.manage</c>).</summary>
public sealed record GetProjectChargeInvoiceAvailabilityQuery(Guid TenantId, Guid ProjectId, Guid ChargeId)
    : IQuery<ProjectChargeInvoiceAvailabilityDto>;

/// <summary>El permiso de emitir lo mira aquí; el de cobros, Proyectos al leer el cobro. Las dos van antes de leer el cobro.</summary>
public sealed class GetProjectChargeInvoiceAvailabilityHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    InvoicingAccess access,
    ProjectChargeInvoiceReader reader)
    : IQueryHandler<GetProjectChargeInvoiceAvailabilityQuery, ProjectChargeInvoiceAvailabilityDto>
{
    public async Task<ProjectChargeInvoiceAvailabilityDto> HandleAsync(
        GetProjectChargeInvoiceAvailabilityQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await InvoiceSupport.AuthorizeAsync(executionContext, tenantModules, access, query.TenantId, cancellationToken);

        var key = new InvoicingProjectChargeKey(query.TenantId, query.ProjectId, query.ChargeId);
        var reading = await reader.ReadAsync(key, cancellationToken);
        return new ProjectChargeInvoiceAvailabilityDto(
            reading.Missing.Count == 0,
            [.. reading.Missing.Select(value => new InvoiceMissingDto(value.Code, value.Reference, value.Label))],
            reading.CompanyName,
            reading.Provider);
    }
}
