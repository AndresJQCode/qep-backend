using Modules.Payroll.Application;
using Modules.Payroll.Domain;
using Modules.Payroll.Domain.Engine;
using static Modules.Payroll.UnitTests.AbsenceTestData;

namespace Modules.Payroll.UnitTests;

/// <summary>Los tipos abiertos se liquidan; uno cerrado, o un día 181, bloquea al empleado. Los motivos son los del spec.</summary>
public sealed class PayrollEligibilityAbsencesTests
{
    private const decimal Smmlv = 1_750_905m;
    private static readonly DateOnly Start = D("2026-11-01");
    private static readonly DateOnly End = D("2026-11-15");

    private static HrContractSource Contract(DateOnly? startDate = null, DateOnly? endedOn = null, bool withAssignment = true)
    {
        var begin = startDate ?? D("2026-01-15");
        return new HrContractSource(
            Guid.NewGuid(), "Employee", "Monthly", begin, endedOn,
            [new HrSalarySource(begin, 2_500_000m, false)],
            withAssignment ? [new HrAssignmentSource(begin, "Analista", "Principal", "Bodega", ArlClass.III, false, null)] : []);
    }

    private static EligibilityResult Evaluate(HrContractSource contract, string subtype = "Standard") =>
        PayrollEligibility.Evaluate(
            new HrEmployeeSource(Guid.NewGuid(), "Ana", "Pérez", "CC", "1020304050", subtype, false, [contract], [DayOfWeek.Sunday]),
            Start, End, Smmlv);

    private static Vacation VacationOn(string start, string end) => Vacation.Create(
        VacationId.New(), Tenant, Company, Employee, VacationOrigin.Qep, D(start), D(end), 5, D(end).AddDays(1), null, [], Now);

    private static EligibilityResult With(
        EligibilityResult result,
        IEnumerable<Absence> absences,
        IEnumerable<Vacation> vacations,
        DateOnly? start = null,
        DateOnly? end = null,
        bool withoutFirstHalfResult = false) =>
        PayrollEligibility.WithAbsences(result, absences, vacations, start ?? Start, end ?? End, withoutFirstHalfResult);

    [Fact]
    public void AnAbsenceThatTheContractNoLongerCoversBlocksWithOutsideContractOnly()
    {
        // Hr ended the contract on the 17th; the absence of the 20th to the 25th now lies after it, in the quincena 16-30.
        var employee = new HrEmployeeSource(
            Guid.NewGuid(), "Ana", "Pérez", "CC", "1020304050", "Standard", false, [Contract(endedOn: D("2026-11-17"))], [DayOfWeek.Sunday]);
        var result = PayrollEligibility.Evaluate(employee, D("2026-11-16"), D("2026-11-30"), Smmlv);

        var blocked = With(result, [Make("2026-11-20", "2026-11-25")], [], D("2026-11-16"), D("2026-11-30"));

        Assert.Equal(EligibilityStatus.Blocked, blocked.Status);
        Assert.Equal([BlockerReason.AbsenceOutsideContract], blocked.Blockers);
    }

    [Fact]
    public void AnAbsenceBeforeTheContractThatTouchesTheQuincenaBlocksWithOutsideContract()
    {
        var result = Evaluate(Contract(startDate: D("2026-11-10")));

        var blocked = With(result, [Make("2026-11-02", "2026-11-06")], []);

        Assert.Equal([BlockerReason.AbsenceOutsideContract], blocked.Blockers);
    }

    [Fact]
    public void AnAbsenceOfTheEarlierPartOfTheMonthThatNeverTouchedThisContractBlocksNothing()
    {
        // The second half of November reads the whole month, but this absence is of the older contract (before the 10th) and does
        // not touch the quincena 16-30 either.
        var employee = new HrEmployeeSource(
            Guid.NewGuid(), "Ana", "Pérez", "CC", "1020304050", "Standard", false, [Contract(startDate: D("2026-11-10"))], [DayOfWeek.Sunday]);
        var result = PayrollEligibility.Evaluate(employee, D("2026-11-16"), D("2026-11-30"), Smmlv);

        var same = With(result, [Make("2026-11-02", "2026-11-06")], [], D("2026-11-16"), D("2026-11-30"));

        Assert.Same(result, same);
    }

    [Fact]
    public void AnOutsideAbsenceAndOneInsideTheContractBothAppear()
    {
        var result = Evaluate(Contract(startDate: D("2026-11-05")));

        var blocked = With(result, [Make("2026-11-02", "2026-11-03"), Make("2026-11-08", "2026-11-09", AbsenceType.UnpaidLeave)], []);

        Assert.Equal([BlockerReason.AbsenceNotSupported, BlockerReason.AbsenceOutsideContract], blocked.Blockers);
    }

