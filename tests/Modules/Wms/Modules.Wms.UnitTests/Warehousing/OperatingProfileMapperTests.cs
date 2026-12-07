using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Warehousing;

public sealed class OperatingProfileMapperTests
{
    private static readonly Guid EquipmentA = Guid.CreateVersion7();
    private static readonly Guid EquipmentB = Guid.CreateVersion7();
    private static readonly Guid MemberA = Guid.CreateVersion7();
    private static readonly Guid MemberB = Guid.CreateVersion7();

    internal static OperatingProfileSettingsRequest Request() =>
        new(
            null,
            ["10:00", "15:00"],
            30,
            20,
            ["Zone", "Bin"],
            "Fifo",
            [],
            null,
            [],
            [],
            "SplitAny",
            OperatingProfileCatalog.Goals);

    [Fact]
    public void CutoffsAreSortedAndListsKeepTheirAgreedOrder()
    {
        var goals = new[] { "ReduceAisleCongestion", "MeetCutoffs", "ShortenPickingTime", "MoreLinesPerHour", "ShortenTravel", "ShortenSortingTime", "BalanceWorkload" };
        var request = Request() with
        {
            CutoffTimes = ["15:30", "06:00", "10:00"],
            PickFromLocationTypes = ["Bin", "Zone", "Bin", "Rack"],
            Rules = ["ReplanOnUrgentOrder", "NoMixWholesale", "ReplanOnUrgentOrder", "StrictFefo"],
            EquipmentIds = [EquipmentB, EquipmentA],
            Operators =
            [
                new OperatingProfileOperatorRequest(MemberB, true, null, [], []),
                new OperatingProfileOperatorRequest(MemberA, false, null, [], []),
            ],
            Goals = goals,
        };

        var settings = OperatingProfileMapper.ToSettings(request);

        Assert.Equal(["06:00", "10:00", "15:30"], settings.CutoffTimes);
        Assert.Equal(["Zone", "Rack", "Bin"], settings.PickFromLocationTypes);
        Assert.Equal(["NoMixWholesale", "StrictFefo", "ReplanOnUrgentOrder"], settings.Rules);
        Assert.Equal([EquipmentB, EquipmentA], settings.EquipmentIds);
        Assert.Equal([MemberB, MemberA], settings.Operators.Select(item => item.MemberId));
        Assert.Equal(goals, settings.Goals);
        Assert.Equal((30, 20, "Fifo", "SplitAny"), (settings.CutoffMarginMin, settings.MaxGroupWaitMin, settings.Allocation, settings.SplitPolicy));
        Assert.Null(settings.Sorting);
    }

    [Fact]
    public void ANullOverridesBecomesAllNull()
    {
        var settings = OperatingProfileMapper.ToSettings(Request());

        Assert.Equal(new OperatingProfileOverrides(null, null, null, null, null), settings.Overrides);

        var dto = OperatingProfileMapper.ToDto(settings);
        Assert.Equal(new OperatingProfileOverridesDto(null, null, null, null, null), dto.Overrides);
    }

    [Fact]
    public void TheDtoMirrorsWhatWasSavedWithNestedValuesAndEmptyListsNeverNull()
    {
        var zone = Guid.CreateVersion7();
        var shift = Guid.CreateVersion7();
        var request = Request() with
        {
            Overrides = new OperatingProfileOverridesRequest(12.5m, 3m, 2.25m, 7.5m, new ProductClassCountsRequest(1, 2, 3)),
            Sorting = new OperatingProfileSortingRequest(zone, 10, 2, 5, "PrintedLabel", ["ScanEachUnit"], 1, 2, 300),
            Operators = [new OperatingProfileOperatorRequest(MemberA, true, shift, [zone], [])],
        };

        var dto = OperatingProfileMapper.ToDto(OperatingProfileMapper.ToSettings(request));

        Assert.Equal(new OperatingProfileOverridesDto(12.5m, 3m, 2.25m, 7.5m, new ProductClassCountsDto(1, 2, 3)), dto.Overrides);
        var sorting = Assert.IsType<OperatingProfileSortingDto>(dto.Sorting);
        Assert.Equal((zone, 10, 2, 5, "PrintedLabel", 1, 2, 300), (sorting.ZoneLocationId, sorting.Positions, sorting.SimultaneousGroups, sorting.MaxOrdersPerGroup, sorting.IdMethod, sorting.Readers, sorting.Staff, sorting.UnitsPerHour));
        Assert.Equal(["ScanEachUnit"], sorting.Checks);
        var item = Assert.Single(dto.Operators);
        Assert.Equal((MemberA, true, shift), (item.MemberId, item.Picks, item.ShiftId));
        Assert.Equal([zone], item.ZoneLocationIds);
        Assert.Empty(item.EquipmentTypeIds);
        Assert.Empty(dto.EquipmentIds);
        Assert.Empty(dto.Rules);
        Assert.Equal(("Fifo", "SplitAny"), (dto.Allocation, dto.SplitPolicy));
        Assert.Equal(OperatingProfileCatalog.Goals, dto.Goals);
    }

