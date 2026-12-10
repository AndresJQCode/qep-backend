using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

public interface ITenantRepository
{
    Task<Tenant?> GetAsync(TenantId id, CancellationToken cancellationToken);

    void Add(Tenant tenant);

    /// <summary>Borrado físico: sólo lo usa el cierre de la eliminación de una empresa (spec 2026-12-08).</summary>
    void Remove(Tenant tenant);
}
