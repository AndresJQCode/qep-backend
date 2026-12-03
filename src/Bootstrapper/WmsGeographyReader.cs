using Modules.Geography.Application;
using Modules.Geography.Domain;
using Modules.Wms.Application;

namespace Bootstrapper;

/// <summary>Geography → Wms (puerto <see cref="IWmsGeographyReader"/>): la ciudad de una bodega y su departamento. Mismo patrón de
/// <c>SupplierGeographyLookup</c>: Wms no referencia Geography y el composition root cablea el puerto.</summary>
internal sealed class WmsGeographyReader(ICityRepository cities, IDepartmentRepository departments) : IWmsGeographyReader
{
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
