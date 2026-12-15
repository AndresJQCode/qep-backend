using Modules.Payroll.Application;
using Modules.Payroll.Domain;
using static Modules.Payroll.UnitTests.AbsenceTestData;

namespace Modules.Payroll.UnitTests;

public sealed class AbsenceReachTests
{
    [Fact]
    public void QuincenaStartsListEveryQuincenaWhoseInputIncludesTheAbsence() =>
        Assert.Equal(
            [D("2026-12-01"), D("2026-12-16"), D("2027-01-01"), D("2027-01-16")],
            AbsenceReach.QuincenaStarts(Make("2026-12-14", "2027-01-05")));

    [Fact]
    public void ASingleDayReachesItsQuincenaAndTheSecondHalfOfAFirstOne() =>
        Assert.Equal([D("2026-12-01"), D("2026-12-16")], AbsenceReach.QuincenaStarts(Make("2026-12-10", "2026-12-10")));

    [Fact]
    public void ASecondHalfAbsenceReachesOnlyItsOwnQuincena() =>
        Assert.Equal([D("2026-12-16")], AbsenceReach.QuincenaStarts(Make("2026-12-20", "2026-12-22")));

    [Fact]
    public void TheEndOfTimeDoesNotOverflow() =>
        Assert.NotEmpty(AbsenceReach.QuincenaStarts(Make("9999-12-10", "9999-12-31")));

    [Fact]
    public void ItIsAnInputFromTheStartOfTheMonthUpToTheEndOfTheQuincena()
    {
        var absence = Make("2026-12-20", "2027-01-05");

        Assert.False(AbsenceReach.IsInputOf(absence, D("2026-12-01"), D("2026-12-15")));
        Assert.True(AbsenceReach.IsInputOf(absence, D("2026-12-16"), D("2026-12-31")));
        Assert.True(AbsenceReach.IsInputOf(absence, D("2027-01-01"), D("2027-01-15")));
        Assert.False(AbsenceReach.IsInputOf(absence, D("2027-02-01"), D("2027-02-15")));
        Assert.True(AbsenceReach.IsInputOf(Make("2026-12-01", "2026-12-05"), D("2026-12-16"), D("2026-12-31")));
    }

    [Fact]
    public void ReadingsAreClippedToTheMonthAndTheQuincena()
    {
        var absence = Make("2026-11-20", "2027-01-05", previousIbc: 2_000_000m);

        var reading = Assert.Single(AbsenceReach.Readings([absence], D("2026-12-16"), D("2026-12-31")));

        // The first day the December quincena reads is 1 December: day 12 of the absence (20 to 30 November are 11 days).
        Assert.Equal(
            new AbsenceReading(AbsenceType.GeneralIllness, D("2026-12-01"), D("2026-12-31"), 12, 2_000_000m, D("2026-11-20")), reading);
    }

    // The base is the IBC of the month before the start of the chain: moving the head without changing its days changes what is read.
    [Fact]
    public void MovingTheHeadOfTheChainChangesWhatItsExtensionReads()
    {
        var head = Make("2026-11-28", "2026-12-02");
        var extension = Make("2026-12-20", "2026-12-25", extensionOf: head);
        var moved = Make("2026-12-03", "2026-12-07", id: head.Id);

        var before = AbsenceReach.Readings([head, extension], D("2026-12-16"), D("2026-12-31")).Single(item => item.From == D("2026-12-20"));
        var after = AbsenceReach.Readings([moved, extension], D("2026-12-16"), D("2026-12-31")).Single(item => item.From == D("2026-12-20"));

        Assert.Equal(before.FirstDayNumber, after.FirstDayNumber);
        Assert.NotEqual(before, after);
    }

    [Fact]
    public void ExtendingTheEndPastTheQuincenaChangesNothingItReads()
    {
        var before = Make("2026-12-10", "2026-12-20");
        var after = Make("2026-12-10", "2026-12-25", id: before.Id);

        Assert.Equal(
            AbsenceReach.Readings([before], D("2026-12-01"), D("2026-12-15")),
            AbsenceReach.Readings([after], D("2026-12-01"), D("2026-12-15")));
        Assert.NotEqual(
            AbsenceReach.Readings([before], D("2026-12-16"), D("2026-12-31")),
            AbsenceReach.Readings([after], D("2026-12-16"), D("2026-12-31")));
    }

    [Fact]
    public void NotesAreNotRead()
    {
        var before = Make("2026-12-10", "2026-12-12", notes: "uno");
        var after = Make("2026-12-10", "2026-12-12", notes: "dos", id: before.Id);

        Assert.Equal(
            AbsenceReach.Readings([before], D("2026-12-01"), D("2026-12-15")),
            AbsenceReach.Readings([after], D("2026-12-01"), D("2026-12-15")));
    }

    [Fact]
    public void ALaterExtensionIsNotReadByAnEarlierQuincena()
    {
        var first = Make("2026-12-01", "2026-12-05");
        var later = Make("2027-01-10", "2027-01-12", extensionOf: first);

        Assert.Equal(
            AbsenceReach.Readings([first], D("2026-12-01"), D("2026-12-15")),
            AbsenceReach.Readings([first, later], D("2026-12-01"), D("2026-12-15")));
    }

    [Fact]
    public void ShorteningAnEarlierLinkChangesTheDayNumberOfTheNext()
    {
        var first = Make("2026-12-01", "2026-12-10");
        var second = Make("2026-12-20", "2026-12-25", extensionOf: first);
        var shorter = Make("2026-12-01", "2026-12-08", id: first.Id);

        var before = AbsenceReach.Readings([first, second], D("2026-12-16"), D("2026-12-31"));
        var after = AbsenceReach.Readings([shorter, second], D("2026-12-16"), D("2026-12-31"));

        Assert.NotEqual(before, after);
        Assert.Equal(11, before.Single(item => item.From == D("2026-12-20")).FirstDayNumber);
        Assert.Equal(9, after.Single(item => item.From == D("2026-12-20")).FirstDayNumber);
    }

