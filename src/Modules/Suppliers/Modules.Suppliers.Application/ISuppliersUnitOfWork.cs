namespace Modules.Suppliers.Application;

public interface ISuppliersUnitOfWork
{
    Task SaveChangesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Olvida todo lo pendiente del intento que falló (la fila que chocó con un índice y su auditoría). Lo usa
    /// <see cref="SupplierLinking"/> antes de releer: sin esto, el siguiente <see cref="SaveChangesAsync"/> volvería a mandar
    /// el insert que ya chocó.
    /// </summary>
    void DiscardPendingChanges();

    /// <summary>Abre una transacción sobre la conexión del contexto del módulo. Sin confirmarla, se revierte al liberarla.</summary>
    Task<ISuppliersTransaction> BeginTransactionAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Toma en exclusiva el candado de las referencias al proveedor (el que cada orden de compra toma compartido al guardar):
    /// espera a las órdenes en vuelo y no deja entrar otras hasta que termine la transacción. Exige una transacción abierta.
    /// </summary>
    Task LockSupplierReferencesAsync(Guid tenantId, Guid supplierId, CancellationToken cancellationToken);
}

public interface ISuppliersTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken cancellationToken);
}
