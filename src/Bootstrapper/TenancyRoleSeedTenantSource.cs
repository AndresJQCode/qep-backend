using Microsoft.EntityFrameworkCore;
using Modules.Authorization.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// Tenancy → Authorization (spec 2026-11-25, roles por tenant): los tenants que la siembra del arranque revisa, en cualquier
/// estado. Un tenant suspendido también necesita sus roles para cuando vuelva.
/// </summary>
internal sealed class TenancyRoleSeedTenantSource(TenancyDbContext tenancy) : IRoleSeedTenantSource
{
    public async Task<IReadOnlyCollection<Guid>> ListTenantIdsAsync(CancellationToken cancellationToken)
    {
        // El id es un value object convertido: se materializa tipado y se desenvuelve fuera de la consulta.
        var ids = await tenancy.Tenants
            .AsNoTracking()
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
            .Select(module => module.TenantId)
            .ToListAsync(cancellationToken);
        return ids.ConvertAll(id => id.Value);
    }
}
