using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Quotations.Application;

/// <summary>Si el módulo de tareas (<c>support</c>) está prendido en el espacio de trabajo (spec 2026-12-15 §2). Las tareas viven en Soporte
/// (decisión 4 de la necesidad): sin él, la pantalla no las ofrece y las rutas de tareas responden
/// <c>quotation.project.tasks_unavailable</c>. Con el espacio de trabajo simulado por el stub (sin conjunto de módulos) se ofrece, como
/// <see cref="ProjectModuleGuard"/>.</summary>
internal static class ProjectTaskAvailability
{
    public static async Task<bool> IsAvailableAsync(
        ITenantModules tenantModules, Guid tenantId, CancellationToken cancellationToken)
    {
        var set = await tenantModules.FindAsync(tenantId, cancellationToken);
        return set is null || set.IsEnabled(TenantModuleKeys.Support);
    }
}
