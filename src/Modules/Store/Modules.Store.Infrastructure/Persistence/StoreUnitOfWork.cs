using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Store.Application;
using Modules.Store.Domain;

namespace Modules.Store.Infrastructure.Persistence;

/// <summary>
/// Traduce los errores de base por nombre de índice, nunca por <c>SqlState</c> solo (precedente <c>TenancyUnitOfWork</c>).
/// Vive acá y no en Application, que no referencia EF Core.
/// </summary>
internal sealed class StoreUnitOfWork(StoreDbContext dbContext) : IStoreUnitOfWork
{
    private const string SlugIndex = "IX_stores_slug";

    // Otro tenant puede ser dueño del hostname (una fila Custom): la PK de dominios es la garantía global.
    private const string DomainPrimaryKey = "PK_store_domains";

    // Dos primeras escrituras concurrentes de los ajustes: la segunda choca con la PK. Es la misma carrera que un If-Match viejo.
    private const string StorePrimaryKey = "PK_stores";

    // El código que ya responde la validación de la cuenta de cobro de una moneda (contrato A de StoreBillingAccounts, en
    // Bootstrapper; Store no ve Quotations): la compañía que no existe es un 404. La carrera con su borrado responde igual.
    private const string BillingCompanyNotFoundCode = "quotation.billing.company_not_found";

    // Spec 2026-12-12: la cuenta de cobro de cada moneda nombra una compañía sin llave foránea (store.store_currencies.
    // billing_company_id). Guardar una moneda nueva, o con otra compañía, toma el candado compartido de esa compañía y comprueba
    // que siga existiendo (ReferenceLock.SaveHoldingAsync): si el borrado ganó la carrera, aquí no se guarda nada. La referencia
    // vive en una dependiente (OwnsMany Currencies → OwnsOne BillingAccount) y el tenant sale de los ajustes.
    private static readonly OwnedReferenceSource[] CompanyReferenceSources =
    [
        new(
            typeof(OnlineStore),
            [nameof(OnlineStore.Currencies), nameof(StoreCurrency.BillingAccount)],
            nameof(StoreBillingAccount.CompanyId),
            BillingCompanyNotFoundCode),
    ];

    private Task<int> SaveHoldingCompanyReferencesAsync(CancellationToken cancellationToken) =>
        CompanyReferenceLock.Protocol.SaveHoldingAsync(
            dbContext,
            ReferenceLock.Collect(dbContext.ChangeTracker, Array.Empty<ReferenceSource>(), CompanyReferenceSources),
            reference => new ResourceNotFoundException(
                BillingCompanyNotFoundCode, $"Company '{reference.Id}' was not found in this tenant."),
            cancellationToken);

    public async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await SaveHoldingCompanyReferencesAsync(cancellationToken);
        }
        // Primero: DbUpdateConcurrencyException hereda de DbUpdateException. Los ajustes de la tienda llevan ETag: es un 412.
        catch (DbUpdateConcurrencyException exception)
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The store settings changed while the update was being committed.",
                exception);
        }
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, StorePrimaryKey))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The store settings were created by another request.",
                exception);
        }
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, SlugIndex, DomainPrimaryKey))
        {
            throw new ResourceConflictException(
                StoreErrorCodes.SlugTaken,
                "The store address is already in use.",
                exception);
        }
    }
}
