using Modules.Payroll.Application;
using Modules.Payroll.Domain;
using Modules.Payroll.Domain.Engine;
using Modules.Payroll.UnitTests.Engine;

namespace Modules.Payroll.UnitTests;

/// <summary>El total de novedades de cada fila del período: ingresos menos deducciones capturados, sin lo que deriva el motor.</summary>
public sealed class PeriodInputsTotalTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Company = Guid.Parse("01900000-0000-7000-8000-0000000000c1");
    private static readonly Guid Ana = Guid.Parse("01900000-0000-7000-8000-0000000000e1");
    private static readonly Guid Beto = Guid.Parse("01900000-0000-7000-8000-0000000000e2");
    private static readonly Guid Carla = Guid.Parse("01900000-0000-7000-8000-0000000000e3");
    private static readonly Guid Commissions = Guid.Parse("00000000-0000-0000-0002-000000000001");
    private static readonly PayrollActor Actor = new(Guid.Parse("01900000-0000-7000-8000-0000000000a1"), "Ana Gómez");
    private static readonly DateTimeOffset T0 = new(2026, 11, 10, 15, 0, 0, TimeSpan.Zero);

    private static readonly IReadOnlyDictionary<Guid, decimal> NoOvertime = new Dictionary<Guid, decimal>();

    private static Guid OtherDeduction => SystemConcepts.All.Single(item => item.Key == SystemConceptKey.OtherDeduction).Id;

    private static PeriodInputDraft Income(decimal amount, bool alreadyPaid = false) =>
        new(Commissions, ConceptKind.Income, null, amount, true, AlreadyPaid: alreadyPaid);

    private static PeriodInputDraft Deduction(decimal amount) => new(OtherDeduction, ConceptKind.Deduction, null, amount, null);

    private static PeriodInputDraft Hours(decimal hours) => new(SystemConcepts.All[0].Id, ConceptKind.Overtime, hours, null, null);

    private static PayrollPeriod Open() => PayrollPeriod.Open(
        PayrollPeriodId.New(),
        Tenant,
        Company,
        (new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 15), PayrollHalf.First),
        Actor,
        T0);

    [Fact]
    public void TheTotalIsIncomesMinusDeductionsOfEachEmployee()
    {
        var period = Open();
        period.ReplaceInputs(Ana, [Income(500_000m), Income(100_000m, alreadyPaid: true), Deduction(20_000m)], Actor, T0);
        period.ReplaceInputs(Beto, [Deduction(30_000m)], Actor, T0);

        var totals = PeriodInputsTotal.ByEmployee(period.Inputs, NoOvertime);

        Assert.Equal(580_000m, totals[Ana]);
        Assert.Equal(-30_000m, totals[Beto]);
    }

    [Fact]
    public void EachLineIsRoundedToThePesoLikeTheEngine()
    {
        var period = Open();
        period.ReplaceInputs(Ana, [Income(1_000.4m), Income(1_000.4m), Deduction(100.6m)], Actor, T0);

        Assert.Equal(1_899m, PeriodInputsTotal.ByEmployee(period.Inputs, NoOvertime)[Ana]);
    }

    [Fact]
    public void OvertimeAddsTheValueGivenForTheEmployee()
    {
        var period = Open();
        period.ReplaceInputs(Ana, [Hours(4.5m)], Actor, T0);
        period.ReplaceInputs(Beto, [Hours(2m), Income(50_000m)], Actor, T0);

        var totals = PeriodInputsTotal.ByEmployee(
            period.Inputs, new Dictionary<Guid, decimal> { [Ana] = 66_964m, [Beto] = 10_000m });

        Assert.Equal(66_964m, totals[Ana]);
        Assert.Equal(60_000m, totals[Beto]);
    }

    [Fact]
    public void AnEmployeeWithHoursButNoValueAddsZeroForThem()
    {
        var period = Open();
        period.ReplaceInputs(Ana, [Hours(4.5m)], Actor, T0);
        period.ReplaceInputs(Beto, [Hours(2m), Income(50_000m)], Actor, T0);

        var totals = PeriodInputsTotal.ByEmployee(period.Inputs, NoOvertime);

        Assert.Equal(0m, totals[Ana]);
        Assert.Equal(50_000m, totals[Beto]);
    }

    [Fact]
    public void AnEmployeeWithoutInputsStillHasNoTotalEvenWithAValue()
    {
        var period = Open();
        period.ReplaceInputs(Ana, [Income(10m)], Actor, T0);

        var totals = PeriodInputsTotal.ByEmployee(period.Inputs, new Dictionary<Guid, decimal> { [Carla] = 66_964m });

        Assert.Null(PeriodInputsTotal.Of(totals, Carla));
    }

    [Fact]
    public void AnEmployeeWithoutInputsHasNoTotal()
    {
        var period = Open();
        period.ReplaceInputs(Ana, [Income(10m)], Actor, T0);

        Assert.False(PeriodInputsTotal.ByEmployee(period.Inputs, NoOvertime).ContainsKey(Carla));
        Assert.Null(PeriodInputsTotal.Of(PeriodInputsTotal.ByEmployee(period.Inputs, NoOvertime), Carla));
        Assert.Equal(10m, PeriodInputsTotal.Of(PeriodInputsTotal.ByEmployee(period.Inputs, NoOvertime), Ana));
    }

    [Fact]
    public void FromSavedSumsOnlyTheOvertimeLinesOfEachResult()
    {
        var withHours = Saved(
            Ana,
            Line($"overtime:{SystemConcepts.All[0].Id}", 66_964m),
            Line($"overtime:{SystemConcepts.All[1].Id}", 1_000m),
            Line($"income:{Commissions}:0", 500_000m),
            Line("salary", 1_250_000m));
        var withoutHours = Saved(Beto, Line("salary", 1_250_000m));

        var values = PeriodInputsTotal.FromSaved([withHours, withoutHours]);

        Assert.Equal(67_964m, values[Ana]);
        Assert.Equal(0m, values.GetValueOrDefault(Beto));
    }

    [Fact]
    public void FromPlanValuesOnlyTheLiquidableEmployees()
    {
        var plain = EngineTestData.Input(new DateOnly(2026, 11, 1), 2_500_000m);
        var input = plain with
        {
            Settings = plain.Settings with { OvertimeBase = OvertimeBase.SalaryAndMonthSalaryIncome },
            Overtime = [EngineTestData.Overtime(SystemConceptKey.ExtraDay, 4.5m)],
            Incomes = [EngineTestData.Income(SystemConceptKey.Commissions, 500_000m, true)],
        };
        var plan = new LiquidationPlan(
            input.Legal,
            [Planned(input)],
            [],
            [new BlockedEmployeeDto(Beto, ["NoContract"])],
            "fingerprint",
            [],
            []);

        var values = PeriodInputsTotal.FromPlan(plan);

        // Base 2 500 000 + 500 000; 4,5 × 1,25 × 3 000 000 × 6 ÷ (30 × 42) = 80 357,14.
        Assert.Equal(80_357m, values[EngineTestData.EmployeeId]);
        Assert.False(values.ContainsKey(Beto));
    }

    private static PayrollLine Line(string code, decimal amount) => new(
        code, PayrollLineGroup.Earning, code, amount, null, new LineTrace("prueba", [], [], null));

    private static EmployeeResult Saved(Guid employeeId, params PayrollLine[] lines) => new(
        employeeId,
        "CC",
        "1001",
        "Ana Gómez",
        null,
        null,
        PayrollEngine.Liquidate(EngineTestData.Input(new DateOnly(2026, 11, 1))) with
        {
            EmployeeId = employeeId,
            Lines = lines,
            Summary = PayrollSummary.From(lines),
        },
        "fingerprint",
        new Dictionary<Guid, decimal>());

    private static PlannedEmployee Planned(EngineInput input) => new(
        new HrEmployeeSource(input.EmployeeId, "Ana", "Gómez", "CC", "1001", "None", false, [], []),
        new EligibilityResult(EligibilityStatus.Liquidable, null, [], null, null, null, null),
        input,
        "fingerprint");
}
