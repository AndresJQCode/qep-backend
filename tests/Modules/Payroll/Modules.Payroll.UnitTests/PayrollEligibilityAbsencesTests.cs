using Modules.Payroll.Application;
using Modules.Payroll.Domain;
using Modules.Payroll.Domain.Engine;
using static Modules.Payroll.UnitTests.AbsenceTestData;

namespace Modules.Payroll.UnitTests;

/// <summary>R1: ningún empleado con una ausencia que toca el mes se liquida (freno), y los motivos son los del spec.</summary>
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
        EligibilityResult result, IEnumerable<Absence> absences, IEnumerable<Vacation> vacations, DateOnly? start = null, DateOnly? end = null) =>
        PayrollEligibility.WithAbsences(result, absences, vacations, start ?? Start, end ?? End);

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

        var blocked = With(result, [Make("2026-11-02", "2026-11-03"), Make("2026-11-08", "2026-11-09")], []);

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

        var blocked = With(result, [Make("2026-11-03", "2026-11-05")], []);

        Assert.Equal(EligibilityStatus.Blocked, blocked.Status);
        Assert.Equal([BlockerReason.AbsenceNotSupported], blocked.Blockers);
        Assert.Same(result.Contract, blocked.Contract);
    }

    [Fact]
    public void EveryTypeBlocks()
    {
        var result = Evaluate(Contract());

        foreach (var type in Enum.GetValues<AbsenceType>())
        {
            var blocked = With(result, [Make("2026-11-03", "2026-11-05", type)], []);
            Assert.Equal([BlockerReason.AbsenceNotSupported], blocked.Blockers);
        }
    }

    [Fact]
    public void AnAbsenceThatEndsAfterTheContractAddsOutsideContract()
    {
        var result = Evaluate(Contract(endedOn: D("2026-11-12")));

        var blocked = With(result, [Make("2026-11-10", "2026-11-20")], []);

        Assert.Equal([BlockerReason.AbsenceNotSupported, BlockerReason.AbsenceOutsideContract], blocked.Blockers);
    }

    [Fact]
    public void AnAbsenceThatStartsBeforeTheContractAddsOutsideContract()
    {
        var result = Evaluate(Contract(startDate: D("2026-11-08")));

        var blocked = With(result, [Make("2026-11-03", "2026-11-10")], []);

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
            result, [Make("2026-11-03", "2026-11-05")], [VacationOn("2026-11-05", "2026-11-09")]);

        Assert.Equal([BlockerReason.AbsenceNotSupported, BlockerReason.AbsenceOverlapsVacation], blocked.Blockers);
    }

    [Fact]
    public void AVacationNextToTheAbsenceDoesNotOverlap()
    {
        var result = Evaluate(Contract());

        var blocked = With(
            result, [Make("2026-11-03", "2026-11-05")], [VacationOn("2026-11-06", "2026-11-09")]);

        Assert.Equal([BlockerReason.AbsenceNotSupported], blocked.Blockers);
    }

    [Fact]
    public void TheAbsenceBlockersJoinTheOthers()
    {
        var result = PayrollEligibility.WithVacations(
            Evaluate(Contract(endedOn: D("2026-11-12"), withAssignment: false)), [VacationOn("2026-11-10", "2026-11-20")]);

        var blocked = With(result, [Make("2026-11-03", "2026-11-05")], []);

        Assert.Equal(
            [BlockerReason.MissingWorkplace, BlockerReason.VacationOutsideContract, BlockerReason.AbsenceNotSupported],
            blocked.Blockers);
    }

    [Fact]
    public void AnExcludedEmployeeIsReturnedAsIs()
    {
        var result = Evaluate(Contract(), subtype: "Apprentice");

        var same = With(result, [Make("2026-11-03", "2026-11-05")], []);

        Assert.Same(result, same);
        Assert.Equal(EligibilityStatus.Excluded, same.Status);
    }
}
