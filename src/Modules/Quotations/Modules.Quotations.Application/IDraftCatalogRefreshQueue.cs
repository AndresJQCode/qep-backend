namespace Modules.Quotations.Application;

/// <summary>Un borrador por actualizar desde el catálogo (spec 903 §3.2).</summary>
/// <param name="RequestedAt">El último cambio que lo encoló.</param>
/// <param name="Attempts">Cuántas veces falló desde ese cambio.</param>
public sealed record DraftCatalogRefresh(Guid QuotationId, Guid TenantId, DateTimeOffset RequestedAt, int Attempts);

/// <summary>La cola de borradores por actualizar, una fila por borrador, así que varios cambios seguidos se juntan.</summary>
// CA1711: el mismo caso que IExportJobQueue: es una cola de trabajo, no una System.Collections.Queue.
#pragma warning disable CA1711
public interface IDraftCatalogRefreshQueue
#pragma warning restore CA1711
{
    /// <summary>Encola los borradores vivos del tenant con alguna de esas variantes; <c>null</c>, todos. Devuelve cuántos.</summary>
    Task<int> EnqueueAsync(Guid tenantId, IReadOnlyList<Guid>? variantIds, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>Las vencidas, sin tomarlas: máximo 10 por tenant y 50 en total.</summary>
    Task<IReadOnlyList<DraftCatalogRefresh>> ListDueAsync(DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>Toma y borra la fila en la transacción abierta; <c>false</c> si otro la tiene o ya no está.</summary>
    Task<bool> TryTakeAsync(Guid quotationId, CancellationToken cancellationToken);

    /// <summary>Suma un intento y la aplaza, salvo que un cambio posterior a <paramref name="failed"/> la haya vuelto a encolar.</summary>
    Task RescheduleAsync(DraftCatalogRefresh failed, DateTimeOffset nextAttemptAt, CancellationToken cancellationToken);

    /// <summary>Quita la fila sin actualizar el borrador, salvo que un cambio posterior a <paramref name="failed"/> la haya
    /// vuelto a encolar.</summary>
    Task DiscardAsync(DraftCatalogRefresh failed, CancellationToken cancellationToken);
}
