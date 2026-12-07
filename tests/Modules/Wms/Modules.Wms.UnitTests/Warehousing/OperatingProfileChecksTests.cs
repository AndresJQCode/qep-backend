using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Warehousing;

public sealed class OperatingProfileChecksTests
{
    [Fact]
    public void RepeatedCutoffsAreReportedFromTheSecondOccurrence()
    {
        Assert.Empty(OperatingProfileChecks.CutoffDuplicates([]));
        Assert.Empty(OperatingProfileChecks.CutoffDuplicates(["06:00", "10:00", "15:00"]));
        Assert.Equal([1], OperatingProfileChecks.CutoffDuplicates(["10:00", "10:00"]));
        Assert.Equal([2, 3, 4], OperatingProfileChecks.CutoffDuplicates(["10:00", "06:00", "10:00", "06:00", "10:00"]));
    }

    [Fact]
    public void GoalsMissingExtraUnknownOrRepeatedAreIncomplete()
    {
        var goals = OperatingProfileCatalog.Goals;

        Assert.NotNull(OperatingProfileChecks.GoalsProblem(null));
        Assert.NotNull(OperatingProfileChecks.GoalsProblem([]));
        Assert.NotNull(OperatingProfileChecks.GoalsProblem([.. goals.Skip(1)]));
        Assert.NotNull(OperatingProfileChecks.GoalsProblem([.. goals, "MeetCutoffs"]));
        Assert.NotNull(OperatingProfileChecks.GoalsProblem([.. goals.Skip(1), "Unknown"]));
        Assert.NotNull(OperatingProfileChecks.GoalsProblem([.. goals.Skip(1), goals[1]]));
        Assert.NotNull(OperatingProfileChecks.GoalsProblem([.. goals.Skip(1), " MeetCutoffs"]));
        Assert.Contains("7 objetivos", OperatingProfileChecks.GoalsProblem(null));
    }

    [Fact]
    public void TheOldGoalsAreIncomplete()
    {
        var problem = OperatingProfileChecks.GoalsProblem(
            ["MeetCutoffs", "UrgentFirst", "PickAccuracy", "ShortenTravel", "CompleteOrders", "BalanceWorkload", "UseEquipmentCapacity"]);

        Assert.NotNull(problem);
        Assert.Contains("Reducir el tiempo total de picking", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSevenGoalsInAnyOrderAreComplete()
    {
        Assert.Null(OperatingProfileChecks.GoalsProblem(OperatingProfileCatalog.Goals));
        Assert.Null(OperatingProfileChecks.GoalsProblem([.. OperatingProfileCatalog.Goals.Reverse()]));
    }
}
