using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;
using Npgsql;

namespace Modules.Purchases.Infrastructure.Persistence;

internal sealed class PurchasesUnitOfWork(PurchasesDbContext dbContext) : IPurchasesUnitOfWork
{
    public async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await SaveHoldingSupplierReferencesAsync(cancellationToken);
        }
        // Traducido acá y no en Application, que no referencia EF Core.
        catch (DbUpdateConcurrencyException exception)
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The purchase order changed while the update was being committed.",
                exception);
        }
        // Por nombre de índice y no por 23505 (precedente TenancyUnitOfWork). El contador serializa las altas, así que dos órdenes
        // con el mismo número son un bug del contador: un 500 que se ve, no un 422 que lo esconde.
        catch (DbUpdateException exception) when (IsUniqueViolation(exception, PurchasesDbContext.OrderNumberIndex))
        {
            throw new InvalidOperationException(
                "Two purchase orders got the same number; the order number counter is broken.", exception);
        }
        // Spec 2026-12-03: dos PUT que crean el ajuste del tenant a la vez (los dos leyeron «sin fila», versión 0): la perdedora es el
        // mismo 412 de una versión vieja, no un 500. Por nombre de la clave primaria y no sólo por 23505.
        catch (DbUpdateException exception) when (IsUniqueViolation(exception, PurchasesDbContext.SettingsPrimaryKey))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict", "The purchases settings were created by another request.", exception);
        }
        // Tarjeta 611, CA-3: dos altas a la vez del mismo producto del proveedor (sin fila que bloquear, las dos insertan) y el
        // índice único decide. Por nombre de índice: hay dos únicos en la tabla y devolver el código equivocado manda a corregir
        // el campo equivocado.
        catch (DbUpdateException exception) when (IsUniqueViolation(exception, PurchasesDbContext.SupplierProductLinkIndex))
        {
            throw new SupplierProductLinkConflictException(exception);
        }
        // Tarjeta 615: un proveedor externo tiene un solo vínculo por variante propia. Choca igual que el del mayorista: 409.
        catch (DbUpdateException exception) when (IsUniqueViolation(exception, PurchasesDbContext.SupplierProductExternalIndex))
        {
            throw new SupplierProductLinkConflictException(exception);
        }
        // Tarjeta 615, CA-2: dos preferidos de la misma variante (el candado de la variante lo evita; el índice es la última red).
        // Es la misma respuesta que una versión vieja: quien recibe el 412 relee la lista y elige otra vez, nunca un 500.
        catch (DbUpdateException exception) when (IsUniqueViolation(exception, PurchasesDbContext.SupplierProductPreferredIndex))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict", "Another supplier was marked as the preferred one at the same time.", exception);
        }
        // El código propio que eligió otro vínculo pendiente: se marca en el campo del código.
        catch (DbUpdateException exception) when (IsUniqueViolation(exception, PurchasesDbContext.SupplierProductNewCodeIndex))
        {
            throw new OwnCodeTakenException(exception);
        }
    }

    // Spec 2026-12-08: el lado del escritor de SupplierReferenceLock. Una orden nueva, o que cambia de proveedor, toma el
    // compartido de ese proveedor y comprueba que siga (ReferenceLock.SaveHoldingAsync): si el borrado ganó la carrera, aquí no
    // se guarda nada. Los demás guardados no cambian el proveedor y no lo toman.
    private static readonly ReferenceSource OrderSupplier =
        new(typeof(PurchaseOrder), nameof(PurchaseOrder.SupplierId), PurchasesConflicts.SupplierNotFoundCode);

    // Tarjeta 611: el producto del proveedor también escribe supplier_id. Un vínculo nuevo, o que cambia de proveedor, toma el mismo
    // compartido: sin él, el borrado del proveedor podría ganar la carrera y dejar el vínculo colgando (mayorista-compras.md).
    private static readonly ReferenceSource LinkSupplier =
        new(typeof(SupplierProduct), nameof(SupplierProduct.SupplierId), PurchasesConflicts.SupplierNotFoundCode);

    private Task<int> SaveHoldingSupplierReferencesAsync(CancellationToken cancellationToken) =>
        SupplierReferenceLock.Protocol.SaveHoldingAsync(
            dbContext,
            ReferenceLock.Collect(dbContext.ChangeTracker, OrderSupplier, LinkSupplier),
            reference => PurchasesConflicts.SupplierNotFound(reference.Id),
            cancellationToken);

    // Copia de SupportUnitOfWork.BeginTransactionAsync: el Dispose sin Commit deshace todo, también el número emitido.
    public async Task<IPurchasesTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
        new PurchasesTransaction(await dbContext.Database.BeginTransactionAsync(cancellationToken));

    private static bool IsUniqueViolation(DbUpdateException exception, string constraintName) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } postgres
        && string.Equals(postgres.ConstraintName, constraintName, StringComparison.Ordinal);

    private sealed class PurchasesTransaction(IDbContextTransaction transaction) : IPurchasesTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken) => transaction.CommitAsync(cancellationToken);

        public ValueTask DisposeAsync() => transaction.DisposeAsync();
    }
}
