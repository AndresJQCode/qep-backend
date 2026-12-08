using System.Text.Json;
using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-07 (mesa de trabajo) criterio 1: todo <see cref="LayoutDto"/> dice qué tipos de elemento admite el backend.</summary>
public sealed class LayoutDtoTests
{
    private static readonly string[] Kinds = ["Rack", "Zone", "Dock", "Station"];
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public void ElementKindsAreTheEnumNamesInOrder()
    {
        var kinds = new LayoutDto(0, null, []).ElementKinds;

        Assert.Equal(Kinds, kinds);
        Assert.Equal(Enum.GetNames<LayoutElementKind>(), kinds);
    }

    [Fact]
    public void ElementKindsTravelInTheJson()
    {
        var json = JsonSerializer.Serialize(new LayoutDto(3, null, []), Web);

        Assert.Contains("\"elementKinds\":[\"Rack\",\"Zone\",\"Dock\",\"Station\"]", json, StringComparison.Ordinal);
    }
}