    private static readonly string[] OldGoals =
        ["MeetCutoffs", "UrgentFirst", "PickAccuracy", "ShortenTravel", "CompleteOrders", "BalanceWorkload", "UseEquipmentCapacity"];

    /// <summary>Una versión guardada antes de que el catálogo cambiara: la lectura no puede devolver lo que ya no se ofrece.</summary>
    private static OperatingProfileSettings Saved() => OperatingProfileMapper.ToSettings(Request());

    [Fact]
    public void ToDtoDropsRetiredRulesAndChecks()
    {
        var saved = Saved() with
        {
            Rules = ["NoFragileUnderHeavy", "NoFragileWithBulky", "RespectEquipmentCapacity"],
            Sorting = new SortingSettings(null, 10, 2, 5, "PrintedLabel", ["WeighOrder", "CountUnits", "ScanEachUnit"], 1, 2, 300),
        };

        var dto = OperatingProfileMapper.ToDto(saved);

        Assert.Equal(["NoFragileWithBulky"], dto.Rules);
        Assert.Equal(["CountUnits", "ScanEachUnit"], dto.Sorting!.Checks);
    }

    [Fact]
    public void ToDtoCompletesOldGoalsWithTheCurrentOnes()
    {
        var dto = OperatingProfileMapper.ToDto(Saved() with { Goals = OldGoals });

        Assert.Equal(
            ["MeetCutoffs", "ShortenTravel", "BalanceWorkload", "ShortenPickingTime", "MoreLinesPerHour", "ShortenSortingTime", "ReduceAisleCongestion"],
            dto.Goals);
        Assert.Null(OperatingProfileChecks.GoalsProblem(dto.Goals));
    }

    [Fact]
    public void ToDtoReplacesARetiredChoiceWithTheDefault()
    {
        var saved = Saved() with
        {
            Allocation = "Fefo",
            SplitPolicy = "KeepUrgentWhole",
            Sorting = new SortingSettings(null, 10, 2, 5, "PutToLight", [], 1, 2, 300),
        };

        var dto = OperatingProfileMapper.ToDto(saved);

        Assert.Equal(("Fifo", "SplitAny", "PrintedLabel"), (dto.Allocation, dto.SplitPolicy, dto.Sorting!.IdMethod));
    }

    [Fact]
    public void TheStrategyTravelsAsSavedAndAbsentIsNull()
    {
        var settings = OperatingProfileMapper.ToSettings(Request() with
        {
            Strategy = new OperatingProfileStrategyRequest("BatchSortAfter", "Cutoff", "Shortest", "Balanced", 12, "PRM-DD4657"),
        });

        Assert.Equal(
            new OperatingProfileStrategy("BatchSortAfter", "Cutoff", "Shortest", "Balanced", 12, "PRM-DD4657"), settings.Strategy);
        Assert.Equal(
            new OperatingProfileStrategyDto("BatchSortAfter", "Cutoff", "Shortest", "Balanced", 12, "PRM-DD4657"),
            OperatingProfileMapper.ToDto(settings).Strategy);

        var without = OperatingProfileMapper.ToSettings(Request());
        Assert.Null(without.Strategy);
        Assert.Null(OperatingProfileMapper.ToDto(without).Strategy);
    }
}
