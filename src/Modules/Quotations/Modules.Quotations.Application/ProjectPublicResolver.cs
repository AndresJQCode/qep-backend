using BuildingBlocks.Application;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Quotations.Application;

/// <summary>La empresa que atiende la página pública de una cotización de proyecto.</summary>
public sealed record ProjectPublicTenant(Guid TenantId, string Slug, string Name);

/// <summary>
/// Del slug de la ruta a la empresa que atiende el grupo público de cotizaciones de proyecto (spec 2026-12-15 de envío, D-3; calco de
/// <c>SupportPublicResolver.ServedTenantAsync</c>): slug normalizado y dentro de los límites de <c>Tenant.ValidateSlug</c> → empresa
/// <c>Active</c> → módulo <c>projects</c> prendido. Un slug que no es de nadie, una empresa inactiva y el módulo apagado dan el mismo
/// 404 <c>quotation.approval.not_found</c>, con el mismo cuerpo que un token que no existe (<see cref="ApprovalNotFound"/>): quien
/// sondea no distingue una causa de otra. Falla CERRADO: una empresa sin fila de módulos tampoco se sirve (no es
/// <c>ProjectModuleGuard</c>, que con fila nula deja pasar por el stub). No lee el contexto de ejecución ni la sesión: el grupo es
/// anónimo y el tenant sale del slug.
/// </summary>
public sealed class ProjectPublicResolver(
    ITenantSlugDirectory slugs,
    ITenantDirectory tenants,
    ITenantModules tenantModules)
{
    // Los límites de Tenant.ValidateSlug: un slug fuera de ellos no puede existir y no vale una consulta.
    private const int SlugMinLength = 3;

    private const int SlugMaxLength = 63;

    public async Task<ProjectPublicTenant> ServedTenantAsync(string? slug, CancellationToken cancellationToken)
    {
        var normalized = slug?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(normalized) || normalized.Length is < SlugMinLength or > SlugMaxLength)
        {
            throw ApprovalNotFound();
        }

        var tenantId = await slugs.FindIdBySlugAsync(normalized, cancellationToken) ?? throw ApprovalNotFound();
        if (await tenants.GetStatusAsync(tenantId, cancellationToken) != TenantStatus.Active)
        {
            throw ApprovalNotFound();
        }

        var modules = await tenantModules.FindAsync(tenantId.Value, cancellationToken);
        if (modules is null || !modules.IsEnabled(TenantModuleKeys.Projects))
        {
            throw ApprovalNotFound();
        }

        var name = await tenants.GetDisplayNameAsync(tenantId, cancellationToken) ?? throw ApprovalNotFound();
        return new ProjectPublicTenant(tenantId.Value, normalized, name);
    }

    /// <summary>El único 404 de la página pública, para toda causa (token mal formado, inexistente, de otra empresa, de una empresa
    /// inactiva o sin el módulo, cotización sin plan): el cuerpo es idéntico salvo el <c>traceId</c> (CA-2).</summary>
    internal static ResourceNotFoundException ApprovalNotFound() =>
        new(ProjectErrors.ApprovalNotFound, "The approval link was not found.");
}
