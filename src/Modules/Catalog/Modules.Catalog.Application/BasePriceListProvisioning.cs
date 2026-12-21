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
    /// alguna y no se escribió nada.</summary>
    Task<Guid?> EnsureBaseListAsync(Guid tenantId, CancellationToken cancellationToken);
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
    ICatalogUnitOfWork unitOfWork,
    ICatalogAuditPublisher auditPublisher,
    IClock clock)
    : IBasePriceListProvisioning
{
    public const string BaseListName = "Lista base";

    private static readonly Guid SystemActorId = Guid.Empty;

    public async Task<Guid?> EnsureBaseListAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockPriceListProvisioningAsync(tenantId, cancellationToken);

        // Con el candado ya tomado, para que dos activaciones a la vez no lean las dos «no tiene ninguna».
        if ((await priceLists.ListAsync(tenantId, cancellationToken)).Count > 0)
        {
            return null;
        }

        var now = clock.UtcNow;
        var list = PriceList.Create(tenantId, BaseListName, 0m, PriceListVisibility.AllActive, [], now);
        priceLists.Add(list);
        auditPublisher.PublishResource(
            tenantId, SystemActorId, PriceListAuditActions.Created, PriceListAuditActions.PriceListResource,
            list.Id.ToString(), PriceListTerms.WrittenFields, now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return list.Id.Value;
    }
}
