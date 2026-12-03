using Modules.Payroll.Domain;
using Modules.Payroll.Domain.Engine;

namespace Modules.Payroll.UnitTests.Engine;

/// <summary>Vacaciones compensadas en dinero (spec 2026-12-03, «Motor»): un pago en su quincena, sin días.</summary>
public sealed class CompensatedVacationRuleTests
{
    private static readonly Guid VacationId = Guid.Parse("c0c0c0c0-0000-0000-0000-000000000001");

    internal static CompensatedVacationInput Compensated(decimal days = 7.5m, decimal salary = 3_000_000m) =>
        new(VacationId, new DateOnly(2026, 12, 5), days, salary, new DateOnly(2025, 1, 1));

    internal static EngineInput WithCompensated(EngineInput input, decimal days = 7.5m) =>
        input with { CompensatedVacations = [Compensated(days, input.Salaries[^1].MonthlyAmount)] };

    [Fact]
    public void PaysSalaryOfPaymentDayTimesDaysOver30()
    {
        var input = WithCompensated(EngineTestData.Input(new DateOnly(2026, 12, 1), 3_000_000m), 7.33m);

        var outcome = CompensatedVacationRule.Compute(input);

        var line = Assert.Single(outcome.Lines);
        Assert.Equal("vacation_compensation:" + VacationId, line.Code);
        Assert.Equal(PayrollLineGroup.Earning, line.Group);
        Assert.Equal("Vacaciones compensadas en dinero", line.Label);
        Assert.Null(line.SalaryConstitutive);
        Assert.Equal(733_000m, line.Amount);
        Assert.Equal(733_000m, outcome.Total);
        Assert.Equal("redondeo al peso(salario del pago × días ÷ 30)", line.Trace.Formula);
        Assert.StartsWith("CST art. 189; no cotiza salud, pensión ni ARL; sí parafiscales", line.Trace.Note, StringComparison.Ordinal);
        Assert.Contains("tope de la mitad", line.Trace.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void RoundsToThePeso()
    {
        var input = WithCompensated(EngineTestData.Input(new DateOnly(2026, 12, 1), EngineTestData.Smmlv), 1m);

        // 1 750 905 ÷ 30 = 58 363.5 → 58 364.
        Assert.Equal(58_364m, Assert.Single(CompensatedVacationRule.Compute(input).Lines).Amount);
    }

    [Fact]
    public void KeepsWorkedDays()
    {
        var plain = EngineTestData.Input(new DateOnly(2026, 12, 1), 3_000_000m);

        var without = PayrollEngine.Liquidate(plain);
        var with = PayrollEngine.Liquidate(WithCompensated(plain));

        Assert.Equal(without.WorkedDays, with.WorkedDays);
        Assert.Equal(0, with.VacationDays);
        foreach (var code in new[] { "salary", "transport_allowance", "ibc", "health_employee", "pension_employee", "health_employer", "pension_employer", "arl" })
        {
            Assert.Equal(without.Lines.Single(line => line.Code == code).Amount, with.Lines.Single(line => line.Code == code).Amount);
        }

        Assert.Equal(750_000m, with.Lines.Single(line => line.Code == "vacation_compensation:" + VacationId).Amount);
        Assert.Equal(750_000m, with.Month.CompensatedVacationPay);
        Assert.Equal(0m, without.Month.CompensatedVacationPay);
    }

    [Fact]
    public void TheLineGoesAfterTheEnjoyedVacationPay()
    {
        var input = WithCompensated(EngineTestData.Input(new DateOnly(2026, 12, 1), 3_000_000m)) with
        {
            Vacations = [EngineTestData.Vacation(new DateOnly(2026, 12, 9), new DateOnly(2026, 12, 11), paidHere: true)],
        };

        var codes = PayrollEngine.Liquidate(input).Lines.Select(line => line.Code).ToList();

        var enjoyed = codes.FindIndex(code => code.StartsWith(VacationPayRule.CodePrefix, StringComparison.Ordinal));
        var compensated = codes.FindIndex(code => code.StartsWith(CompensatedVacationRule.CodePrefix, StringComparison.Ordinal));
        Assert.True(enjoyed >= 0 && compensated == enjoyed + 1);
    }

    [Fact]
    public void ABenefitPaymentIsItsOwnLineOutsideEveryBase()
    {
        var plain = EngineTestData.Input(new DateOnly(2026, 12, 1), 3_000_000m);
        var input = plain with
        {
            Incomes =
            [
                EngineTestData.Income(SystemConceptKey.SeverancePayment, 2_000_000m, false),
                EngineTestData.Income(SystemConceptKey.SeveranceInterestPayment, 240_000.4m, false),
            ],
        };

        var outcome = IncomeRule.Compute(input);

        Assert.Equal(["severance_payment:0", "severance_interest_payment:1"], outcome.Lines.Select(line => line.Code));
        Assert.All(outcome.Lines, line => Assert.False(line.SalaryConstitutive));
        Assert.Equal(240_000m, outcome.Lines[1].Amount);
        Assert.All(outcome.Lines, line => Assert.StartsWith("Prestación social (CST art. 128)", line.Trace.Note, StringComparison.Ordinal));
        Assert.Equal(0m, outcome.SalaryIncome);
        Assert.Equal(0m, outcome.NonSalaryIncome);
        Assert.Equal(0m, outcome.OccasionalIncome);
    }
}
