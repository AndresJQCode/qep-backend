using Microsoft.EntityFrameworkCore;
using Modules.Authorization.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// Tenancy → Authorization (spec 2026-11-25, roles por tenant): los tenants que las siembras del arranque (roles y «Lista base»
/// de Mayorista) revisan, en cualquier estado. Un tenant suspendido también necesita sus roles y su «Lista base» para cuando
/// vuelva. El que se está eliminando no (spec 2026-12-08 §2.8): si un arranque cae entre el purgador de Authorization y el
/// cierre, la siembra volvería a crear sus roles y su «Lista base».
/// </summary>
internal sealed class TenancyStartupSeedTenantSource(TenancyDbContext tenancy) : IStartupSeedTenantSource
{
    public async Task<IReadOnlyCollection<Guid>> ListTenantIdsAsync(CancellationToken cancellationToken)
    {
        // El id es un value object convertido: se materializa tipado y se desenvuelve fuera de la consulta.
        var ids = await tenancy.Tenants
            .AsNoTracking()
            .Where(tenant => !OpenDeletions().Contains(tenant.Id))
            .Select(tenant => tenant.Id)
            .ToListAsync(cancellationToken);
        return ids.ConvertAll(id => id.Value);
    }

    // Spec 2026-11-28 (plantillas de rol de bodega): los tenants con el módulo prendido hoy. Un módulo apagado no cuenta: sus
    // plantillas se siembran cuando se prenda.
    public async Task<IReadOnlyCollection<Guid>> ListTenantIdsWithModuleAsync(
        TenantModuleKey moduleKey,
        CancellationToken cancellationToken)
    {
        var ids = await tenancy.TenantModules
            .AsNoTracking()
            .Where(module => module.ModuleKey == moduleKey && module.Status == TenantModuleStatus.Active)
            .Where(module => !OpenDeletions().Contains(module.TenantId))
            .Select(module => module.TenantId)
            .ToListAsync(cancellationToken);
        return ids.ConvertAll(id => id.Value);
    }

    private IQueryable<TenantId> OpenDeletions() =>
        tenancy.TenantDeletions
            .Where(deletion => deletion.Status != TenantDeletionStatus.Completed)
            .Select(deletion => deletion.TenantId);
}
