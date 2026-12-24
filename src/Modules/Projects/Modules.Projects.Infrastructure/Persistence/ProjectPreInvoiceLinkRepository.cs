using Microsoft.EntityFrameworkCore;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.Infrastructure.Persistence;

internal sealed class ProjectPreInvoiceLinkRepository(ProjectsDbContext dbContext) : IProjectPreInvoiceLinkRepository
{
    public void Add(ProjectPreInvoiceLink link) => dbContext.PreInvoiceLinks.Add(link);

    public Task<ProjectPreInvoiceLink?> FindByTokenHashAsync(Guid tenantId, byte[] tokenHash, CancellationToken cancellationToken) =>
        dbContext.PreInvoiceLinks
            .AsNoTracking()
            .FirstOrDefaultAsync(link => link.TenantId == tenantId && link.TokenHash == tokenHash, cancellationToken);
}
