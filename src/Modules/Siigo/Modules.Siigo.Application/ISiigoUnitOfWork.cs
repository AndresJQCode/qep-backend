namespace Modules.Siigo.Application;

/// <summary>Guarda la configuración y su auditoría en una sola transacción. La implementación traduce los índices
/// únicos por nombre y la concurrencia, en Infrastructure (Application no referencia EF Core ni Npgsql).</summary>
public interface ISiigoUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken cancellationToken);

    /// <summary>Abre una transacción explícita sobre la conexión del módulo; <see cref="SaveChangesAsync"/> se suma a ella.</summary>
    Task<ISiigoTransaction> BeginTransactionAsync(CancellationToken cancellationToken);
}

/// <summary>Se confirma con <see cref="CommitAsync"/>; disponerla sin commit hace rollback, que además suelta los candados que haya
/// tomado.</summary>
public interface ISiigoTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken cancellationToken);
}
