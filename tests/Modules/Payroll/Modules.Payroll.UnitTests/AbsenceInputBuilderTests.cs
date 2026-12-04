using Modules.Payroll.Application;
using Modules.Payroll.Domain;
using Modules.Payroll.Domain.Engine;
using Modules.Payroll.UnitTests.Engine;
using static Modules.Payroll.UnitTests.AbsenceTestData;
using static Modules.Payroll.UnitTests.VacationInputBuilderTests;

namespace Modules.Payroll.UnitTests;

/// <summary>
/// De las ausencias registradas a lo que el motor lee (spec 2026-12-03, «Cálculo»): recorte a la quincena, ordinal en la cadena y base
/// del mes anterior al inicio de la cadena, con su orden (QEP, tecleado, salario) y los días cotizados de un mes parcial.
/// </summary>
public sealed class AbsenceInputBuilderTests
{
    private static readonly PayrollActor Ana = new(Guid.Parse("01900000-0000-7000-8000-0000000000a1"), "Ana Gómez");

    private readonly FakePeriods _periods = new();
    private readonly FakeResults _results = new();

    private static HrContractSource Contract(string start = "2025-01-01", string? endedOn = null, params HrSalarySource[] salaries) => new(
        Guid.NewGuid(),
        "Employee",
        "Monthly",
        D(start),
        endedOn is null ? null : D(endedOn),
        salaries.Length == 0 ? [new HrSalarySource(D(start), 3_000_000m, false)] : salaries,
        [new HrAssignmentSource(D(start), "Analista", "Principal", "Bodega", ArlClass.I, false, null)]);

    private static PayrollPeriod Period(string day) =>
        PayrollPeriod.Open(PayrollPeriodId.New(), Tenant, Company, QuincenaCalendar.Containing(D(day)), Ana, Now);

    private void Liquidated(string day, decimal ibc, int workedDays, int vacationDays = 0, int absenceDays = 0)
    {
        var period = Period(day);
        period.RecordLiquidation(Ana, true, "{}", D(day), "2026.12.3", "fp", "[]", Now);
        PayrollLine[] lines =
        [
            new("ibc", PayrollLineGroup.Info, "Ingreso base de cotización del mes", ibc, null, new LineTrace("ibc", [], [], null)),
        ];
        _periods.Add(period);
        _results.Add(period, [new EmployeeResult(
            Employee, "CC", "1020304050", "Ana Pérez", "Analista", "Bodega",
            new EmployeeLiquidation(
                Employee, workedDays, false, false, lines, PayrollSummary.From(lines), MonthAccumulators.Empty, "2026.12.3",
                vacationDays, [], absenceDays),
            "fp", new Dictionary<Guid, decimal>())]);
    }

    private Task<IReadOnlyList<AbsenceInput>> BuildAsync(string periodDay, HrContractSource contract, params Absence[] absences) =>
        new AbsenceInputBuilder(_periods, _results).BuildAsync(
            Period(periodDay), Employee, contract, absences, EngineTestData.ForDate(D(periodDay)), TestContext.Current.CancellationToken);

    [Fact]
    public async Task TheDatesAreClippedToTheMonthAndTheQuincenaWithTheirOrdinal()
    {
        var absence = Make("2026-11-25", "2026-12-20", previousIbc: 2_500_000m);

        var first = Assert.Single(await BuildAsync("2026-12-01", Contract(), absence));
        var second = Assert.Single(await BuildAsync("2026-12-16", Contract(), absence));

        // 25 to 30 November are 6 days: 1 December is day 7 for both halves.
        Assert.Equal(
            new AbsenceInput(
                absence.Id.Value, AbsenceType.GeneralIllness, D("2026-12-01"), D("2026-12-15"), 7, 2_500_000m, 30, VacationIbcSource.Typed),
            first);
        Assert.Equal((D("2026-12-01"), D("2026-12-20"), 7), (second.StartDate, second.EndDate, second.FirstDayNumber));
    }

    [Fact]
    public async Task AnAbsenceOfAnotherMonthOrAfterTheQuincenaIsNotAnInput() =>
        Assert.Empty(await BuildAsync("2026-12-01", Contract(), Make("2026-11-10", "2026-11-12"), Make("2026-12-16", "2026-12-18")));

    [Fact]
    public async Task TheDaysOutsideTheContractAreNotCarried()
    {
        var absence = Make("2026-12-02", "2026-12-12");

        var input = Assert.Single(await BuildAsync("2026-12-01", Contract(start: "2026-12-05", endedOn: "2026-12-10"), absence));

        Assert.Equal((D("2026-12-05"), D("2026-12-10"), 4), (input.StartDate, input.EndDate, input.FirstDayNumber));
    }

    // An extension reads the base of the head of its chain: the head started in October, so the month is September.
    [Fact]
    public async Task AnExtensionUsesTheOrdinalAndTheBaseOfItsChain()
    {
        Liquidated("2026-09-01", 1_400_000m, 15);
        Liquidated("2026-09-16", 2_800_000m, 15);
        Liquidated("2026-11-01", 1_000_000m, 15);
        Liquidated("2026-11-16", 2_000_000m, 15);
        var head = Make("2026-10-20", "2026-11-03", previousIbc: 5_000_000m);
        var extension = Make("2026-12-02", "2026-12-04", extensionOf: head, previousIbc: 9_000_000m);

        var input = Assert.Single(await BuildAsync("2026-12-01", Contract(), head, extension));

        Assert.Equal(
            (16, 2_800_000m, 30, VacationIbcSource.Qep),
            (input.FirstDayNumber, input.PreviousMonthIbc, input.PreviousMonthDays, input.PreviousIbcSource));
    }

