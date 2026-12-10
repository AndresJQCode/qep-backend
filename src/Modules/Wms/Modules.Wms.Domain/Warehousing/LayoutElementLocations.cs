namespace Modules.Wms.Domain.Warehousing;

/// <summary>
/// A qué ubicación se puede atar cada tipo de elemento del plano: <c>Rack</c>→<c>Rack</c>, <c>Zone</c>→<c>Zone</c>, <c>Dock</c>→<c>Dock</c> y
/// <c>Station</c> → un <c>Bin</c> con rol <c>Packing</c>; nunca una virtual. La comparten el guardado del plano y la lista de ubicaciones para
/// mesas (spec 2026-12-07), para que la pantalla no ofrezca una ubicación que el guardado rechazaría.
/// </summary>
public static class LayoutElementLocations
{
    public static bool Accepts(LayoutElementKind kind, LocationKind locationKind, LocationRole role, bool isVirtual) =>
        !isVirtual && kind switch
        {
            LayoutElementKind.Rack => locationKind == LocationKind.Rack,
            LayoutElementKind.Zone => locationKind == LocationKind.Zone,
            LayoutElementKind.Dock => locationKind == LocationKind.Dock,
            LayoutElementKind.Station => locationKind == LocationKind.Bin && role == LocationRole.Packing,
            _ => false,
        };
}
