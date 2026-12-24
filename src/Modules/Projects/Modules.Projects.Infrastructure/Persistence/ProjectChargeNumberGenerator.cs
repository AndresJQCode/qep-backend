using Modules.Projects.Application;

namespace Modules.Projects.Infrastructure.Persistence;

/// <summary>El consecutivo de los cobros (<see cref="ProjectNumberCounter"/>). El candado de la fila serializa dos marcas a la vez: la segunda
/// espera al commit de la primera y ya ve su cobro. Ese candado es la idempotencia de marcar un hito (spec 2026-12-22, tarjeta 633).</summary>
internal sealed class ProjectChargeNumberGenerator(ProjectsDbContext dbContext) : IProjectChargeNumberGenerator
{
    public Task<long> NextAsync(Guid tenantId, CancellationToken cancellationToken) =>
        ProjectNumberCounter.NextAsync(dbContext, ProjectNumberCounter.Charges, tenantId, cancellationToken);

    public Task LockAsync(Guid tenantId, CancellationToken cancellationToken) =>
        ProjectNumberCounter.LockAsync(dbContext, ProjectNumberCounter.Charges, tenantId, cancellationToken);
}
