using Modules.Projects.Application;
using Modules.Storage.Application;
using Modules.Tenancy.Application;

namespace Bootstrapper;

/// <summary>
/// Tenancy + Storage → Proyectos: el logo público de la empresa para la página de la prefactura (tarjeta 662). Misma lectura que la
/// página de la cotización y el formulario de Soporte: <see cref="TenantPublicLogo"/>.
/// </summary>
internal sealed class ProjectsPublicLogo(
    ITenantDirectory directory,
    IFileResourceRepository files,
    ITenantLogoStorage logoStorage) : IProjectsPublicLogo
{
    public Task<string?> UrlAsync(Guid tenantId, CancellationToken cancellationToken) =>
        TenantPublicLogo.UrlAsync(directory, files, logoStorage, tenantId, cancellationToken);
}
