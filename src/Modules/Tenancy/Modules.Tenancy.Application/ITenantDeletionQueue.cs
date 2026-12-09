namespace Modules.Tenancy.Application;

/// <summary>La cola del proceso de eliminación sobre <c>tenancy.tenant_deletions</c>: cada escritura se commitea sola.</summary>
// CA1711: el analizador asume que «Queue» implica heredar de System.Collections.Queue; acá es el nombre del spec, como
// IShopifyCityCorrectionJobQueue.
#pragma warning disable CA1711
public interface ITenantDeletionQueue
#pragma warning restore CA1711
{
    /// <summary>Las <c>Running</c> sin reclamo vivo.</summary>
    Task<IReadOnlyList<Guid>> ListPendingAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken);

    /// <summary>Reclama y consume un intento; devuelve su número, o null si otro la tiene o ya no está <c>Running</c>.</summary>
    Task<int?> TryClaimAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>La deja <c>Failed</c> con el error del último intento, si sigue <c>Running</c>.</summary>
    Task MarkFailedAsync(Guid id, string lastError, CancellationToken cancellationToken);
}