    [Fact]
    public void WithoutAbsencesNothingChanges()
    {
        var result = Evaluate(Contract());

        Assert.Same(result, With(result, [], []));
    }

    [Fact]
    public void AnAbsenceInsideTheContractBlocksWithNotSupported()
    {
        var result = Evaluate(Contract());

        var blocked = With(result, [Make("2026-11-03", "2026-11-05", AbsenceType.UnpaidLeave)], []);

        Assert.Equal(EligibilityStatus.Blocked, blocked.Status);
        Assert.Equal([BlockerReason.AbsenceNotSupported], blocked.Blockers);
        Assert.Same(result.Contract, blocked.Contract);
    }

    [Fact]
    public void OnlyTheOpenTypesAreLiquidated()
    {
        var result = Evaluate(Contract());
        AbsenceType[] open = [AbsenceType.GeneralIllness, AbsenceType.WorkAccident, AbsenceType.PaidLeave];

        foreach (var type in Enum.GetValues<AbsenceType>())
        {
            var evaluated = With(result, [Make("2026-11-03", "2026-11-05", type)], []);
            if (open.Contains(type))
            {
                Assert.Same(result, evaluated);
            }
            else
            {
                Assert.Equal([BlockerReason.AbsenceNotSupported], evaluated.Blockers);
            }
        }
    }

    // D-14: the day 181 of a general illness blocks. It started on 15 May 2026, so 10 November is day 180 and the 11th is day 181.
    [Theory]
    [InlineData("2026-11-10", false)]
    [InlineData("2026-11-11", true)]
    [InlineData("2026-12-20", true)]
    public void AnIllnessWithADay181UpToThisQuincenaBlocks(string end, bool blocks)
    {
        var evaluated = With(Evaluate(Contract()), [Make("2026-05-15", end)], []);

        Assert.Equal(blocks ? [BlockerReason.AbsenceNotSupported] : [], evaluated.Blockers);
    }

    // The same illness in October: its day 181 comes after the quincena, so October is liquidated whole.
    [Fact]
    public void ADay181AfterTheQuincenaDoesNotBlockIt()
    {
        var employee = new HrEmployeeSource(
            Guid.NewGuid(), "Ana", "Pérez", "CC", "1020304050", "Standard", false, [Contract()], [DayOfWeek.Sunday]);
        var result = PayrollEligibility.Evaluate(employee, D("2026-10-16"), D("2026-10-31"), Smmlv);

        Assert.Same(result, With(result, [Make("2026-05-15", "2026-12-20")], [], D("2026-10-16"), D("2026-10-31")));
    }

    // The ordinal is of the chain: 178 days in the first link (7 May to 31 October) make 3 November the day 179, 4 the 180 and 5 the 181.
    [Theory]
    [InlineData("2026-11-04", false)]
    [InlineData("2026-11-05", true)]
    public void TheDay181CountsTheWholeChain(string end, bool blocks)
    {
        var head = Make("2026-05-07", "2026-10-31");
        var extension = Make("2026-11-03", end, extensionOf: head);

        var evaluated = With(Evaluate(Contract()), [head, extension], []);

        Assert.Equal(blocks ? [BlockerReason.AbsenceNotSupported] : [], evaluated.Blockers);
    }

    // An open and a closed absence in the month up to this quincena: never liquidated by halves.
    [Fact]
    public void AClosedAbsenceInTheFirstHalfBlocksTheSecondOne()
    {
        var employee = new HrEmployeeSource(
            Guid.NewGuid(), "Ana", "Pérez", "CC", "1020304050", "Standard", false, [Contract()], [DayOfWeek.Sunday]);
        var result = PayrollEligibility.Evaluate(employee, D("2026-11-16"), D("2026-11-30"), Smmlv);

        var blocked = With(
            result, [Make("2026-11-03", "2026-11-04", AbsenceType.UnpaidLeave), Make("2026-11-20", "2026-11-21")], [],
            D("2026-11-16"), D("2026-11-30"));

        Assert.Equal([BlockerReason.AbsenceNotSupported], blocked.Blockers);
    }

    // A new contract from the 16th after an absence paid with the previous one: the month's IBC would lose those days.
    [Fact]
    public void AnAbsenceOfThePreviousContractInTheFirstHalfBlocksTheSecondOne()
    {
        var employee = new HrEmployeeSource(
            Guid.NewGuid(), "Ana", "Pérez", "CC", "1020304050", "Standard", false, [Contract(startDate: D("2026-11-16"))], [DayOfWeek.Sunday]);
        var result = PayrollEligibility.Evaluate(employee, D("2026-11-16"), D("2026-11-30"), Smmlv);

        var blocked = With(result, [Make("2026-11-03", "2026-11-05")], [], D("2026-11-16"), D("2026-11-30"));

        Assert.Equal([BlockerReason.AbsenceNotSupported], blocked.Blockers);
    }

