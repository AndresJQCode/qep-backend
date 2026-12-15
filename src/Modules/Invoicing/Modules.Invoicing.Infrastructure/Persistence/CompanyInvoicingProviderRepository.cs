using Microsoft.EntityFrameworkCore;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.Infrastructure.Persistence;

/// <summary>Con tracking: el llamador modifica la fila y guarda con <c>InvoicingUnitOfWork</c>. Todo filtra por <c>tenant_id</c>.</summary>
internal sealed class CompanyInvoicingProviderRepository(InvoicingDbContext dbContext) : ICompanyInvoicingProviderRepository
{
    public async Task<IReadOnlyList<CompanyInvoicingProvider>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await dbContext.CompanyProviders.Where(row => row.TenantId == tenantId).ToListAsync(cancellationToken);

    public Task<CompanyInvoicingProvider?> FindAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken) =>
        dbContext.CompanyProviders.SingleOrDefaultAsync(
            row => row.TenantId == tenantId && row.CompanyId == companyId, cancellationToken);

    public Task<CompanyInvoicingProvider?> FindByConnectionAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
        dbContext.CompanyProviders.SingleOrDefaultAsync(
            row => row.TenantId == tenantId && row.ConnectionId == connectionId, cancellationToken);

    public void Add(CompanyInvoicingProvider assignment) => dbContext.CompanyProviders.Add(assignment);
}
