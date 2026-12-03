using Modules.Payroll.Domain;
using static Modules.Payroll.UnitTests.AbsenceTestData;

namespace Modules.Payroll.UnitTests;

/// <summary>Los días de ausencia por quincena (D-19): calendario con tope y cierre de quincena. La tabla es la del spec.</summary>
public sealed class AbsenceCalendarTests
{
    private static readonly AbsenceContract Always = new(D("2025-01-01"), null);

    private static AbsenceSpan Span(
        string start, string end, int firstDay = 1, AbsenceType type = AbsenceType.GeneralIllness, AbsenceId? id = null) =>
        new(id ?? AbsenceId.New(), type, D(start), D(end), firstDay);

    private static AbsenceVacationRange Vacation(string start, string end) => new(D(start), D(end));

    private static IReadOnlyList<AbsenceQuincena> Run(
        AbsenceSpan[] absences, AbsenceVacationRange[]? vacations = null, AbsenceContract? contract = null) =>
        AbsenceCalendar.Quincenas(absences, vacations ?? [], [contract ?? Always]);

    private static void AssertInvariant(IEnumerable<AbsenceQuincena> quincenas)
    {
        foreach (var quincena in quincenas)
        {
            Assert.True(quincena.WorkedDays >= 0 && quincena.VacationDays >= 0 && quincena.AbsenceDays >= 0);
            Assert.Equal(quincena.ContractDays, quincena.WorkedDays + quincena.VacationDays + quincena.AbsenceDays);
        }
    }

    [Theory]
    [InlineData("2026-11-10", "2026-11-20", new[] { 6, 5 })]
    [InlineData("2027-01-25", "2027-02-05", new[] { 7, 5 })]
    [InlineData("2026-12-31", "2026-12-31", new[] { 1 })]
    [InlineData("2026-12-16", "2026-12-31", new[] { 15 })]
    [InlineData("2027-02-25", "2027-02-28", new[] { 4 })]
    [InlineData("2027-02-16", "2027-02-28", new[] { 15 })]
    [InlineData("2028-02-16", "2028-02-29", new[] { 15 })]
    [InlineData("2028-02-25", "2028-02-29", new[] { 5 })]
    public void TheDaysOfTheSpecTable(string start, string end, int[] expected)
    {
        var quincenas = Run([Span(start, end)]);

        Assert.Equal(expected, quincenas.Select(quincena => quincena.AbsenceDays));
        AssertInvariant(quincenas);
    }

    [Fact]
    public void ALoneThirtyFirstLeavesFourteenWorkedDays()
    {
        var quincena = Assert.Single(Run([Span("2026-12-31", "2026-12-31")]));

        Assert.Equal((15, 0, 1, 14), (quincena.ContractDays, quincena.VacationDays, quincena.AbsenceDays, quincena.WorkedDays));
    }

    [Fact]
    public void ALateFebruaryRangeKeepsTheRestOfTheSalary()
    {
        var quincena = Assert.Single(Run([Span("2027-02-25", "2027-02-28")]));

        Assert.Equal((15, 4, 11), (quincena.ContractDays, quincena.AbsenceDays, quincena.WorkedDays));
    }

    [Fact]
    public void ContractStartingInFebruaryCountsRealDaysAndAbsenceCoversThemAll()
    {
        var quincena = Assert.Single(Run([Span("2027-02-20", "2027-02-28")], contract: new AbsenceContract(D("2027-02-20"), null)));

        Assert.Equal((9, 9, 0), (quincena.ContractDays, quincena.AbsenceDays, quincena.WorkedDays));
    }

    [Fact]
    public void ContractStartingOnTheSeventeenthOfAThirtyOneDayMonthCoversFifteenDays()
    {
        var quincena = Assert.Single(Run([Span("2027-01-17", "2027-01-31")], contract: new AbsenceContract(D("2027-01-17"), null)));

        Assert.Equal((15, 15, 0), (quincena.ContractDays, quincena.AbsenceDays, quincena.WorkedDays));
    }

