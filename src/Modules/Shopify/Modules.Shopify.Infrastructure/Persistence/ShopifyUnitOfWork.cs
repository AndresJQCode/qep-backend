using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Modules.Shopify.Application;
using Modules.Shopify.Domain;
using Npgsql;

namespace Modules.Shopify.Infrastructure.Persistence;

/// <summary>
/// Traduce los errores de base por nombre de índice, no sólo por SqlState (CLAUDE.md). El mismo pedido escrito a la vez por el
/// webhook y la conciliación choca con <c>IX_shopify_orders_connection_order</c>, y la tienda creada dos veces en su primer
/// contacto choca con <c>PK_stores</c>: en los dos casos ganó otra escritura, así que el perdedor recibe
/// <c>concurrency.conflict</c> y vuelve a leer la fila del ganador. La versión vieja de la tienda es el mismo código. Traducido acá
/// y no en Application, que no referencia Npgsql (ShopifyLayerTests).
/// </summary>
internal sealed class ShopifyUnitOfWork(ShopifyDbContext dbContext) : IShopifyUnitOfWork
{
    // Spec 2026-12-12: la cuenta de cobro de la tienda (shopify.stores.billing_company_id) nombra una compañía sin llave foránea.
    // Asignarla, o cambiar de compañía, toma el candado compartido de esa compañía y comprueba que siga existiendo
    // (ReferenceLock.SaveHoldingAsync): si el borrado ganó la carrera, aquí no se guarda nada y responde el código que ya devuelve
    // la validación previa (ValidatedBillingAsync). La referencia vive en una dependiente (OwnsOne Billing) y el tenant sale de la
    // tienda.
    private static readonly OwnedReferenceSource[] CompanyReferenceSources =
    [
        new(
            typeof(ShopifyStore),
            [nameof(ShopifyStore.Billing)],
            nameof(ShopifyBillingAccount.CompanyId),
            ShopifyErrorCodes.StoreBillingAccountNotFound),
    ];

    private Task<int> SaveHoldingCompanyReferencesAsync(CancellationToken cancellationToken) =>
        CompanyReferenceLock.Protocol.SaveHoldingAsync(
            dbContext,
            ReferenceLock.Collect(dbContext.ChangeTracker, Array.Empty<ReferenceSource>(), CompanyReferenceSources),
            reference => new ShopifyDomainException(
                reference.NotFoundCode, $"Company '{reference.Id}' was not found in this tenant."),
            cancellationToken);

    public async Task<int> SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await SaveHoldingCompanyReferencesAsync(cancellationToken);
        }
        // Primero: DbUpdateConcurrencyException hereda de DbUpdateException.
        catch (DbUpdateConcurrencyException exception)
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict", "The Shopify store changed while the operation was being committed.", exception);
        }
        // Spec 2026-11-14 §5: dos correcciones del mismo pedido encolaron a la vez su envío y ninguna vio el pendiente de la otra. Ganó
        // la otra: la perdedora recibe 412 y su pedido vuelve a leerse (el envío que quedó manda lo último del pedido igual).
        catch (DbUpdateException exception) when (IsUniqueViolation(exception, ShopifyDbContext.OrderPushMirrorPendingIndex))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict", "Another correction of this Shopify order was saved meanwhile; reload it.", exception);
        }
        // Spec 2026-11-13: el mismo nombre de línea personalizada ya está asociado en esa tienda. No es una carrera que se
        // reintente sino un 409 al asesor, con su propio código.
        catch (DbUpdateException exception) when (IsUniqueViolation(exception, ShopifyDbContext.CustomLineMappingConnectionTitleIndex))
        {
            throw new ResourceConflictException(
                ShopifyErrorCodes.CustomLineAlreadyMapped, "That custom line title is already mapped in this store.", exception);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception, ShopifyDbContext.OrderConnectionIndex))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict", "The Shopify order was written by another process meanwhile; reload it.", exception);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception, ShopifyDbContext.StorePrimaryKey))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict", "The Shopify store was created by another process meanwhile; reload it.", exception);
        }
        // Spec 2026-10-26: la importación y un reintento escribieron a la vez la huella del mismo sinónimo y destino. Con el
        // mismo código, ApplyAsync descarta, relee y ve la del ganador.
        catch (DbUpdateException exception) when (IsUniqueViolation(exception, ShopifyDbContext.CityCorrectionSynonymTargetIndex))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict", "The city correction was written by another process meanwhile; reload it.", exception);
        }
        // Spec 2026-11-17 §3: el webhook y la importación vincularon la misma variante (de Shopify o de QEP) a la vez. Ganó el
        // otro: el perdedor descarta, relee los vínculos y sigue con los del ganador.
        catch (DbUpdateException exception) when (
            IsUniqueViolation(exception, ShopifyDbContext.ProductLinkShopifyVariantIndex)
            || IsUniqueViolation(exception, ShopifyDbContext.ProductLinkVariantIndex))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict", "The Shopify variant was linked by another process meanwhile; reload it.", exception);
        }
        // Spec 2026-11-17 §5.2: una importación viva por tienda. No se reintenta: es el 409 del POST.
        catch (DbUpdateException exception) when (IsUniqueViolation(exception, ShopifyDbContext.ProductImportLiveIndex))
        {
            throw new ResourceConflictException(
                ShopifyErrorCodes.ProductsImportRunning, "A product import of this store is already running.", exception);
        }
    }

    public void DiscardPendingChanges() => dbContext.ChangeTracker.Clear();

    public async Task<IShopifyTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
        new ShopifyTransaction(await dbContext.Database.BeginTransactionAsync(cancellationToken));

    public Task LockCitySynonymAsync(Guid synonymId, CancellationToken cancellationToken)
    {
        // Fuera de una transacción el candado se soltaría al terminar la sentencia y no serializaría nada.
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("LockCitySynonymAsync requires an open transaction (BeginTransactionAsync).");
        }

        // El mismo texto que 'shopify.city-synonym:' || synonym_id::text en SQL (un Guid se formatea como el uuid de Postgres): un
        // candado tomado desde SQL crudo con esa expresión es el mismo candado.
        var key = $"shopify.city-synonym:{synonymId}";
        return dbContext.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken);
    }

    public Task LockProductAsync(Guid connectionId, long shopifyProductId, CancellationToken cancellationToken)
    {
        // Fuera de una transacción el candado se soltaría al terminar la sentencia y no serializaría nada.
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("LockProductAsync requires an open transaction (BeginTransactionAsync).");
        }

        var key = ShopifyProductLock.Key(connectionId, shopifyProductId);
        return dbContext.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock({ShopifyProductLock.Namespace}, hashtext({key}))", cancellationToken);
    }

    private static bool IsUniqueViolation(DbUpdateException exception, string constraintName) =>
        exception.InnerException is PostgresException postgres
        && postgres.SqlState == PostgresErrorCodes.UniqueViolation
        && string.Equals(postgres.ConstraintName, constraintName, StringComparison.Ordinal);

    private sealed class ShopifyTransaction(IDbContextTransaction transaction) : IShopifyTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken) => transaction.CommitAsync(cancellationToken);

        // Disponer sin commit hace rollback, y el rollback es lo que suelta los candados.
        public ValueTask DisposeAsync() => transaction.DisposeAsync();
    }
}
