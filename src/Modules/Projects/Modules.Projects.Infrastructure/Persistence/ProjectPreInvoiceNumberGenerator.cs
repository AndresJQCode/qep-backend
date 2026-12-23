using Modules.Projects.Application;

namespace Modules.Projects.Infrastructure.Persistence;

/// <summary>El consecutivo de las prefacturas, en su propia serie (<see cref="ProjectNumberCounter"/>, tarjeta 658).</summary>
internal sealed class ProjectPreInvoiceNumberGenerator(ProjectsDbContext dbContext) : IProjectPreInvoiceNumberGenerator
{
    public Task<long> NextAsync(Guid tenantId, CancellationToken cancellationToken) =>
        ProjectNumberCounter.NextAsync(dbContext, ProjectNumberCounter.PreInvoices, tenantId, cancellationToken);
}