    [Fact]
    public void AContractEndingInTheMiddleCutsTheCover()
    {
        var contract = new AbsenceContract(D("2025-01-01"), D("2026-11-10"));

        var tail = Assert.Single(Run([Span("2026-11-08", "2026-11-10")], contract: contract));
        var all = Assert.Single(Run([Span("2026-11-01", "2026-11-10")], contract: contract));

        Assert.Equal((10, 3, 7), (tail.ContractDays, tail.AbsenceDays, tail.WorkedDays));
        Assert.Equal((10, 10, 0), (all.ContractDays, all.AbsenceDays, all.WorkedDays));
    }

    [Fact]
    public void DaysAfterTheContractAreNotCounted()
    {
        var contract = new AbsenceContract(D("2025-01-01"), D("2026-11-10"));

        var quincena = Assert.Single(Run([Span("2026-11-08", "2026-11-14")], contract: contract));

        Assert.Equal(3, quincena.AbsenceDays);
    }

    [Fact]
    public void AnAbsenceBeforeTheContractStartIsNotCounted()
    {
        var quincena = Assert.Single(Run([Span("2026-12-01", "2026-12-12")], contract: new AbsenceContract(D("2026-12-10"), null)));

        Assert.Equal((6, 3, 3), (quincena.ContractDays, quincena.AbsenceDays, quincena.WorkedDays));
    }

    [Fact]
    public void AQuincenaWithoutAContractCountsNothing()
    {
        var quincenas = Run([Span("2026-12-01", "2026-12-12")], contract: new AbsenceContract(D("2027-06-01"), null));

        var quincena = Assert.Single(quincenas);
        Assert.Equal((0, 0, 0), (quincena.ContractDays, quincena.AbsenceDays, quincena.WorkedDays));
    }

    [Fact]
    public void VacationAndAbsenceInTheSameQuincenaShareTheContractDays()
    {
        var quincena = Assert.Single(Run([Span("2026-12-06", "2026-12-15")], [Vacation("2026-12-01", "2026-12-05")]));

        Assert.Equal((15, 5, 10, 0), (quincena.ContractDays, quincena.VacationDays, quincena.AbsenceDays, quincena.WorkedDays));
    }

    [Fact]
    public void AVacationThatCrossesTheQuincenaTakesItsPayrollDaysFirst()
    {
        // The vacation 10..20 takes 6 payroll days of the first quincena (15 - 9) and the absence 1..9 takes what is left.
        var first = Run([Span("2026-12-01", "2026-12-09")], [Vacation("2026-12-10", "2026-12-20")])[0];

        Assert.Equal((15, 6, 9, 0), (first.ContractDays, first.VacationDays, first.AbsenceDays, first.WorkedDays));
    }

    [Fact]
    public void AVacationOutsideWhatTheContractCoversTakesNoDays()
    {
        // Contract A covers 16..18 of the quincena; the vacation of 22..31 belongs to another contract and takes none of those days.
        var contracts = new[] { new AbsenceContract(D("2025-01-01"), D("2026-12-18")), new AbsenceContract(D("2026-12-19"), null) };

        var quincena = Assert.Single(
            AbsenceCalendar.Quincenas([Span("2026-12-17", "2026-12-18")], [Vacation("2026-12-22", "2026-12-31")], contracts));

        Assert.Equal((3, 0, 2, 1), (quincena.ContractDays, quincena.VacationDays, quincena.AbsenceDays, quincena.WorkedDays));
        AssertInvariant([quincena]);
    }

