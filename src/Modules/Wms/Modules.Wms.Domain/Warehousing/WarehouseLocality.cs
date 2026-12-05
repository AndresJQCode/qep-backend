namespace Modules.Wms.Domain.Warehousing;

/// <summary>
/// Dónde queda una bodega (spec 2026-12-05, país de la bodega §4.1): el país y, según el carril, la ciudad DIVIPOLA
/// (<c>CO</c>) o el nombre escrito y la región de Geography (fuera de <c>CO</c>). No se llama <c>WarehouseLocation</c>:
/// <see cref="Location"/> ya es la ubicación del árbol de la bodega. Es un <c>record struct</c> para que las firmas viejas
/// con <c>Guid? cityId</c> sigan resolviendo un <c>null</c> literal sin ambigüedad.
/// </summary>
public readonly record struct WarehouseLocality(string Country, Guid? CityId, string? CityName, Guid? RegionId)
{
    /// <summary>El carril de siempre: Colombia y, si hay, la ciudad DIVIPOLA.</summary>
    public static WarehouseLocality Colombian(Guid? cityId) => new(Warehouse.ColombiaCountryCode, cityId, null, null);
}
