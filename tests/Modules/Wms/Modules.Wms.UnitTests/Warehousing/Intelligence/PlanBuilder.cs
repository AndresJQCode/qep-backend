using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Warehousing.Intelligence;

/// <summary>Un árbol de ubicaciones y su plano, para las pruebas puras del diagnóstico y la simulación.</summary>
internal sealed class PlanBuilder
{
    public List<RouteLocationFact> Locations { get; } = [];

    public List<LayoutElementDto> Elements { get; } = [];

    public Guid Location(
        string code,
        LocationKind kind,
        Guid? parent = null,
        LocationRole role = LocationRole.Storage,
        LocationStatus status = LocationStatus.Active,
        bool isVirtual = false,
        bool allowsPicking = false)
    {
        var id = Guid.NewGuid();
        var path = (parent is { } value ? Locations.Single(location => location.Id == value).Path : "BOG") + "/" + code;
        Locations.Add(new RouteLocationFact(id, parent, code, path, kind, role, status, isVirtual, allowsPicking));
        return id;
    }

    public Guid Element(
        Guid? location,
        decimal x,
        decimal z,
        decimal width = 1,
        decimal depth = 1,
        decimal rotation = 0,
        int? positions = null,
        string kind = "Rack",
        string? name = null)
    {
        var id = Guid.NewGuid();
        Elements.Add(new LayoutElementDto(id, kind, location, name ?? $"E{Elements.Count}", x, z, width, depth, 2, rotation, null, positions));
        return id;
    }

    public LayoutRouteIndex Index(bool withLayout = true) =>
        LayoutRouteIndex.Build(
            Locations,
            withLayout ? new LayoutDto(1, new LayoutBuildingDto(100, 100, 6), Elements) : new LayoutDto(0, null, []));
}
