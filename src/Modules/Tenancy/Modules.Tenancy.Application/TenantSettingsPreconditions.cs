using BuildingBlocks.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

/// <summary>
/// El If-Match de una escritura de <c>/settings</c>: la <see cref="Tenant.Version"/> en las rutas de siempre, el etag
/// de la sección en las rutas por sección (spec 2026-11-30). Las dos fallan igual: 412 <c>concurrency.conflict</c>.
/// </summary>
internal static class TenantSettingsPreconditions
{
    public static void EnsureVersion(Tenant tenant, long expectedVersion)
    {
        if (tenant.Version != expectedVersion)
        {
            throw Conflict();
        }
    }

    public static void EnsureSection(Tenant tenant, TenantSettingsSection section, string expectedETag)
    {
        if (!string.Equals(TenantSettingsSectionETags.Of(tenant, section), expectedETag, StringComparison.Ordinal))
        {
            throw Conflict();
        }
    }

    /// <summary>El logo: con el etag de <c>identity</c> (rutas <c>/identity/logo</c>) manda el etag; sin él, la
    /// versión (rutas <c>/logo</c>).</summary>
    public static void EnsureLogo(Tenant tenant, long expectedVersion, string? expectedIdentityETag)
    {
        if (expectedIdentityETag is null)
        {
            EnsureVersion(tenant, expectedVersion);
        }
        else
        {
            EnsureSection(tenant, TenantSettingsSection.Identity, expectedIdentityETag);
        }
    }

    private static RequestConcurrencyException Conflict() =>
        new("concurrency.conflict", "Tenant settings changed after they were loaded.");
}
