using Modules.Geography.Application;
using Modules.Geography.Domain;
using Modules.Wms.Application;

namespace Bootstrapper;

/// <summary>Geography → Wms (puerto <see cref="IWmsGeographyReader"/>): la ciudad de una bodega y su departamento, y la región de una
/// bodega fuera de Colombia. Mismo patrón de <c>SupplierGeographyLookup</c>: Wms no referencia Geography y el composition root cablea
/// el puerto. Usa los repositorios de Geography, no SQL crudo.</summary>
internal sealed class WmsGeographyReader(
    ICityRepository cities,
    IDepartmentRepository departments,
    IRegionRepository regions) : IWmsGeographyReader
{
    public async Task<IReadOnlyDictionary<Guid, WmsRegionRef>> FindRegionsAsync(IReadOnlyCollection<Guid> regionIds, CancellationToken ct)
    {
        // Sin ids no se toca el repositorio: una bodega sin región es lo común.
        var distinctIds = regionIds.Distinct().Select(id => new RegionId(id)).ToArray();
        if (distinctIds.Length == 0)
        {
            return new Dictionary<Guid, WmsRegionRef>();
        }

        var found = await regions.ListByIdsAsync(distinctIds, ct);
        return found.ToDictionary(
            region => region.Id.Value,
            region => new WmsRegionRef(region.Id.Value, region.CountryCode, region.Name));
    }

    public async Task<IReadOnlyDictionary<Guid, WmsCityRef>> FindCitiesAsync(IReadOnlyCollection<Guid> cityIds, CancellationToken ct)
    {
        if (cityIds.Count == 0)
        {
            return new Dictionary<Guid, WmsCityRef>();
        }

        // ListByIdsAsync recibe una colección, no un IEnumerable: el Select se materializa.
        var found = await cities.ListByIdsAsync(cityIds.Distinct().Select(id => new CityId(id)).ToArray(), ct);
        if (found.Count == 0)
        {
            return new Dictionary<Guid, WmsCityRef>();
        }

        var departmentsById = (await departments.ListByIdsAsync(found.Select(city => city.DepartmentId).Distinct().ToArray(), ct))
            .ToDictionary(department => department.Id);
        var result = new Dictionary<Guid, WmsCityRef>(found.Count);
        foreach (var city in found)
        {
            if (departmentsById.TryGetValue(city.DepartmentId, out var department))
            {
                result[city.Id.Value] = new WmsCityRef(city.Id.Value, city.Name, department.Id.Value, department.Name);
            }
        }

        return result;
    }
}
