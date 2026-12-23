using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.Infrastructure.Persistence;

internal sealed class ProjectPreInvoiceLinkRepository(ProjectsDbContext dbContext) : IProjectPreInvoiceLinkRepository
{
    public void Add(ProjectPreInvoiceLink link) => dbContext.PreInvoiceLinks.Add(link);
}
