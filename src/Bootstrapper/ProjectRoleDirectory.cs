using Modules.Projects.Application;
using Modules.Quotations.Application;
using Modules.Tenancy.Application;

namespace Bootstrapper;

/// <summary>Spec 2026-12-15 §2: los roles y las tarifas de la configuración de Proyectos, para estimar y sugerir el precio de una
/// cotización. Quotations no referencia Projects: este adaptador del composition root lee el repositorio de roles, que ya filtra por
/// tenant, así que un rol de otra empresa no llega. Mismo criterio que <see cref="QuotationAdvisorLookup"/>. La moneda de la empresa se lee en vivo
/// (<see cref="ITenantDefaultCurrency"/>): un rol guardado sin moneda (lo escribió un binario viejo) se lee en ella, igual que en Proyectos.</summary>
internal sealed class ProjectRoleDirectory(IProjectRoleRepository roles, ITenantDefaultCurrency tenantCurrency) : IProjectRoleDirectory
{
    public async Task<IReadOnlyList<ProjectRoleFacts>> ListAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var stored = await roles.ListAsync(tenantId, cancellationToken);
        var currency = await tenantCurrency.GetAsync(tenantId, cancellationToken);
        return
        [
            .. stored.Select(role => new ProjectRoleFacts(
                role.Id,
                role.Name,
                role.RatesOf(currency).Entries.ToDictionary(entry => entry.Currency, entry => entry.HourlyRate),
                role.IsArchived,
                role.Position)),
        ];
    }
}
