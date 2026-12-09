using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

public interface ITenantDeletionRepository
{
    void Add(TenantDeletion deletion);

    /// <summary>La eliminación abierta (<c>Running</c> o <c>Failed</c>) de la empresa, seguida por el contexto; null si no hay.
    /// A lo sumo hay una: la sostiene el índice único parcial.</summary>
    Task<TenantDeletion?> FindOpenAsync(TenantId tenantId, CancellationToken cancellationToken);
}