    [Fact]
    public async Task APartialPreviousMonthKeepsItsContributedDays()
    {
        Liquidated("2026-11-01", 500_000m, 3, vacationDays: 1, absenceDays: 1);
        Liquidated("2026-11-16", 2_000_000m, 10, absenceDays: 5);

        var input = Assert.Single(await BuildAsync("2026-12-01", Contract(), Make("2026-12-02", "2026-12-04", previousIbc: 9_000_000m)));

        Assert.Equal((2_000_000m, 20, VacationIbcSource.Qep), (input.PreviousMonthIbc, input.PreviousMonthDays, input.PreviousIbcSource));
    }

    [Fact]
    public async Task WithOnlyOneHalfTheTypedValueWins()
    {
        Liquidated("2026-11-16", 2_000_000m, 15);

        var input = Assert.Single(await BuildAsync("2026-12-01", Contract(), Make("2026-12-02", "2026-12-04", previousIbc: 2_500_000m)));

        Assert.Equal((2_500_000m, 30, VacationIbcSource.Typed), (input.PreviousMonthIbc, input.PreviousMonthDays, input.PreviousIbcSource));
    }

    // R-3 (owner, 2026-12-03): no one contributes over 25 SMMLV, so neither a typed base nor a salary of 60,000,000 can be the base of a
    // subsidy. 25 × 1,750,905 = 43,772,625.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATypedBaseOrASalaryIsCappedAtTwentyFiveSmmlv(bool isTyped)
    {
        var contract = Contract(salaries: [new HrSalarySource(D("2025-01-01"), isTyped ? 3_000_000m : 60_000_000m, false)]);

        var input = Assert.Single(await BuildAsync(
            "2026-12-01", contract, Make("2026-12-02", "2026-12-04", previousIbc: isTyped ? 60_000_000m : null)));

        Assert.Equal(
            (43_772_625m, isTyped ? VacationIbcSource.Typed : VacationIbcSource.Salary),
            (input.PreviousMonthIbc, input.PreviousIbcSource));
    }

    // A-3 (owner, 2026-12-03): the base per day never passes 25 SMMLV ÷ 30, also from QEP with a partial month. Salary 50,000,000,
    // hired on 8 October: 23 days and an IBC of 38,333,333 would give 1,666,667 a day; capped, 43,772,625 × 23 ÷ 30 = 33,559,012.5,
    // that is 1,459,087.5 a day.
    [Fact]
    public async Task TheBaseFromQepOfAPartialMonthIsCappedPerDay()
    {
        Liquidated("2026-10-01", 13_333_333m, 8);
        Liquidated("2026-10-16", 38_333_333m, 15);

        var input = Assert.Single(await BuildAsync("2026-11-01", Contract(), Make("2026-11-03", "2026-11-05")));

        Assert.Equal((33_559_012.5m, 23, VacationIbcSource.Qep), (input.PreviousMonthIbc, input.PreviousMonthDays, input.PreviousIbcSource));
        Assert.Equal(1_459_087.5m, input.PreviousMonthIbc / input.PreviousMonthDays);
    }

    // Under the cap per day nothing changes, even with a partial month.
    [Fact]
    public async Task ABaseFromQepUnderTheCapPerDayIsKept()
    {
        Liquidated("2026-10-01", 1_000_000m, 8);
        Liquidated("2026-10-16", 2_300_000m, 15);

        var input = Assert.Single(await BuildAsync("2026-11-01", Contract(), Make("2026-11-03", "2026-11-05")));

        Assert.Equal((2_300_000m, 23), (input.PreviousMonthIbc, input.PreviousMonthDays));
    }

    // The capped base is money with cents, like the typed one (18,2): with an SMMLV whose cap does not divide by 30 it is rounded,
    // not carried with 28 digits into the trace. 1,300,000 × 25 × 23 ÷ 30 = 24,916,666.666… → 24,916,666.67.
    [Fact]
    public void TheCappedBaseIsRoundedToCents()
    {
        var legal = EngineTestData.ForDate(D("2026-11-01"));
        legal = legal with { Smmlv = legal.Smmlv with { Value = 1_300_000m } };

        var capped = new AbsenceBase(40_000_000m, 23, VacationIbcSource.Qep).CappedBy(legal);

        Assert.Equal(24_916_666.67m, capped.Ibc);
    }

    // Two absences of the same month share the month before: it is read once.
    [Fact]
    public async Task ThePreviousMonthIsReadOncePerMonth()
    {
        Liquidated("2026-11-01", 1_000_000m, 15);
        Liquidated("2026-11-16", 2_000_000m, 15);

        var inputs = await BuildAsync("2026-12-01", Contract(), Make("2026-12-02", "2026-12-04"), Make("2026-12-08", "2026-12-09"));

        Assert.Equal([2_000_000m, 2_000_000m], inputs.Select(input => input.PreviousMonthIbc));
        Assert.Equal(2, _periods.FindsByStart);
    }

    [Fact]
    public async Task WithoutQepNorATypedValueItIsTheSalaryOfTheDayBefore()
    {
        var contract = Contract(
            salaries: [new HrSalarySource(D("2025-01-01"), 2_000_000m, false), new HrSalarySource(D("2026-12-02"), 4_000_000m, false)]);

        var input = Assert.Single(await BuildAsync("2026-12-01", contract, Make("2026-12-02", "2026-12-04")));

        Assert.Equal((2_000_000m, 30, VacationIbcSource.Salary), (input.PreviousMonthIbc, input.PreviousMonthDays, input.PreviousIbcSource));
    }
}
