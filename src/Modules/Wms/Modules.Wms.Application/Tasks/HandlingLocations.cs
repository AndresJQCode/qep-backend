using BuildingBlocks.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>
/// Spec T6 §5.2 (V-20): la ubicación <c>HANDLING</c> de una bodega, por identidad (<c>HandlingLocationId</c>). Durante el despliegue un pod
/// viejo puede crear una bodega sin ella después de la migración; quien la necesita (la toma, el faltante y la entrega de un <c>Pick</c>)
/// la asegura con <see cref="Warehouse.EnsureHandlingLocation"/> y la manda a la transacción abierta antes de que el ledger la use.
/// </summary>
public sealed class HandlingLocations(IWarehouseRepository warehouses, IWmsUnitOfWork unitOfWork, IClock clock)
{
    public async Task<LocationId> RequireAsync(Guid tenantId, WarehouseId warehouse, CancellationToken cancellationToken)
    {
        var found = await warehouses.GetAsync(tenantId, warehouse, cancellationToken) ?? throw WmsNotFound.Warehouse(warehouse.Value);
        return await RequireAsync(found, cancellationToken);
    }

    /// <summary>La bodega ya cargada (rastreada) por quien llama.</summary>
    public async Task<LocationId> RequireAsync(Warehouse warehouse, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(warehouse);
        if (warehouse.HandlingLocationId is { } id && warehouse.FindLocation(id) is not null)
        {
            return id;
        }

        // El ledger escribe con SQL a mano: la ubicación nueva tiene que estar en la base antes de su llamada.
        var handling = warehouse.EnsureHandlingLocation(clock.UtcNow);
        await unitOfWork.FlushAsync(cancellationToken);
        return handling.Id;
    }
}
