using Microsoft.EntityFrameworkCore;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Infrastructure.Persistence;

/// <summary>Spec 2026-12-05: una consulta, sin tracking. Mira sólo la columna, no el estado de la fila: el GET devuelve lo guardado.</summary>
internal sealed class TenantModuleMenuVisibility(TenancyDbContext dbContext) : ITenantModuleMenuVisibility
{
    public async Task<IReadOnlySet<TenantModuleKey>> ListHiddenAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var id = new TenantId(tenantId);
        var keys = await dbContext.TenantModules.AsNoTracking()
            .Where(module => module.TenantId == id && module.HiddenInMenu)
            .Select(module => module.ModuleKey)
            .ToListAsync(cancellationToken);
        return keys.ToHashSet();
    }
}