    [Theory]
    [InlineData("2026-12-17", "2026-12-25", "2026-12-31", "2026-12-17", "2026-12-24")]
    [InlineData("2026-12-17", "2026-12-17", "2026-12-18", "2026-12-19", "2026-12-31")]
    [InlineData("2026-12-17", "2026-12-20", "2026-12-22", "2026-12-17", "2026-12-19")]
    [InlineData("2027-02-20", "2027-02-23", "2027-02-28", "2027-02-20", "2027-02-22")]
    [InlineData("2027-02-17", "2027-02-17", "2027-02-18", "2027-02-19", "2027-02-28")]
    [InlineData("2027-02-17", "2027-02-24", "2027-02-25", "2027-02-17", "2027-02-23")]
    public void AVacationAndAnAbsenceInAContractThatStartsMidQuincenaAddUpToTheCoveredDays(
        string contractStart, string absenceStart, string absenceEnd, string vacationStart, string vacationEnd)
    {
        var quincenas = Run(
            [Span(absenceStart, absenceEnd)],
            [Vacation(vacationStart, vacationEnd)],
            new AbsenceContract(D(contractStart), null));

        AssertInvariant(quincenas);
        Assert.All(quincenas, quincena => Assert.Equal(
            ContractCoverage.Of(quincena.Start, quincena.End, D(contractStart), null).Days,
            quincena.WorkedDays + quincena.VacationDays + quincena.AbsenceDays));
    }

    [Fact]
    public void TheThirtyFirstUnderAVacationAddsNoAbsenceDay()
    {
        // The vacation counts 15 payroll days (16..30), so nothing is left for an absence on the 31st.
        var quincena = Assert.Single(Run([Span("2026-12-31", "2026-12-31")], [Vacation("2026-12-16", "2026-12-30")]));

        Assert.Equal((15, 15, 0, 0), (quincena.ContractDays, quincena.VacationDays, quincena.AbsenceDays, quincena.WorkedDays));
    }

    [Fact]
    public void TwoAbsencesInOneQuincenaAreCappedTogether()
    {
        var first = Span("2026-12-16", "2026-12-22");
        var second = Span("2026-12-25", "2026-12-31", type: AbsenceType.PaidLeave);

        var quincena = Assert.Single(Run([first, second]));

        // 7 + 7 calendar days, but the quincena is not covered entirely (23 and 24 work): 14 payroll days.
        Assert.Equal((14, 1), (quincena.AbsenceDays, quincena.WorkedDays));
        Assert.Equal([7, 7], quincena.Shares.Select(share => share.Days));
    }

    [Fact]
    public void TheCapTrimsTheLastAbsenceFirstAndTheClosingAddsToIt()
    {
        var first = Span("2026-12-16", "2026-12-24");
        var second = Span("2026-12-25", "2026-12-31", type: AbsenceType.PaidLeave);

        var quincena = Assert.Single(Run([first, second]));

        // 9 + 7 = 16 calendar days, the 15 of the quincena: the last day trimmed belongs to the second absence.
        Assert.Equal(15, quincena.AbsenceDays);
        Assert.Equal([9, 6], quincena.Shares.Select(share => share.Days));
    }

    [Fact]
    public void TheClosingOfAQuincenaGivesTheExtraDaysToTheLastAbsence()
    {
        var id = AbsenceId.New();

        var quincena = Assert.Single(Run([Span("2027-02-16", "2027-02-28", id: id)]));

        var share = Assert.Single(quincena.Shares);
        Assert.Equal((id, 15), (share.Id, share.Days));
    }

    [Fact]
    public void QuincenasListEveryOneTheAbsencesTouchInOrder()
    {
        var quincenas = Run([Span("2026-11-10", "2027-01-05")]);

        Assert.Equal(
            [D("2026-11-01"), D("2026-11-16"), D("2026-12-01"), D("2026-12-16"), D("2027-01-01")],
            quincenas.Select(quincena => quincena.Start));
        Assert.Equal([6, 15, 15, 15, 5], quincenas.Select(quincena => quincena.AbsenceDays));
        AssertInvariant(quincenas);
    }

    [Fact]
    public void ARangeAtTheEndOfTimeDoesNotOverflow()
    {
        var quincenas = Run([Span("9999-12-10", "9999-12-31")]);

        Assert.Equal(2, quincenas.Count);
    }

