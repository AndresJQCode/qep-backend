using Modules.Projects.Application;
using Modules.Quotations.Application;

namespace Bootstrapper;

/// <summary>
/// El logo de la empresa visto desde Proyectos (tarjeta 660), sobre el lector que ya usa la cotización
/// (<see cref="QuotationTenantLogoLookup"/>): qué archivo vale y qué pasa si no se lee se decide allá, una sola vez.
/// </summary>
internal sealed class ProjectsTenantLogo(IQuotationLogoLookup logos) : IProjectsTenantLogo
{
    public async Task<ProjectsPdfLogo?> FindAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await logos.FindAsync(tenantId, cancellationToken) is { } reference
        && await logos.ReadAsync(reference, cancellationToken) is { } content
            ? new ProjectsPdfLogo($"logo{reference.Extension}", content)
            : null;
}
