using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

/// <summary>La empresa que atiende una página pública.</summary>
public sealed record ServedPublicTenant(Guid TenantId, string Slug, string Name);

/// <summary>
/// Del slug de la ruta a la empresa que se atiende en una página pública, o <c>null</c>: slug normalizado y dentro de los límites de
/// <see cref="TenantSlugs"/> → empresa <c>Active</c> → módulo prendido. Lo comparten las páginas de cotización de proyecto, de Soporte y de la
/// prefactura (tarjeta 662). Devuelve <c>null</c> y no lanza para que cada página responda su propio 404, igual para toda causa. Falla
/// CERRADO: una empresa sin fila de módulos tampoco se sirve. No lee el contexto de ejecución ni la sesión: el tenant sale del slug.
/// </summary>
public sealed class PublicTenantResolver(
    ITenantSlugDirectory slugs,
    ITenantDirectory tenants,
    ITenantModules tenantModules)
{
    public async Task<ServedPublicTenant?> FindServedAsync(string? slug, TenantModuleKey module, CancellationToken cancellationToken)
    {
        // Un slug fuera de los límites de Tenancy no puede existir y no vale una consulta.
        var normalized = slug?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(normalized) || normalized.Length is < TenantSlugs.MinLength or > TenantSlugs.MaxLength)
        {
            return null;
        }

        if (await slugs.FindIdBySlugAsync(normalized, cancellationToken) is not { } tenantId
            || await tenants.GetStatusAsync(tenantId, cancellationToken) != TenantStatus.Active)
        {
            return null;
        }

        var modules = await tenantModules.FindAsync(tenantId.Value, cancellationToken);
        if (modules is null || !modules.IsEnabled(module))
        {
            return null;
        }

        return await tenants.GetDisplayNameAsync(tenantId, cancellationToken) is { } name
            ? new ServedPublicTenant(tenantId.Value, normalized, name)
            : null;
    }
}
