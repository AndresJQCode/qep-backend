using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

public interface ITenantDeletionRepository
{
    void Add(TenantDeletion deletion);

    /// <summary>La eliminación abierta (<c>Running</c> o <c>Failed</c>) de la empresa, seguida por el contexto; null si no hay.
    /// A lo sumo hay una: la sostiene el índice único parcial.</summary>
    Task<TenantDeletion?> FindOpenAsync(TenantId tenantId, CancellationToken cancellationToken);

    /// <summary>Seguida por el contexto; null si no existe.</summary>
    Task<TenantDeletion?> FindAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Marca para borrar, en la misma unidad de trabajo, el historial de ajustes de la empresa: es una proyección de
    /// Infrastructure sin FK a <c>tenants</c>, así que la cascada no la alcanza.</summary>
    Task RemoveSettingsChangeLogAsync(TenantId tenantId, CancellationToken cancellationToken);
}
