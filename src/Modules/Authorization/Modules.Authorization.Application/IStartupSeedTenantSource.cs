using Modules.Tenancy.Domain;

namespace Modules.Authorization.Application;

/// <summary>
/// Los tenants que una siembra del arranque tiene que revisar: la de roles (<see cref="TenantRoleSeeder"/>) y la de «Lista base»
/// de Mayorista. Lo implementa Bootstrapper: Authorization no lee las tablas de Tenancy.
/// </summary>
public interface IStartupSeedTenantSource
{
    /// <summary>Todos los tenants, en cualquier estado.</summary>
    Task<IReadOnlyCollection<Guid>> ListTenantIdsAsync(CancellationToken cancellationToken);

    /// <summary>Los tenants que tienen ese módulo en estado <c>Active</c> (spec 2026-11-28).</summary>
    Task<IReadOnlyCollection<Guid>> ListTenantIdsWithModuleAsync(TenantModuleKey moduleKey, CancellationToken cancellationToken);
}
