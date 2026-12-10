using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-07 (resumen del plano en el perfil operativo) §2.2 y §2.3: los conteos, el estado y los avisos del paso 1.</summary>
public sealed class OperatingProfileLayoutSummarizerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private static LayoutLocationFact Loc(
        Guid id,
        Guid? parent,
        string code,
        LocationKind kind,
        LocationRole role = LocationRole.Storage,
        LocationStatus status = LocationStatus.Active,
        bool isVirtual = false) =>
        new(id, parent, code, "BOG/" + code, kind, role, status, isVirtual, true, null, null, null);

    private static LayoutElementDto Element(LayoutElementKind kind, Guid? locationId = null, string name = "E") =>
        new(Guid.NewGuid(), kind.ToString(), locationId, name, 0, 0, 1, 1, 1, 0, null, null);

    private static LayoutDto Layout(params LayoutElementDto[] elements) => new(1, new LayoutBuildingDto(64, 40, 10), elements);

    private static OperatingProfileLayoutDto Summarize(
        LayoutDto layout,
        IReadOnlyList<LayoutLocationFact> locations,
        DateTimeOffset? layoutUpdatedAt = null,
        DateTimeOffset? activeSavedAt = null,
        IReadOnlyCollection<Guid>? systemLocationIds = null) =>
        OperatingProfileLayoutSummarizer.Summarize(layout, layoutUpdatedAt, locations, activeSavedAt, systemLocationIds ?? []);

    private static List<string> Keys(OperatingProfileLayoutDto summary) => [.. summary.Pending.Select(item => item.Key)];

    [Fact]
    public void WithoutALayoutItIsIncompleteWithZerosAllRolesAndOnlyNoLayout()
    {
        var summary = Summarize(new LayoutDto(0, null, []), [Loc(Guid.NewGuid(), null, "B", LocationKind.Bin)]);

        Assert.Equal("Incomplete", summary.Status);
        Assert.Equal(0, summary.Version);
        Assert.False(summary.ChangedSinceActive);
        Assert.Null(summary.Building);
        Assert.Equal(0, summary.Zones);
        Assert.Equal(0, summary.Aisles);
        Assert.Equal(0, summary.Racks);
        Assert.Equal(0, summary.Docks);
        Assert.Equal(0, summary.Stations);
        Assert.Equal(0, summary.Locations);
        Assert.Null(summary.MaxLevels);
        Assert.Equal(Enum.GetNames<LocationRole>(), summary.LocationsByRole.Select(item => item.Role));
        Assert.Equal(12, summary.LocationsByRole.Count);
        Assert.All(summary.LocationsByRole, item => Assert.Equal(0, item.Count));
        Assert.Equal(["NoLayout"], Keys(summary));
        Assert.Equal("Blocking", summary.Pending[0].Severity);
    }

    [Fact]
    public void ItCountsElementsByKindAndAislesByLocationsWithLeavesOnTheLayout()
    {
        var zone = Guid.NewGuid();
        var aisle1 = Guid.NewGuid();
        var aisle2 = Guid.NewGuid();
        var rack = Guid.NewGuid();
        var level1 = Guid.NewGuid();
        var level2 = Guid.NewGuid();
        List<LayoutLocationFact> locations =
        [
            Loc(zone, null, "Z", LocationKind.Zone),
            Loc(aisle1, zone, "P1", LocationKind.Aisle),
            Loc(aisle2, zone, "P2", LocationKind.Aisle),
            Loc(rack, aisle1, "R", LocationKind.Rack),
            Loc(level1, rack, "L1", LocationKind.Level),
            Loc(level2, rack, "L2", LocationKind.Level),
            Loc(Guid.NewGuid(), level1, "B1", LocationKind.Bin),
            Loc(Guid.NewGuid(), level2, "B2", LocationKind.Bin),
        ];
        var layout = Layout(
            Element(LayoutElementKind.Zone, zone),
            Element(LayoutElementKind.Zone),
            Element(LayoutElementKind.Rack, rack),
            Element(LayoutElementKind.Dock),
            Element(LayoutElementKind.Station));

        var summary = Summarize(layout, locations);

        Assert.Equal(2, summary.Zones);
        Assert.Equal(1, summary.Racks);
        Assert.Equal(1, summary.Docks);
        Assert.Equal(1, summary.Stations);
        Assert.Equal(1, summary.Aisles);
    }

    [Fact]
    public void LocationsAreTheDrawableLeavesAndByRoleAddsUpToThem()
    {
        var zone = Guid.NewGuid();
        List<LayoutLocationFact> locations =
        [
            Loc(zone, null, "Z", LocationKind.Zone),
            Loc(Guid.NewGuid(), zone, "S", LocationKind.Bin),
            Loc(Guid.NewGuid(), zone, "P", LocationKind.Bin, LocationRole.Picking),
            Loc(Guid.NewGuid(), zone, "K", LocationKind.Bin, LocationRole.Packing),
            Loc(Guid.NewGuid(), zone, "V", LocationKind.Bin, isVirtual: true),
        ];

        var summary = Summarize(Layout(Element(LayoutElementKind.Zone, zone)), locations);

        var byRole = summary.LocationsByRole.ToDictionary(item => item.Role, item => item.Count);
        Assert.Equal(3, summary.Locations);
        Assert.Equal(1, byRole["Storage"]);
        Assert.Equal(1, byRole["Picking"]);
        Assert.Equal(1, byRole["Packing"]);
        Assert.Equal(summary.Locations, byRole.Values.Sum());
    }

    [Fact]
    public void MaxLevelsIsTheHighestLevelOfTheLeavesAndNullWithoutLeaves()
    {
        var rack = Guid.NewGuid();
        var level1 = Guid.NewGuid();
        var level2 = Guid.NewGuid();
        var level3 = Guid.NewGuid();
        List<LayoutLocationFact> locations =
        [
            Loc(rack, null, "R", LocationKind.Rack),
            Loc(level1, rack, "L1", LocationKind.Level),
            Loc(level2, rack, "L2", LocationKind.Level),
            Loc(level3, rack, "L3", LocationKind.Level),
            Loc(Guid.NewGuid(), level1, "B1", LocationKind.Bin),
            Loc(Guid.NewGuid(), level2, "B2", LocationKind.Bin),
            Loc(Guid.NewGuid(), level3, "B3", LocationKind.Bin),
        ];

        Assert.Equal(3, Summarize(Layout(Element(LayoutElementKind.Rack, rack)), locations).MaxLevels);
        Assert.Null(Summarize(Layout(Element(LayoutElementKind.Rack)), locations).MaxLevels);
    }

    [Fact]
    public void BuildingIsTheStoredMeasures() =>
        Assert.Equal(new LayoutBuildingDto(64, 40, 10), Summarize(Layout(), []).Building);

    [Fact]
    public void ItIsCompleteWithALayoutAndOneLocationOnIt()
    {
        var bin = Guid.NewGuid();
        List<LayoutLocationFact> locations = [Loc(bin, null, "B", LocationKind.Bin)];

        Assert.Equal("Complete", Summarize(Layout(Element(LayoutElementKind.Zone, bin)), locations).Status);
        Assert.Equal("Incomplete", Summarize(Layout(Element(LayoutElementKind.Zone)), locations).Status);
    }

    [Theory]
    [InlineData(null, 1, false)]
    [InlineData(0, null, false)]
    [InlineData(1, 0, false)]
    [InlineData(0, 0, false)]
    [InlineData(0, 1, true)]
    public void ChangedSinceActiveOnlyWhenTheLayoutWasUpdatedAfterTheActiveWasSaved(int? activeMinute, int? layoutMinute, bool expected)
    {
        var summary = Summarize(
            Layout(),
            [],
            layoutUpdatedAt: layoutMinute is { } updated ? T0.AddMinutes(updated) : null,
            activeSavedAt: activeMinute is { } saved ? T0.AddMinutes(saved) : null);

        Assert.Equal(expected, summary.ChangedSinceActive);
    }

    [Fact]
    public void VersionIsTheLayoutVersion() =>
        Assert.Equal(7, Summarize(new LayoutDto(7, new LayoutBuildingDto(1, 1, 1), []), []).Version);

    [Fact]
    public void PendingFollowsTheFixedOrderAndOnlyListsWhatApplies()
    {
        var zone = Guid.NewGuid();
        List<LayoutLocationFact> locations =
        [
            Loc(zone, null, "Z", LocationKind.Zone),
            Loc(Guid.NewGuid(), zone, "B", LocationKind.Bin, status: LocationStatus.Blocked),
            Loc(Guid.NewGuid(), null, "OUT1", LocationKind.Bin),
            Loc(Guid.NewGuid(), null, "OUT2", LocationKind.Bin),
        ];

        var summary = Summarize(
            Layout(Element(LayoutElementKind.Zone, zone), Element(LayoutElementKind.Rack)), locations);

        Assert.Equal(["LocationsOutsideLayout", "UnlinkedRacks", "BlockedLocations", "NoPackingStation"], Keys(summary));
        Assert.Equal(["Warning", "Warning", "Info", "Info"], summary.Pending.Select(item => item.Severity));
        Assert.Equal("2 ubicaciones fuera del plano", summary.Pending[0].Text);
        Assert.Equal("Complete", summary.Status);
    }

    // Una zona atada con un Bin de empaque aísla el aviso de fuera del plano de los demás.
    private static (Guid Zone, List<LayoutLocationFact> Locations) TiedZoneWithPacking()
    {
        var zone = Guid.NewGuid();
        return (zone,
        [
            Loc(zone, null, "Z", LocationKind.Zone),
            Loc(Guid.NewGuid(), zone, "K", LocationKind.Bin, LocationRole.Packing),
        ]);
    }

    [Fact]
    public void TheGeneralLocationDoesNotCountAsOutsideTheLayout()
    {
        var (zone, locations) = TiedZoneWithPacking();
        var general = Guid.NewGuid();
        locations.Add(Loc(general, null, "GENERAL", LocationKind.Bin));

        var summary = Summarize(Layout(Element(LayoutElementKind.Zone, zone)), locations, systemLocationIds: [general]);

        Assert.DoesNotContain("LocationsOutsideLayout", Keys(summary));
    }

    [Fact]
    public void TheHandlingLocationDoesNotCountAsOutsideTheLayout()
    {
        var (zone, locations) = TiedZoneWithPacking();
        var handling = Guid.NewGuid();
        locations.Add(Loc(handling, null, "HANDLING", LocationKind.Bin, LocationRole.Handling));

        var summary = Summarize(Layout(Element(LayoutElementKind.Zone, zone)), locations, systemLocationIds: [handling]);

        Assert.DoesNotContain("LocationsOutsideLayout", Keys(summary));
    }

    [Fact]
    public void ALocationIsSystemByIdNotByCode()
    {
        var (zone, locations) = TiedZoneWithPacking();
        var general = Guid.NewGuid();
        var handling = Guid.NewGuid();
        locations.Add(Loc(general, null, "GENERAL", LocationKind.Bin));
        locations.Add(Loc(handling, null, "HANDLING", LocationKind.Bin, LocationRole.Handling));
        locations.Add(Loc(Guid.NewGuid(), null, "GENERAL", LocationKind.Bin));

        var summary = Summarize(Layout(Element(LayoutElementKind.Zone, zone)), locations, systemLocationIds: [general, handling]);

        Assert.Equal("1 ubicación fuera del plano", summary.Pending.Single(item => item.Key == "LocationsOutsideLayout").Text);
    }

    [Fact]
    public void UserBinsAndDocksOutsideTheLayoutStillCount()
    {
        var (zone, locations) = TiedZoneWithPacking();
        var untiedZone = Guid.NewGuid();
        var general = Guid.NewGuid();
        var handling = Guid.NewGuid();
        locations.Add(Loc(general, null, "GENERAL", LocationKind.Bin));
        locations.Add(Loc(handling, null, "HANDLING", LocationKind.Bin, LocationRole.Handling));
        locations.Add(Loc(untiedZone, null, "Z2", LocationKind.Zone));
        locations.Add(Loc(Guid.NewGuid(), untiedZone, "U1", LocationKind.Bin));
        locations.Add(Loc(Guid.NewGuid(), null, "D1", LocationKind.Dock));

        var summary = Summarize(Layout(Element(LayoutElementKind.Zone, zone)), locations, systemLocationIds: [general, handling]);

        var outside = summary.Pending.Single(item => item.Key == "LocationsOutsideLayout");
        Assert.Equal("2 ubicaciones fuera del plano", outside.Text);
        Assert.Equal("Warning", outside.Severity);
    }

    [Fact]
    public void TheReceivingDockOutsideTheLayoutStillCounts()
    {
        var (zone, locations) = TiedZoneWithPacking();
        var receiving = Guid.NewGuid();
        var general = Guid.NewGuid();
        var handling = Guid.NewGuid();
        locations.Add(Loc(general, null, "GENERAL", LocationKind.Bin));
        locations.Add(Loc(handling, null, "HANDLING", LocationKind.Bin, LocationRole.Handling));
        locations.Add(Loc(receiving, null, "RECEPCION", LocationKind.Zone, LocationRole.Receiving));
        locations.Add(Loc(Guid.NewGuid(), receiving, "REC-01", LocationKind.Dock, LocationRole.Receiving));

        var summary = Summarize(Layout(Element(LayoutElementKind.Zone, zone)), locations, systemLocationIds: [general, handling]);

        Assert.Equal("1 ubicación fuera del plano", summary.Pending.Single(item => item.Key == "LocationsOutsideLayout").Text);
    }

    [Fact]
    public void NoLocationsInLayoutIsBlockingAndComesWithOutsideWhenTheyExist()
    {
        var summary = Summarize(Layout(), [Loc(Guid.NewGuid(), null, "OUT", LocationKind.Bin)]);

        Assert.Equal(["NoLocationsInLayout", "LocationsOutsideLayout"], Keys(summary));
        Assert.Equal("Blocking", summary.Pending[0].Severity);
        Assert.Equal("Incomplete", summary.Status);
    }

    [Fact]
    public void ACompleteLayoutWithPackingAndNothingElseHasNoPending()
    {
        var zone = Guid.NewGuid();
        List<LayoutLocationFact> locations =
        [
            Loc(zone, null, "Z", LocationKind.Zone),
            Loc(Guid.NewGuid(), zone, "K", LocationKind.Bin, LocationRole.Packing),
        ];

        var summary = Summarize(Layout(Element(LayoutElementKind.Zone, zone)), locations);

        Assert.Empty(summary.Pending);
        Assert.Equal("Complete", summary.Status);
    }

    [Theory]
    [InlineData(OperatingProfileLayoutPendingKey.LocationsOutsideLayout, 1, "1 ubicación fuera del plano")]
    [InlineData(OperatingProfileLayoutPendingKey.LocationsOutsideLayout, 2199, "2.199 ubicaciones fuera del plano")]
    [InlineData(OperatingProfileLayoutPendingKey.UnlinkedRacks, 1, "1 estantería sin ubicación")]
    [InlineData(OperatingProfileLayoutPendingKey.UnlinkedRacks, 3, "3 estanterías sin ubicación")]
    [InlineData(OperatingProfileLayoutPendingKey.BlockedLocations, 1, "1 ubicación bloqueada")]
    [InlineData(OperatingProfileLayoutPendingKey.BlockedLocations, 73, "73 ubicaciones bloqueadas")]
    public void TextsAreSingularForOneAndPluralWithSpanishThousands(OperatingProfileLayoutPendingKey key, int count, string expected)
    {
        var zone = Guid.NewGuid();
        List<LayoutLocationFact> locations = [Loc(zone, null, "Z", LocationKind.Zone)];
        List<LayoutElementDto> elements = [Element(LayoutElementKind.Zone, zone)];
        for (var index = 0; index < count; index++)
        {
            switch (key)
            {
                case OperatingProfileLayoutPendingKey.LocationsOutsideLayout:
                    locations.Add(Loc(Guid.NewGuid(), null, "OUT" + index, LocationKind.Bin));
                    break;
                case OperatingProfileLayoutPendingKey.UnlinkedRacks:
                    elements.Add(Element(LayoutElementKind.Rack));
                    break;
                default:
                    locations.Add(Loc(Guid.NewGuid(), zone, "B" + index, LocationKind.Bin, status: LocationStatus.Blocked));
                    break;
            }
        }

        var summary = Summarize(Layout([.. elements]), locations);

        Assert.Equal(expected, summary.Pending.Single(item => item.Key == key.ToString()).Text);
    }

    [Theory]
    [InlineData(
        OperatingProfileLayoutPendingKey.NoLayout,
        "La bodega no tiene plano",
        "Dibújala en el editor de bodega. Sin plano, QEP no puede calcular recorridos ni capacidades.")]
    [InlineData(
        OperatingProfileLayoutPendingKey.NoLocationsInLayout,
        "Ninguna ubicación está en el plano",
        "Ata las zonas, estanterías o muelles del plano a sus ubicaciones en el editor de bodega. Sin eso, QEP no puede calcular recorridos ni capacidades.")]
    [InlineData(
        OperatingProfileLayoutPendingKey.LocationsOutsideLayout,
        "1 ubicación fuera del plano",
        "No cuelgan de ningún elemento del plano: QEP no las tiene en cuenta para calcular recorridos.")]
    [InlineData(
        OperatingProfileLayoutPendingKey.UnlinkedRacks,
        "1 estantería sin ubicación",
        "Están dibujadas en el plano pero no atadas a una ubicación del WMS: QEP no sabe qué guardan.")]
    [InlineData(
        OperatingProfileLayoutPendingKey.BlockedLocations,
        "1 ubicación bloqueada",
        "Están bloqueadas en el WMS: el diagnóstico no las cuenta para picking.")]
    [InlineData(
        OperatingProfileLayoutPendingKey.NoPackingStation,
        "No hay estación de empaque en el plano",
        "Los recorridos empiezan y terminan en un muelle del plano o, si no hay, en la esquina del edificio.")]
    public void EveryPendingKeyHasItsTextAndDetail(OperatingProfileLayoutPendingKey key, string text, string detail)
    {
        Assert.Equal(text, OperatingProfileLayoutTexts.Text(key, 1));
        Assert.Equal(detail, OperatingProfileLayoutTexts.Detail(key));
    }

    [Fact]
    public void NoPendingKeyIsLeftWithoutText() =>
        Assert.All(Enum.GetValues<OperatingProfileLayoutPendingKey>(), key =>
        {
            Assert.NotEmpty(OperatingProfileLayoutTexts.Text(key, 2));
            Assert.NotEmpty(OperatingProfileLayoutTexts.Detail(key));
        });
}
