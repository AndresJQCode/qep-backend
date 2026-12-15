using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// La autorización de las rutas de la cotización de proyecto con plan (spec 2026-12-15 §2): doble capa, como el resto del módulo.
/// La política de la ruta ya frena a quien no tiene el permiso, pero no al que lo tiene en otra empresa: el tenant de la ruta y el
/// permiso se revalidan acá (403, nunca 404), y después la capacidad <c>projects</c> (403 <c>tenancy.module_not_enabled</c>). Los
/// permisos de Proyectos son de núcleo justamente para que con el módulo apagado se llegue hasta acá y el 403 lleve ese código.
/// </summary>
internal static class ProjectQuotationAccess
{
    public static async Task EnsureReaderAsync(
        IExecutionContext executionContext, ITenantModules tenantModules, Guid tenantId, CancellationToken cancellationToken)
    {
        QuotationsAuthorization.EnsureAuthorized(executionContext, tenantId, QuotationsPermissions.ProjectRead);
        await TenantModuleGuard.EnsureEnabledAsync(tenantModules, tenantId, TenantModuleKeys.Projects, cancellationToken);
    }

    public static async Task EnsureManagerAsync(
        IExecutionContext executionContext, ITenantModules tenantModules, Guid tenantId, CancellationToken cancellationToken)
    {
        QuotationsAuthorization.EnsureAuthorized(executionContext, tenantId, QuotationsPermissions.ProjectManage);
        await TenantModuleGuard.EnsureEnabledAsync(tenantModules, tenantId, TenantModuleKeys.Projects, cancellationToken);
    }

    /// <summary>La tarifa, el sugerido y el precio son dato comercial: sólo los ve quien gestiona (CA-2). Calco de
    /// <c>ProjectsAuthorization.CanSeeRates</c>.</summary>
    public static bool CanSeePricing(IExecutionContext executionContext) =>
        executionContext.HasPermission(QuotationsPermissions.ProjectManage);
}
