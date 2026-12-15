using Modules.Payroll.Domain;
using static Modules.Payroll.UnitTests.AbsenceTestData;

namespace Modules.Payroll.UnitTests;

public sealed class AbsenceTests
{
    [Fact]
    public void CreateStartsAtVersionOneAndKeepsWhatItWasGiven()
    {
        var previous = Make("2026-12-01", "2026-12-05");

        var absence = Make("2026-12-10", "2026-12-12", AbsenceType.GeneralIllness, previous, 2_800_000m, "algo");

        Assert.Equal(1, absence.Version);
        Assert.Equal((AbsenceType.GeneralIllness, D("2026-12-10"), D("2026-12-12")), (absence.Type, absence.StartDate, absence.EndDate));
        Assert.Equal(previous.Id, absence.ExtensionOf);
        Assert.Equal(2_800_000m, absence.PreviousMonthIbc);
        Assert.Equal("algo", absence.Notes);
        Assert.Equal((Now, Now), (absence.CreatedAt, absence.UpdatedAt));
    }

    [Fact]
    public void AnAbsenceCannotEndBeforeItStarts() =>
        Assert.Throws<ArgumentException>(() => Make("2026-12-10", "2026-12-09"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyNotesAreStoredAsNull(string? notes) => Assert.Null(Make("2026-12-10", "2026-12-12", notes: notes).Notes);

    [Fact]
    public void UpdateReplacesEverythingAndRaisesTheVersion()
    {
        var absence = Make("2026-12-10", "2026-12-12", previousIbc: 2_000_000m, notes: "uno");
        var later = Now.AddHours(2);

        absence.Update(AbsenceType.PaidLeave, D("2026-12-11"), D("2026-12-20"), null, null, null, GeneralIllnessTopUpChoice.CompanyPolicy, null, later);

        Assert.Equal(2, absence.Version);
        Assert.Equal((AbsenceType.PaidLeave, D("2026-12-11"), D("2026-12-20")), (absence.Type, absence.StartDate, absence.EndDate));
        Assert.Null(absence.PreviousMonthIbc);
        Assert.Null(absence.Notes);
        Assert.Equal((Now, later), (absence.CreatedAt, absence.UpdatedAt));
    }

    [Fact]
    public void OverlapsIsInclusiveOnBothEnds()
    {
        var absence = Make("2026-12-10", "2026-12-12");

        Assert.True(absence.Overlaps(D("2026-12-12"), D("2026-12-20")));
        Assert.True(absence.Overlaps(D("2026-12-01"), D("2026-12-10")));
        Assert.False(absence.Overlaps(D("2026-12-13"), D("2026-12-20")));
        Assert.False(absence.Overlaps(D("2026-12-01"), D("2026-12-09")));
    }

    [Fact]
    public void ANewAbsenceFollowsTheCompanyPolicy()
    {
        var absence = Make("2026-12-14", "2026-12-18");

        Assert.Equal(GeneralIllnessTopUpChoice.CompanyPolicy, absence.TopUpChoice);
        Assert.Null(absence.TopUpReason);
    }

    [Theory]
    [InlineData(AbsenceType.GeneralIllness, false, "Política interna de prueba", true)]
    [InlineData(AbsenceType.WorkAccident, false, "Política interna de prueba", false)]
    [InlineData(AbsenceType.GeneralIllness, true, "Política interna de prueba", false)]
    [InlineData(AbsenceType.GeneralIllness, false, "  ", false)]
    public void AnExplicitChoiceNeedsAnInitialGeneralIllnessAndAReason(AbsenceType type, bool extension, string reason, bool fits)
    {
        var previous = extension ? Make("2026-12-01", "2026-12-05", type) : null;

        if (fits)
        {
            var absence = Make("2026-12-14", "2026-12-18", type, previous, topUpChoice: GeneralIllnessTopUpChoice.FirstTwoDays, topUpReason: reason);
            Assert.Equal((GeneralIllnessTopUpChoice.FirstTwoDays, reason), (absence.TopUpChoice, absence.TopUpReason));
        }
        else
        {
            Assert.Throws<ArgumentException>(
                () => Make("2026-12-14", "2026-12-18", type, previous, topUpChoice: GeneralIllnessTopUpChoice.FirstTwoDays, topUpReason: reason));
        }
    }

    [Fact]
    public void ThePolicyChoiceStoresNoReason() =>
        Assert.Null(Make("2026-12-14", "2026-12-18", topUpReason: "x").TopUpReason);

    [Fact]
    public void UpdateReplacesTheChoiceAndRaisesTheVersion()
    {
        var absence = Make("2026-12-14", "2026-12-18");

        absence.Update(
            AbsenceType.GeneralIllness, D("2026-12-14"), D("2026-12-18"), null, null, null,
            GeneralIllnessTopUpChoice.FirstTwoDays, "Política interna de prueba", Now);

        Assert.Equal((GeneralIllnessTopUpChoice.FirstTwoDays, "Política interna de prueba", 2L), (absence.TopUpChoice, absence.TopUpReason, absence.Version));

        absence.Update(
            AbsenceType.GeneralIllness, D("2026-12-14"), D("2026-12-18"), null, null, null,
            GeneralIllnessTopUpChoice.CompanyPolicy, "ignorado", Now);

        Assert.Equal(GeneralIllnessTopUpChoice.CompanyPolicy, absence.TopUpChoice);
        Assert.Null(absence.TopUpReason);
        Assert.Equal(3, absence.Version);
    }

    [Theory]
    [InlineData(0, "2026-12-14", "2026-12-18", true)]
    [InlineData(0, "2026-12-15", "2026-12-18", true)]
    [InlineData(0, "2026-12-16", "2026-12-18", false)]
    [InlineData(1, "2026-12-14", "2026-12-14", true)]
    [InlineData(1, "2026-12-15", "2026-12-18", false)]
    [InlineData(2, "2026-12-14", "2026-12-18", false)]
    [InlineData(0, "2026-12-18", "2026-12-14", false)]
    public void TheCountOfDaysOneAndTwoOfAChain(int offset, string from, string to, bool expected) =>
        Assert.Equal(expected, AbsenceChain.HasDayOneOrTwo(Make("2026-12-14", "2026-12-18"), offset, D(from), D(to)));

    [Fact]
    public void ADayCountIsInclusive() => Assert.Equal(3, Make("2026-12-10", "2026-12-12").Days);
}
