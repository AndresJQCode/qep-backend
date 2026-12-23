using BuildingBlocks.Application;
using Modules.Catalog.Domain;

namespace Modules.Catalog.Application;

/// <summary>
/// Alta de la lista base hecha por el sistema, no por una persona (spec 2026-12-18, maestros por defecto, bloque A): la usa
/// Bootstrapper cuando se prende Mayorista, para que el alta de un distribuidor tenga una lista que elegir.
///
/// <b>No hay permiso ni <c>IExecutionContext</c></b>, como en <c>ICompanyProvisioning</c>: no la pide nadie.
/// </summary>
public interface IBasePriceListProvisioning
{
    /// <summary>Crea «Lista base» si el tenant no tiene ninguna lista. Devuelve el id de la creada, o <c>null</c> si ya tenía
    /// alguna (en ese caso sólo se escribe la marca del tenant, si faltaba).</summary>
    Task<Guid?> EnsureBaseListAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>
    /// La del arranque (spec 2026-12-22, tarjeta 596): crea «Lista base» sólo si el tenant no tiene listas <b>ni marca</b>. Con
    /// marca y sin listas no hace nada, porque el tenant la borró a propósito. Devuelve el id de la creada, o <c>null</c>.
    /// </summary>
    Task<Guid?> SeedBaseListOnceAsync(Guid tenantId, CancellationToken cancellationToken);
}

/// <summary>
/// La clave de dos partes del candado del alta de la lista base (los candados de dos claves comparten espacio: ver
/// <see cref="BuildingBlocks.Application.AdvisoryLockNamespaces"/>).
/// </summary>
public static class PriceListProvisioningLock
{
    public const int Namespace = BuildingBlocks.Application.AdvisoryLockNamespaces.PriceListProvisioning;
}

public sealed class BasePriceListProvisioning(
    IPriceListRepository priceLists,
    IBasePriceListSeedStore seeds,
    ICatalogUnitOfWork unitOfWork,
    ICatalogAuditPublisher auditPublisher,
    IClock clock)
    : IBasePriceListProvisioning
{
    public const string BaseListName = "Lista base";

    private static readonly Guid SystemActorId = Guid.Empty;

    // Prender el módulo es una acción explícita del operador: un tenant sin listas vuelve a recibir una, aunque tenga marca.
    public Task<Guid?> EnsureBaseListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        ProvisionAsync(tenantId, reviveWhenMarked: true, cancellationToken);

    public Task<Guid?> SeedBaseListOnceAsync(Guid tenantId, CancellationToken cancellationToken) =>
        ProvisionAsync(tenantId, reviveWhenMarked: false, cancellationToken);

    private async Task<Guid?> ProvisionAsync(Guid tenantId, bool reviveWhenMarked, CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockPriceListProvisioningAsync(tenantId, cancellationToken);

        // Con el candado ya tomado, para que dos activaciones a la vez no lean las dos «no tiene ninguna».
        var hasLists = (await priceLists.ListAsync(tenantId, cancellationToken)).Count > 0;
        var marked = await seeds.IsSeededAsync(tenantId, cancellationToken);
        var now = clock.UtcNow;
        Guid? created = null;

        if (!hasLists && (reviveWhenMarked || !marked))
        {
            var list = PriceList.Create(tenantId, BaseListName, 0m, PriceListVisibility.AllActive, [], now);
            priceLists.Add(list);
            auditPublisher.PublishResource(
                tenantId, SystemActorId, PriceListAuditActions.Created, PriceListAuditActions.PriceListResource,
                list.Id.ToString(), PriceListTerms.WrittenFields, now);
            created = list.Id.Value;
        }

        if (marked)
        {
            if (created is null)
            {
                return null;
            }
        }
        else
        {
            seeds.Add(tenantId, now);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return created;
    }
}