    // R-5 (b): the same contract, but the first half has no result of the employee: nobody paid its absence days and the month would
    // contribute over them. Only an absence with days in the first half that the contract covers matters.
    [Theory]
    [InlineData("2026-11-03", "2026-11-05", "2026-01-15", true, true)]
    [InlineData("2026-11-14", "2026-11-18", "2026-01-15", true, true)]
    [InlineData("2026-11-14", "2026-11-18", "2026-01-15", false, false)]
    [InlineData("2026-11-16", "2026-11-18", "2026-01-15", true, false)]
    [InlineData("2026-10-20", "2026-10-31", "2026-01-15", true, false)]
    public void AnAbsenceInAFirstHalfWithoutAResultBlocksTheSecondOne(
        string from, string to, string contractStart, bool withoutFirstHalfResult, bool blocks)
    {
        var employee = new HrEmployeeSource(
            Guid.NewGuid(), "Ana", "Pérez", "CC", "1020304050", "Standard", false, [Contract(startDate: D(contractStart))], [DayOfWeek.Sunday]);
        var result = PayrollEligibility.Evaluate(employee, D("2026-11-16"), D("2026-11-30"), Smmlv);

        var evaluated = With(result, [Make(from, to)], [], D("2026-11-16"), D("2026-11-30"), withoutFirstHalfResult);

        Assert.Equal(blocks ? [BlockerReason.AbsenceNotSupported] : [], evaluated.Blockers);
    }

    [Fact]
    public void AnAbsenceOfAnEarlierMonthIsIgnored()
    {
        var result = Evaluate(Contract());

        Assert.Same(result, With(result, [Make("2026-10-03", "2026-10-05", AbsenceType.UnpaidLeave)], []));
    }

    [Fact]
    public void AnAbsenceThatEndsAfterTheContractAddsOutsideContract()
    {
        var result = Evaluate(Contract(endedOn: D("2026-11-12")));

        var blocked = With(result, [Make("2026-11-10", "2026-11-20", AbsenceType.UnpaidLeave)], []);

        Assert.Equal([BlockerReason.AbsenceNotSupported, BlockerReason.AbsenceOutsideContract], blocked.Blockers);
    }

    [Fact]
    public void AnAbsenceThatStartsBeforeTheContractAddsOutsideContract()
    {
        var result = Evaluate(Contract(startDate: D("2026-11-08")));

        var blocked = With(result, [Make("2026-11-03", "2026-11-10", AbsenceType.UnpaidLeave)], []);

        Assert.Equal([BlockerReason.AbsenceNotSupported, BlockerReason.AbsenceOutsideContract], blocked.Blockers);
    }

    [Fact]
    public void AnAbsenceAfterTheEndOfTheContractAndAfterTheQuincenaDoesNotTouchIt()
    {
        var result = Evaluate(Contract(endedOn: D("2026-11-12")));

        Assert.Same(result, With(result, [Make("2026-11-20", "2026-11-25")], []));
    }

    [Fact]
    public void AnAbsenceThatSharesADayWithAVacationAddsOverlapsVacation()
    {
        var result = Evaluate(Contract());

        var blocked = With(
            result, [Make("2026-11-03", "2026-11-05", AbsenceType.UnpaidLeave)], [VacationOn("2026-11-05", "2026-11-09")]);

        Assert.Equal([BlockerReason.AbsenceNotSupported, BlockerReason.AbsenceOverlapsVacation], blocked.Blockers);
    }

    [Fact]
    public void AVacationNextToTheAbsenceDoesNotOverlap()
    {
        var result = Evaluate(Contract());

        var blocked = With(
            result, [Make("2026-11-03", "2026-11-05", AbsenceType.UnpaidLeave)], [VacationOn("2026-11-06", "2026-11-09")]);

        Assert.Equal([BlockerReason.AbsenceNotSupported], blocked.Blockers);
    }

    [Fact]
    public void TheAbsenceBlockersJoinTheOthers()
    {
        var result = PayrollEligibility.WithVacations(
            Evaluate(Contract(endedOn: D("2026-11-12"), withAssignment: false)), [VacationOn("2026-11-10", "2026-11-20")]);

        var blocked = With(result, [Make("2026-11-03", "2026-11-05", AbsenceType.UnpaidLeave)], []);

        Assert.Equal(
            [BlockerReason.MissingWorkplace, BlockerReason.VacationOutsideContract, BlockerReason.AbsenceNotSupported],
            blocked.Blockers);
    }

    [Fact]
    public void AnExcludedEmployeeIsReturnedAsIs()
    {
        var result = Evaluate(Contract(), subtype: "Apprentice");

        var same = With(result, [Make("2026-11-03", "2026-11-05", AbsenceType.UnpaidLeave)], []);

        Assert.Same(result, same);
        Assert.Equal(EligibilityStatus.Excluded, same.Status);
    }
}
