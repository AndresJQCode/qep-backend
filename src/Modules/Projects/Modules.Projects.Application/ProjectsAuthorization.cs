using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Projects.Application;

/// <summary>Calco de <c>LoansAuthorization</c>: tenant de la ruta distinto del activo, o permiso faltante → 403
/// <c>authorization.denied</c>, nunca 404. Después, la capacidad <c>projects</c> → 403 <c>tenancy.module_not_enabled</c>. Los permisos
/// de Proyectos son de núcleo (<c>RequiredModules: []</c>) justamente para que con el módulo apagado llegue hasta acá y el 403 lleve
/// ese código: con <c>RequiredModules: [Projects]</c> <c>ModuleEntitlementMask</c> quita el permiso antes y el 403 sale sin él.</summary>
internal static class ProjectsAuthorization
{
    public static async Task EnsureAsync(
        IExecutionContext executionContext, ITenantModules tenantModules, Guid tenantId, string permission, CancellationToken cancellationToken)
    {
        if (executionContext.TenantId.Value != tenantId || !executionContext.HasPermission(permission))
        {
            throw Denied();
        }

        await TenantModuleGuard.EnsureEnabledAsync(tenantModules, tenantId, TenantModuleKeys.Projects, cancellationToken);
    }

    /// <summary>La tarifa por hora es dato comercial sensible: sólo la ve quien puede gestionar. Calco de <c>CatalogCostAccess.CanRead</c>.</summary>
    public static bool CanSeeRates(IExecutionContext executionContext) =>
        executionContext.HasPermission(ProjectsPermissions.Manage);

    /// <summary>Quien gestiona proyectos ve además lo que sólo a él le toca (las cotizaciones aprobadas que esperan su proyecto). No se
    /// reutiliza <see cref="CanSeeRates"/>: su nombre dice tarifas.</summary>
    public static bool CanManage(IExecutionContext executionContext) =>
        executionContext.HasPermission(ProjectsPermissions.Manage);

    public static RequestForbiddenException Denied() =>
        new("authorization.denied", "The subject cannot perform this projects operation for this tenant.");
}
