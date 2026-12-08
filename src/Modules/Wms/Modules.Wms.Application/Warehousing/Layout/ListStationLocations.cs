using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

public sealed record ListStationLocationsQuery(Guid TenantId, Guid WarehouseId) : IQuery<StationLocationsDto>;

/// <summary>Una ubicación a la que se puede atar una mesa de trabajo. <c>ElementId</c> es el elemento del plano guardado que ya la ata, o
/// nulo si está libre.</summary>
public sealed record StationLocationDto(Guid LocationId, string Code, Guid? ElementId);

/// <summary>
/// Backend for frontend (spec 2026-12-07, mesa de trabajo): las ubicaciones que la pantalla puede ofrecer al poner una mesa, con la misma
/// regla que usa el guardado del plano, para que no ofrezca una que el guardado rechazaría ni tenga que conocer esa regla. Van todas, en
/// cualquier estado, ordenadas por código y sin paginar: son las mesas de una bodega. <c>Items</c> va envuelto como en
/// <see cref="LayoutBinsDto"/>.
/// </summary>
public sealed record StationLocationsDto(IReadOnlyList<StationLocationDto> Items);

/// <summary><c>GET …/layout/station-locations</c> con <c>wms.document.read</c>. Dos consultas: ubicaciones y plano.</summary>
public sealed class ListStationLocationsHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IWarehouseLayoutReadStore store)
    : IQueryHandler<ListStationLocationsQuery, StationLocationsDto>
{
    public async Task<StationLocationsDto> HandleAsync(ListStationLocationsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.DocumentRead, warehouseId: query.WarehouseId, ct: cancellationToken);
        // Una bodega ajena o inexistente es 403, nunca 404: el 404 confirmaría que el id existe en otro tenant.
        await WmsWarehouseFilter.EnsureOwnedAsync(warehouses, query.TenantId, query.WarehouseId, cancellationToken);

        var locations = await store.ListLocationsAsync(query.TenantId, query.WarehouseId, cancellationToken);
        var layout = await store.GetLayoutAsync(query.TenantId, query.WarehouseId, cancellationToken);
        var elementByLocation = LayoutBinProjector.ElementByLocation(layout.Elements);

        return new StationLocationsDto(
        [
            .. locations
                .Where(location => LayoutElementLocations.Accepts(
                    LayoutElementKind.Station, location.Kind, location.Role, location.IsVirtual))
                .OrderBy(location => location.Code, StringComparer.Ordinal)
                .Select(location => new StationLocationDto(
                    location.Id, location.Code, elementByLocation.GetValueOrDefault(location.Id)?.Id)),
        ]);
    }
}