    [Fact]
    public void TheChainHeadIbcTravelsWithEveryLink()
    {
        var first = Make("2026-12-01", "2026-12-10", previousIbc: 3_000_000m);
        var second = Make("2026-12-20", "2026-12-25", extensionOf: first, previousIbc: 9_000_000m);

        var readings = AbsenceReach.Readings([first, second], D("2026-12-16"), D("2026-12-31"));

        Assert.All(readings, reading => Assert.Equal(3_000_000m, reading.ChainIbc));
    }

    [Fact]
    public void ChangedAbsencesIncludeTheDescendantsOfTheChain()
    {
        var first = Make("2026-12-01", "2026-12-10");
        var second = Make("2026-12-20", "2026-12-25", extensionOf: first);
        var alone = Make("2026-11-01", "2026-11-03");
        var shorter = Make("2026-12-01", "2026-12-08", id: first.Id);

        var affected = AbsenceReach.Affected([first, second, alone], [shorter, second, alone]);

        Assert.Equal(
            new[] { first.Id.Value, second.Id.Value }.Order(), affected.Select(item => item.Id.Value).Distinct().Order());
    }

    [Fact]
    public void AnEditOfOnlyTheNotesAffectsNothing()
    {
        var before = Make("2026-12-10", "2026-12-12", notes: "uno");
        var after = Make("2026-12-10", "2026-12-12", notes: "dos", id: before.Id);

        Assert.Empty(AbsenceReach.Affected([before], [after]));
    }

    [Fact]
    public void ACreationAffectsTheNewAbsenceAndADeletionTheOldOne()
    {
        var existing = Make("2026-12-10", "2026-12-12");
        var added = Make("2026-12-20", "2026-12-22");

        Assert.Equal([added.Id], AbsenceReach.Affected([existing], [existing, added]).Select(item => item.Id));
        Assert.Equal([existing.Id], AbsenceReach.Affected([existing, added], [added]).Select(item => item.Id));
    }

    [Fact]
    public void TheReadingCarriesTheChoiceOnlyWhereDayOneOrTwoFalls()
    {
        var illness = Make("2026-12-14", "2026-12-18", topUpChoice: GeneralIllnessTopUpChoice.FirstTwoDays, topUpReason: "Política interna de prueba");
        var accident = Make("2026-12-14", "2026-12-18", AbsenceType.WorkAccident);

        Assert.Equal(
            GeneralIllnessTopUpChoice.FirstTwoDays, Assert.Single(AbsenceReach.Readings([illness], D("2026-12-01"), D("2026-12-15"))).TopUpChoice);
        Assert.Null(Assert.Single(AbsenceReach.Readings([illness], D("2026-12-16"), D("2026-12-31"))).TopUpChoice);
        Assert.Null(Assert.Single(AbsenceReach.Readings([accident], D("2026-12-01"), D("2026-12-15"))).TopUpChoice);
        Assert.Null(Assert.Single(AbsenceReach.Readings([accident], D("2026-12-16"), D("2026-12-31"))).TopUpChoice);
    }

    [Fact]
    public void AnExtensionReadsTheChoiceOfItsInitialOnDayTwo()
    {
        var head = Make("2026-12-15", "2026-12-15", topUpChoice: GeneralIllnessTopUpChoice.None, topUpReason: "Política interna de prueba");
        var extension = Make("2026-12-16", "2026-12-18", extensionOf: head);

        var reading = AbsenceReach.Readings([head, extension], D("2026-12-16"), D("2026-12-31")).Single(item => item.From == D("2026-12-16"));

        Assert.Equal(GeneralIllnessTopUpChoice.None, reading.TopUpChoice);
    }

    [Fact]
    public void AChoiceChangeReachesOnlyTheQuincenasOfDaysOneAndTwo()
    {
        var before = Make("2026-12-14", "2026-12-18");
        var after = Make("2026-12-14", "2026-12-18", id: before.Id, topUpChoice: GeneralIllnessTopUpChoice.FirstTwoDays, topUpReason: "Política interna de prueba");

        Assert.Equal([D("2026-12-01")], AbsenceReach.TopUpStarts([before], [after]));
        Assert.Empty(AbsenceReach.Affected([before], [after]));

        var head = Make("2026-12-15", "2026-12-15");
        var extension = Make("2026-12-16", "2026-12-18", extensionOf: head);
        var changed = Make("2026-12-15", "2026-12-15", id: head.Id, topUpChoice: GeneralIllnessTopUpChoice.None, topUpReason: "Política interna de prueba");

        Assert.Equal([D("2026-12-01"), D("2026-12-16")], AbsenceReach.TopUpStarts([head, extension], [changed, extension]));
    }

    [Fact]
    public void AReasonOnlyChangeReachesNothing()
    {
        var before = Make("2026-12-14", "2026-12-18", topUpChoice: GeneralIllnessTopUpChoice.FirstTwoDays, topUpReason: "Política interna de prueba");
        var after = Make("2026-12-14", "2026-12-18", id: before.Id, topUpChoice: GeneralIllnessTopUpChoice.FirstTwoDays, topUpReason: "Otro motivo de prueba");

        Assert.Empty(AbsenceReach.TopUpStarts([before], [after]));
        Assert.Empty(AbsenceReach.Affected([before], [after]));
    }
}
