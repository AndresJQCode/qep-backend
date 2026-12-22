using Modules.Tenancy.Domain;

namespace Modules.Authorization.Application;

/// <summary>
/// Los tenants que una siembra del arranque tiene que revisar: la de roles (<see cref="TenantRoleSeeder"/>) y la de «Lista base»
/// de Mayorista. Lo implementa Bootstrapper: Authorization no lee las tablas de Tenancy.
/// </summary>
public interface IStartupSeedTenantSource
{
    /// <summary>
    /// Todos los tenants, en cualquier estado (también los suspendidos), menos los que tienen una eliminación abierta. Alimenta la
    /// siembra de roles y la de «Lista base».
    /// </summary>
    Task<IReadOnlyCollection<Guid>> ListTenantIdsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Los tenants que tienen ese módulo en estado <c>Active</c> (spec 2026-11-28), menos los que tienen una eliminación abierta.
    /// Alimenta las plantillas de rol por módulo y la siembra de «Lista base» (módulo <c>wholesale</c>).
    /// </summary>
    Task<IReadOnlyCollection<Guid>> ListTenantIdsWithModuleAsync(TenantModuleKey moduleKey, CancellationToken cancellationToken);
}
