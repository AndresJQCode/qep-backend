using Modules.Projects.Application;
using Modules.Quotations.Application;

namespace Bootstrapper;

/// <summary>Spec 2026-12-15 §2: los roles y las tarifas de la configuración de Proyectos, para estimar y sugerir el precio de una
/// cotización. Quotations no referencia Projects: este adaptador del composition root lee el repositorio de roles, que ya filtra por
/// tenant, así que un rol de otra empresa no llega. Mismo criterio que <see cref="QuotationAdvisorLookup"/>.</summary>
internal sealed class ProjectRoleDirectory(IProjectRoleRepository roles) : IProjectRoleDirectory
{
    public async Task<IReadOnlyList<ProjectRoleFacts>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        [.. (await roles.ListAsync(tenantId, cancellationToken))
            .Select(role => new ProjectRoleFacts(role.Id, role.Name, role.HourlyRate, role.IsArchived, role.Position))];
}
