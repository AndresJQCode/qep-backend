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
            "Fefo",
            [],
            null,
            [],
            [],
            "SplitAny",
            OperatingProfileCatalog.Goals);

    [Fact]
    public void CutoffsAreSortedAndListsKeepTheirAgreedOrder()
    {
        var goals = new[] { "UseEquipmentCapacity", "MeetCutoffs", "UrgentFirst", "PickAccuracy", "ShortenTravel", "CompleteOrders", "BalanceWorkload" };
        var request = Request() with
        {
            CutoffTimes = ["15:30", "06:00", "10:00"],
            PickFromLocationTypes = ["Bin", "Zone", "Bin", "Rack"],
            Rules = ["NoGroupPastCutoff", "NoFragileUnderHeavy", "NoGroupPastCutoff", "RespectEquipmentCapacity"],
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
        Assert.Equal(["NoFragileUnderHeavy", "RespectEquipmentCapacity", "NoGroupPastCutoff"], settings.Rules);
        Assert.Equal([EquipmentB, EquipmentA], settings.EquipmentIds);
        Assert.Equal([MemberB, MemberA], settings.Operators.Select(item => item.MemberId));
        Assert.Equal(goals, settings.Goals);
        Assert.Equal((30, 20, "Fefo", "SplitAny"), (settings.CutoffMarginMin, settings.MaxGroupWaitMin, settings.Allocation, settings.SplitPolicy));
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
    }
}
