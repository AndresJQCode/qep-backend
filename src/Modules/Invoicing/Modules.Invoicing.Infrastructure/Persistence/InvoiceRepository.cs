using Microsoft.EntityFrameworkCore;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.Infrastructure.Persistence;

/// <summary>Con tracking: el llamador modifica y guarda con <c>IInvoicingUnitOfWork</c>. Todo filtra por <c>tenant_id</c>.</summary>
internal sealed class InvoiceRepository(InvoicingDbContext dbContext) : IInvoiceRepository
{
    public async Task<IReadOnlyList<Invoice>> ListByOrderAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
        await dbContext.Invoices
            .Where(invoice => invoice.TenantId == tenantId && invoice.OrderId == orderId)
            .OrderBy(invoice => invoice.CreatedAt)
            .ThenBy(invoice => invoice.Id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Invoice>> ListByProjectChargeAsync(
        Guid tenantId, Guid projectChargeId, CancellationToken cancellationToken) =>
        await dbContext.Invoices
            .Where(invoice => invoice.TenantId == tenantId && invoice.ProjectChargeId == projectChargeId)
            .OrderBy(invoice => invoice.CreatedAt)
            .ThenBy(invoice => invoice.Id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Guid>> ListLiveProjectChargeIdsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> chargeIds, CancellationToken cancellationToken) =>
        await dbContext.Invoices
            .AsNoTracking()
            .Where(invoice => invoice.TenantId == tenantId
                && invoice.ProjectChargeId != null
                && chargeIds.Contains(invoice.ProjectChargeId.Value)
                && invoice.Status != InvoiceStatus.Rejected
                && invoice.Status != InvoiceStatus.Failed
                && invoice.Status != InvoiceStatus.Annulled)
            .Select(invoice => invoice.ProjectChargeId!.Value)
            .Distinct()
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<string>> ListAnnulledProjectChargeNumbersAsync(
        Guid tenantId, Guid chargeId, CancellationToken cancellationToken) =>
        await dbContext.Invoices
            .AsNoTracking()
            .Where(invoice => invoice.TenantId == tenantId
                && invoice.ProjectChargeId == chargeId
                && invoice.Status == InvoiceStatus.Annulled
                && invoice.Number != null)
            .Select(invoice => invoice.Number!)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Invoice>> ListByIdsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> invoiceIds, CancellationToken cancellationToken)
    {
        if (invoiceIds.Count == 0)
        {
            return [];
        }

        return await dbContext.Invoices
            .Where(invoice => invoice.TenantId == tenantId && invoiceIds.Contains(invoice.Id))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Invoice>> ListFreightAsync(
        Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken)
    {
        if (orderIds.Count == 0)
        {
            return [];
        }

        return await dbContext.Invoices
            .Where(invoice => invoice.TenantId == tenantId && invoice.OrderId.HasValue && orderIds.Contains(invoice.OrderId.Value)
                && invoice.Kind == InvoiceKind.Freight)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Invoice>> ListOpenByConnectionAsync(
        Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
        await dbContext.Invoices
            .Where(invoice => invoice.TenantId == tenantId && invoice.ConnectionId == connectionId
                && (invoice.Status == InvoiceStatus.Pending || invoice.Status == InvoiceStatus.Unknown))
            .OrderBy(invoice => invoice.CreatedAt)
            .ThenBy(invoice => invoice.Id)
            .ToListAsync(cancellationToken);

    public void Add(Invoice invoice) => dbContext.Invoices.Add(invoice);
}
