using Modules.Projects.Application;
using Modules.Quotations.Application;

namespace Bootstrapper;

/// <summary>Spec 2026-12-15 de precio: los tipos de servicio de la configuración de Proyectos, para facturar cada ítem de una cotización
/// con plan. Quotations no referencia Projects: este adaptador del composition root lee el repositorio de tipos, que ya filtra por
/// tenant, así que un tipo de otra empresa no llega. La variante, su IVA y si es un servicio activo no salen de acá sino del catálogo.
/// Mismo criterio que <see cref="ProjectRoleDirectory"/>.</summary>
internal sealed class ProjectServiceTypeDirectory(IServiceTypeRepository serviceTypes) : IProjectServiceTypeDirectory
{
    public async Task<IReadOnlyList<ProjectServiceTypeFacts>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        [.. (await serviceTypes.ListAsync(tenantId, cancellationToken))
            .Select(type => new ProjectServiceTypeFacts(type.Id, type.Name, type.Variant.VariantId, type.IsDefault, type.IsArchived))];
}
