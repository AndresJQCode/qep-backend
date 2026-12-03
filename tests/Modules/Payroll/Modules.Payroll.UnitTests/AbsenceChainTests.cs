using Modules.Payroll.Domain;
using static Modules.Payroll.UnitTests.AbsenceTestData;

namespace Modules.Payroll.UnitTests;

public sealed class AbsenceChainTests
{
    [Theory]
    [InlineData(AbsenceType.GeneralIllness, true)]
    [InlineData(AbsenceType.WorkAccident, true)]
    [InlineData(AbsenceType.Maternity, false)]
    [InlineData(AbsenceType.Paternity, false)]
    [InlineData(AbsenceType.PaidLeave, false)]
    [InlineData(AbsenceType.UnpaidLeave, false)]
    public void OnlyIllnessAndWorkAccidentExtend(AbsenceType type, bool expected) =>
        Assert.Equal(expected, AbsenceChain.CanExtend(type));

    [Fact]
    public void AnExtensionStartingTheNextDayIsValid()
    {
        var previous = Make("2026-12-01", "2026-12-10");

        Assert.Null(AbsenceChain.ExtensionProblem(AbsenceType.GeneralIllness, D("2026-12-11"), previous));
    }

    [Fact]
    public void AnInterruptionOf30DaysIsTheLimitAnd31IsOver()
    {
        var previous = Make("2026-12-01", "2026-12-10");

        // 11 to 40 December-January: the gap is the days strictly between the end and the new start.
        Assert.Null(AbsenceChain.ExtensionProblem(AbsenceType.GeneralIllness, D("2026-12-10").AddDays(31), previous));
        Assert.NotNull(AbsenceChain.ExtensionProblem(AbsenceType.GeneralIllness, D("2026-12-10").AddDays(32), previous));
    }

    [Fact]
    public void AnExtensionMustStartAfterThePreviousEnds()
    {
        var previous = Make("2026-12-01", "2026-12-10");

        Assert.NotNull(AbsenceChain.ExtensionProblem(AbsenceType.GeneralIllness, D("2026-12-10"), previous));
        Assert.NotNull(AbsenceChain.ExtensionProblem(AbsenceType.GeneralIllness, D("2026-12-05"), previous));
    }

    [Fact]
    public void AnExtensionKeepsTheTypeOfThePrevious()
    {
        var previous = Make("2026-12-01", "2026-12-10", AbsenceType.WorkAccident);

        Assert.NotNull(AbsenceChain.ExtensionProblem(AbsenceType.GeneralIllness, D("2026-12-11"), previous));
        Assert.Null(AbsenceChain.ExtensionProblem(AbsenceType.WorkAccident, D("2026-12-11"), previous));
    }

    [Fact]
    public void ATypeThatDoesNotExtendCannotBeAnExtension()
    {
        var previous = Make("2026-12-01", "2026-12-10", AbsenceType.PaidLeave);

        Assert.NotNull(AbsenceChain.ExtensionProblem(AbsenceType.PaidLeave, D("2026-12-11"), previous));
    }

    [Fact]
    public void OffsetsCountTheIllnessDaysBeforeEachLinkWithoutTheInterruptions()
    {
        var first = Make("2026-12-01", "2026-12-10");
        var second = Make("2026-12-25", "2026-12-30", extensionOf: first);
        var third = Make("2027-01-10", "2027-01-12", extensionOf: second);
        var alone = Make("2026-11-01", "2026-11-03");

        var offsets = AbsenceChain.Offsets([third, alone, second, first]);

        Assert.Equal(0, offsets[first.Id]);
        Assert.Equal(10, offsets[second.Id]);
        Assert.Equal(16, offsets[third.Id]);
        Assert.Equal(0, offsets[alone.Id]);
    }

    [Fact]
    public void AnExtensionWhosePreviousIsNotInTheListStartsAtZero()
    {
        var missing = Make("2026-12-01", "2026-12-10");
        var orphan = Make("2026-12-20", "2026-12-22", extensionOf: missing);

        Assert.Equal(0, AbsenceChain.Offsets([orphan])[orphan.Id]);
    }

    [Fact]
    public void DescendantsAreEveryLaterLinkOfTheChain()
    {
        var first = Make("2026-12-01", "2026-12-10");
        var second = Make("2026-12-25", "2026-12-30", extensionOf: first);
        var third = Make("2027-01-10", "2027-01-12", extensionOf: second);
        var alone = Make("2026-11-01", "2026-11-03");

        var fromSecond = AbsenceChain.WithDescendants([first, second, third, alone], [second.Id]);
        var fromFirst = AbsenceChain.WithDescendants([first, second, third, alone], [first.Id]);

        Assert.Equal(new[] { second.Id, third.Id }.Select(id => id.Value).Order(), fromSecond.Select(id => id.Value).Order());
        Assert.Equal(new[] { first.Id, second.Id, third.Id }.Select(id => id.Value).Order(), fromFirst.Select(id => id.Value).Order());
        Assert.Empty(AbsenceChain.WithDescendants([first, second, third, alone], []));
    }

    [Fact]
    public void TheChainHeadIsTheFirstLink()
    {
        var first = Make("2026-12-01", "2026-12-10", previousIbc: 3_000_000m);
        var second = Make("2026-12-25", "2026-12-30", extensionOf: first, previousIbc: 9_000_000m);
        var third = Make("2027-01-10", "2027-01-12", extensionOf: second);

        var heads = AbsenceChain.Heads([third, second, first]);

        Assert.Equal(first.Id, heads[third.Id]);
        Assert.Equal(first.Id, heads[second.Id]);
        Assert.Equal(first.Id, heads[first.Id]);
    }
}