    [Theory]
    [InlineData(AbsenceType.GeneralIllness, 1, AbsencePayer.Employer)]
    [InlineData(AbsenceType.GeneralIllness, 2, AbsencePayer.Employer)]
    [InlineData(AbsenceType.GeneralIllness, 3, AbsencePayer.Eps)]
    [InlineData(AbsenceType.GeneralIllness, 180, AbsencePayer.Eps)]
    [InlineData(AbsenceType.GeneralIllness, 181, AbsencePayer.PensionFund)]
    [InlineData(AbsenceType.GeneralIllness, 541, AbsencePayer.PensionFund)]
    [InlineData(AbsenceType.WorkAccident, 1, AbsencePayer.Arl)]
    [InlineData(AbsenceType.WorkAccident, 90, AbsencePayer.Arl)]
    [InlineData(AbsenceType.Maternity, 1, AbsencePayer.Eps)]
    [InlineData(AbsenceType.Paternity, 14, AbsencePayer.Eps)]
    [InlineData(AbsenceType.PaidLeave, 1, AbsencePayer.Employer)]
    public void PayerByTypeAndDayNumber(AbsenceType type, int dayNumber, AbsencePayer expected) =>
        Assert.Equal(expected, AbsenceCalendar.PayerOf(type, dayNumber));

    [Fact]
    public void AnUnpaidLeaveHasNoPayer() => Assert.Null(AbsenceCalendar.PayerOf(AbsenceType.UnpaidLeave, 1));

    [Fact]
    public void PayersFollowTheDayNumberOfTheChain()
    {
        var quincena = Assert.Single(Run([Span("2026-12-06", "2026-12-15")]));

        var payers = Assert.Single(quincena.Shares).Payers;
        Assert.Equal([(AbsencePayer.Employer, 2), (AbsencePayer.Eps, 8)], payers.Select(item => (item.Payer, item.Days)));
    }

    [Fact]
    public void AnExtensionStartsPastTheDaysTheEmployerPays()
    {
        // Eleventh day of the chain onwards: nothing on the employer.
        var quincena = Assert.Single(Run([Span("2026-12-06", "2026-12-15", firstDay: 11)]));

        var payers = Assert.Single(quincena.Shares).Payers;
        Assert.Equal([(AbsencePayer.Eps, 10)], payers.Select(item => (item.Payer, item.Days)));
    }

    [Fact]
    public void ThePensionFundTakesOverFromTheDay181()
    {
        var quincena = Assert.Single(Run([Span("2026-12-06", "2026-12-15", firstDay: 175)]));

        var payers = Assert.Single(quincena.Shares).Payers;
        Assert.Equal(
            [(AbsencePayer.Eps, 6), (AbsencePayer.PensionFund, 4)], payers.Select(item => (item.Payer, item.Days)));
    }

    [Fact]
    public void TrimmedAndClosingDaysKeepThePayerOfTheLastDay()
    {
        var trimmed = Assert.Single(Run([Span("2026-12-16", "2026-12-31")]));
        var closed = Assert.Single(Run([Span("2027-02-16", "2027-02-28")]));

        Assert.Equal([(AbsencePayer.Employer, 2), (AbsencePayer.Eps, 13)], Assert.Single(trimmed.Shares).Payers.Select(item => (item.Payer, item.Days)));
        Assert.Equal([(AbsencePayer.Employer, 2), (AbsencePayer.Eps, 13)], Assert.Single(closed.Shares).Payers.Select(item => (item.Payer, item.Days)));
    }

    [Fact]
    public void AnUnpaidLeaveCountsDaysButListsNoPayer()
    {
        var quincena = Assert.Single(Run([Span("2026-12-06", "2026-12-10", type: AbsenceType.UnpaidLeave)]));

        var share = Assert.Single(quincena.Shares);
        Assert.Equal(5, share.Days);
        Assert.Empty(share.Payers);
    }

    [Fact]
    public void ThePayerDaysAddUpToTheDaysOfTheShare()
    {
        foreach (var quincena in Run([Span("2026-11-20", "2027-03-05")]))
        {
            foreach (var share in quincena.Shares)
            {
                Assert.Equal(share.Days, share.Payers.Sum(item => item.Days));
            }
        }
    }
}
