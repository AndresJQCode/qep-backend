using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

internal static class WarehouseDtoMapper
{
    /// <summary>Arma el DTO por carril (spec 2026-12-05 §3.2): con <c>CO</c>, la ciudad DIVIPOLA resuelta con su departamento y sin
    /// región; fuera de <c>CO</c>, la ciudad escrita, sin departamento y con la región si Geography la devuelve.</summary>
    public static WarehouseDto ToDto(Warehouse warehouse, WmsCityRef? city, WmsRegionRef? region)
    {
        ArgumentNullException.ThrowIfNull(warehouse);

        var colombian = IsColombian(warehouse);
        return new WarehouseDto(
            warehouse.Id.Value,
            warehouse.Code,
            warehouse.Name,
            // Fuera de CO nunca sale la ciudad DIVIPOLA, aunque un pod viejo la haya puesto durante el rollout (spec §9).
            colombian ? warehouse.CityId : null,
            colombian ? city?.Name : warehouse.CityName,
            colombian ? city?.DepartmentId : null,
            colombian ? city?.DepartmentName : null,
            warehouse.IsActive,
            warehouse.Version,
            warehouse.Locations.Count(location => !location.IsVirtual && location.Id != warehouse.HandlingLocationId),
            warehouse.IsPrincipal,
            warehouse.GeneralLocationId?.Value,
            warehouse.CrossDockEnabled,
            warehouse.CrossDockMaxWaitHours,
            warehouse.Country,
            colombian || region is null ? null : new WarehouseRegionDto(region.Id, region.Name));
    }

    /// <summary>Resuelve la ciudad (con su departamento) o la región y arma el DTO: lo que devuelven el alta, la edición, la principal
    /// y el cruce.</summary>
    public static async Task<WarehouseDto> ToDtoAsync(Warehouse warehouse, IWmsGeographyReader geography, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(warehouse);
        ArgumentNullException.ThrowIfNull(geography);

        WmsCityRef? city = null;
        if (IsColombian(warehouse) && warehouse.CityId is { } cityId)
        {
            var cities = await geography.FindCitiesAsync([cityId], cancellationToken);
            city = cities.GetValueOrDefault(cityId);
        }

        WmsRegionRef? region = null;
        if (!IsColombian(warehouse) && warehouse.RegionId is { } regionId)
        {
            var regions = await geography.FindRegionsAsync([regionId], cancellationToken);
            region = regions.GetValueOrDefault(regionId);
        }

        return ToDto(warehouse, city, region);
    }

    /// <summary>La ciudad DIVIPOLA que hay que resolver (sólo con <c>CO</c>): la lista las junta para una sola consulta a Geography.</summary>
    public static Guid? CityToResolve(Warehouse warehouse) => IsColombian(warehouse) ? warehouse.CityId : null;

    /// <summary>La región que hay que resolver (sólo fuera de <c>CO</c>): la lista las junta para una sola consulta a Geography.</summary>
    public static Guid? RegionToResolve(Warehouse warehouse) => IsColombian(warehouse) ? null : warehouse.RegionId;

    private static bool IsColombian(Warehouse warehouse) =>
        string.Equals(warehouse.Country, Warehouse.ColombiaCountryCode, StringComparison.Ordinal);
}
