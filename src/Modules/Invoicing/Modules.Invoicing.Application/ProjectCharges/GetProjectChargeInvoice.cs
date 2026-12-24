using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.Application;

/// <summary>La factura electrónica de un cobro, si tiene alguna.</summary>
public sealed record GetProjectChargeInvoiceQuery(Guid TenantId, Guid ProjectId, Guid ChargeId) : IQuery<ProjectChargeInvoiceStateDto>;

/// <summary><c>Invoice</c> es la vigente o, sin ella, la última (una <c>Rejected</c> tiene que verse); <c>null</c>, y no 404, si no hay
/// ninguna: así se distingue de un cobro que no existe.</summary>
public sealed record ProjectChargeInvoiceStateDto(InvoiceDto? Invoice);

public sealed class GetProjectChargeInvoiceHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    InvoicingAccess access,
    IInvoicingProjectCharges charges,
    IInvoiceRepository invoices,
    IInvoicingUnitOfWork unitOfWork,
    IClock clock,
    ProjectChargeInvoiceView view) : IQueryHandler<GetProjectChargeInvoiceQuery, ProjectChargeInvoiceStateDto>
{
    public async Task<ProjectChargeInvoiceStateDto> HandleAsync(
        GetProjectChargeInvoiceQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await InvoiceSupport.AuthorizeAsync(executionContext, tenantModules, access, query.TenantId, cancellationToken);
        var key = new InvoicingProjectChargeKey(query.TenantId, query.ProjectId, query.ChargeId);
        await charges.EnsureAccessAsync(key, cancellationToken);

        var rows = await invoices.ListByProjectChargeAsync(query.TenantId, query.ChargeId, cancellationToken);
        var now = clock.UtcNow;
        if (rows.Aggregate(false, (expired, row) => row.ExpireIfStale(now) | expired))
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return new ProjectChargeInvoiceStateDto(
            InvoiceSupport.Current(rows) is [var current, ..]
                ? await view.ToDtoAsync(key, current, now, cancellationToken)
                : null);
    }
}
