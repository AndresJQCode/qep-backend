using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

internal static class WarehouseDtoMapper
{
    public static WarehouseDto ToDto(Warehouse warehouse, WmsCityRef? city)
    {
        ArgumentNullException.ThrowIfNull(warehouse);

        return new WarehouseDto(
            warehouse.Id.Value,
            warehouse.Code,
            warehouse.Name,
            warehouse.CityId,
            city?.Name,
            city?.DepartmentId,
            city?.DepartmentName,
            warehouse.IsActive,
            warehouse.Version,
            warehouse.Locations.Count(location => !location.IsVirtual && location.Id != warehouse.HandlingLocationId),
            warehouse.IsPrincipal,
            warehouse.GeneralLocationId?.Value,
            warehouse.CrossDockEnabled,
            warehouse.CrossDockMaxWaitHours);
    }

    /// <summary>Resuelve la ciudad (con su departamento) y arma el DTO: lo que devuelven el alta y la edición.</summary>
    public static async Task<WarehouseDto> ToDtoAsync(Warehouse warehouse, IWmsGeographyReader geography, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(warehouse);
        ArgumentNullException.ThrowIfNull(geography);

        WmsCityRef? city = null;
        if (warehouse.CityId is { } cityId)
        {
            var cities = await geography.FindCitiesAsync([cityId], cancellationToken);
            city = cities.GetValueOrDefault(cityId);
        }

        return ToDto(warehouse, city);
    }
}
