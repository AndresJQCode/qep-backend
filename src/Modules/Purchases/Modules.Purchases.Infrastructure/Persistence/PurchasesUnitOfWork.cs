using System.Data;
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
    }

    // Spec 2026-12-08: el lado del escritor de SupplierReferenceLock. Una orden nueva, o que cambia de proveedor, toma el
    // compartido de ese proveedor y después, en sentencia aparte, comprueba que siga: si el borrado ganó la carrera, el candado
    // espera su commit y aquí no se guarda nada. Los demás guardados no cambian el proveedor y no lo toman.
    private async Task SaveHoldingSupplierReferencesAsync(CancellationToken cancellationToken)
    {
        // Ordenados para tomar los candados siempre en el mismo orden.
        var references = dbContext.ChangeTracker.Entries<PurchaseOrder>()
            .Where(entry => entry.State == EntityState.Added
                || (entry.State == EntityState.Modified && entry.Property(order => order.SupplierId).IsModified))
            .Select(entry => (entry.Entity.TenantId, entry.Entity.SupplierId))
            .Distinct()
            .Order()
            .ToList();
        if (references.Count == 0)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return;
        }

        // Sin transacción (el PUT) se abre aquí: la que abriría SaveChanges empieza después de los candados.
        await using var own = dbContext.Database.CurrentTransaction is null
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken)
            : null;
        var isolation = dbContext.Database.CurrentTransaction!.GetDbTransaction().IsolationLevel;
        if (isolation is not (IsolationLevel.ReadCommitted or IsolationLevel.Unspecified))
        {
            throw new InvalidOperationException(
                $"The supplier reference lock needs a READ COMMITTED transaction; this one is {isolation}.");
        }

        foreach (var (tenantId, supplierId) in references)
        {
            await dbContext.Database.ExecuteSqlAsync(SupplierReferenceLock.Shared(tenantId, supplierId), cancellationToken);
            if (!await dbContext.Database
                .SqlQuery<bool>(SupplierReferenceLock.Exists(tenantId, supplierId))
                .SingleAsync(cancellationToken))
            {
                throw new ResourceNotFoundException("suppliers.supplier.not_found", $"Supplier '{supplierId}' was not found.");
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        if (own is not null)
        {
            await own.CommitAsync(cancellationToken);
        }
    }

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
