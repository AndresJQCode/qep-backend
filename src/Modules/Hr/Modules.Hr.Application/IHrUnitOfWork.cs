namespace Modules.Hr.Application;

public interface IHrUnitOfWork
{
    Task SaveChangesAsync(CancellationToken cancellationToken);

    /// <summary>Abre una transacción explícita sobre la conexión del módulo. Sin confirmarla, se revierte al liberarla.</summary>
    Task<IHrTransaction> BeginTransactionAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Toma el candado del árbol de cargos de este tenant hasta que termine la transacción en curso: quien llega mientras tanto espera
    /// y, al leer la lista, ya ve lo que la otra confirmó. Exige una transacción abierta: el candado se suelta con ella.
    /// </summary>
    Task LockPositionTreeAsync(Guid tenantId, CancellationToken cancellationToken);
}

public interface IHrTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken cancellationToken);
}
