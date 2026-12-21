using Microsoft.Extensions.DependencyInjection;
using Modules.Catalog.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Bootstrapper;

/// <summary>
/// Tenancy → Catalog, disparado por Mayorista (spec 2026-12-18, maestros por defecto): cuando se prende <c>wholesale</c> en un
/// tenant ya creado que no tiene ninguna lista de precios, recibe «Lista base». Sin ella, el alta de un distribuidor no tiene
/// lista que elegir. Vive en el composition root porque es una regla que cruza tres módulos.
/// </summary>
/// <remarks>
/// La provisión corre en un scope propio: si falla, lo que quedó rastreado en el <c>CatalogDbContext</c> no se queda en el scope
/// de la petición que prendió el módulo.
/// </remarks>
internal sealed class WholesaleBasePriceListActivation(IServiceScopeFactory scopeFactory)
    : ITenantModulesActivated
{
    public async Task OnActivatedAsync(
        TenantId tenantId,
        IReadOnlyList<TenantModuleKey> keys,
        CancellationToken cancellationToken)
    {
        if (!keys.Contains(TenantModuleKeys.Wholesale))
        {
            return;
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IBasePriceListProvisioning>()
            .EnsureBaseListAsync(tenantId.Value, cancellationToken);
    }
}
