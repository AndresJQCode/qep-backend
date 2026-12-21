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
    public static Task EnsureAsync(
        IExecutionContext executionContext, ITenantModules tenantModules, Guid tenantId, string permission, CancellationToken cancellationToken) =>
        EnsureAnyAsync(executionContext, tenantModules, tenantId, [permission], cancellationToken);

    /// <summary>La misma regla que la política <see cref="ProjectsPolicies.TimeEntryWrite"/>: <c>projects.work</c> o <c>projects.manage</c>.
    /// Editar o borrar un registro ajeno lo decide además el handler (<see cref="NotOwner"/>).</summary>
    public static Task EnsureCanWriteTimeEntryAsync(
        IExecutionContext executionContext, ITenantModules tenantModules, Guid tenantId, CancellationToken cancellationToken) =>
        EnsureAnyAsync(executionContext, tenantModules, tenantId, [ProjectsPermissions.Work, ProjectsPermissions.Manage], cancellationToken);

    private static async Task EnsureAnyAsync(
        IExecutionContext executionContext,
        ITenantModules tenantModules,
        Guid tenantId,
        IReadOnlyList<string> permissions,
        CancellationToken cancellationToken)
    {
        if (executionContext.TenantId.Value != tenantId || !permissions.Any(executionContext.HasPermission))
        {
            throw Denied();
        }

        await TenantModuleGuard.EnsureEnabledAsync(tenantModules, tenantId, TenantModuleKeys.Projects, cancellationToken);
    }

    /// <summary>La tarifa por hora es dato comercial sensible, así que sólo la ve quien puede gestionar y por eso
    /// reutiliza <see cref="CanManage"/>. Calco de <c>CatalogCostAccess.CanRead</c>.</summary>
    public static bool CanSeeRates(IExecutionContext executionContext) => CanManage(executionContext);

    /// <summary>Quien gestiona proyectos (<c>projects.manage</c>) ve además lo que sólo a él le toca: las cotizaciones aprobadas que esperan
    /// su proyecto y las tarifas (<see cref="CanSeeRates"/>). La regla vive acá, en el método de nombre general.</summary>
    public static bool CanManage(IExecutionContext executionContext) =>
        executionContext.HasPermission(ProjectsPermissions.Manage);

    /// <summary>Tocar el registro de tiempo de otra persona sin <c>projects.manage</c>: 403 con su propio código, no 404.</summary>
    public static RequestForbiddenException NotOwner() =>
        new("projects.time_entry.not_owner", "Only the author or a projects manager can change this time entry.");

    public static RequestForbiddenException Denied() =>
        new("authorization.denied", "The subject cannot perform this projects operation for this tenant.");
}
