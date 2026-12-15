using BuildingBlocks.Application;
using Modules.Quotations.Domain;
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

    /// <summary>
    /// Quién edita el alcance y lo pasa a precio (CA-1): quien gestiona (<c>projects.manage</c>) o, con sólo <c>projects.read</c>, el
    /// estimador de esa cotización. Cualquier otro lector es <c>403 authorization.denied</c>, nunca 404: la política de la ruta deja
    /// pasar a todo el que lee, así que la regla fina vive acá. Devuelve el miembro que actúa, para firmar el cambio.
    /// </summary>
    public static async Task<MemberId> EnsureScopeEditorAsync(
        IExecutionContext executionContext,
        IMembershipDirectory membershipDirectory,
        Quotation quotation,
        CancellationToken cancellationToken)
    {
        var member = await QuotationAdvisorResolver.ResolveAsync(
            membershipDirectory, executionContext, quotation.TenantId, cancellationToken);
        if (CanSeePricing(executionContext) || quotation.ProjectEstimatorId?.Value == member.Value)
        {
            return member;
        }

        throw new RequestForbiddenException(
            "authorization.denied",
            "Only the estimator of the quotation, or whoever manages project quotations, can edit its scope.");
    }

    /// <summary>La tarifa, el sugerido y el precio son dato comercial: sólo los ve quien gestiona (CA-2). Calco de
    /// <c>ProjectsAuthorization.CanSeeRates</c>.</summary>
    public static bool CanSeePricing(IExecutionContext executionContext) =>
        executionContext.HasPermission(QuotationsPermissions.ProjectManage);
}
