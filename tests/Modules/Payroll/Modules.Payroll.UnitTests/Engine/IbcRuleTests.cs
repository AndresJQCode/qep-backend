using Modules.Payroll.Domain;
using Modules.Payroll.Domain.Engine;

namespace Modules.Payroll.UnitTests.Engine;

public sealed class IbcRuleTests
{
    private static readonly DateOnly FirstHalf = new(2026, 11, 1);

    private static IbcOutcome Ibc(EngineInput input)
    {
        var chain = EngineTestData.Earnings(input);
        return IbcRule.Compute(input, chain.Worked, chain.Salary.Line.Amount, chain.Month);
    }

    private static IbcOutcome IbcWithVacations(EngineInput input)
    {
        var chain = EngineTestData.Earnings(input);
        return IbcRule.Compute(input, chain.Worked, chain.Vacations, chain.Salary.Line.Amount, chain.Month);
    }

    private static EngineInput WithVacation(DateOnly periodDay, MonthAccumulators prior, Func<VacationInput, VacationInput>? adjust = null)
    {
        var vacation = EngineTestData.Vacation(new DateOnly(2026, 12, 14), new DateOnly(2027, 1, 5), paidHere: false);
        return EngineTestData.Input(periodDay, 3_000_000m) with
        {
            Prior = prior,
            Vacations = [adjust?.Invoke(vacation) ?? vacation],
        };
    }

    [Fact]
    public void TheVacationDaysUseThePreviousIbc()
    {
        var outcome = IbcWithVacations(WithVacation(new DateOnly(2026, 12, 1), MonthAccumulators.Empty));

        Assert.Equal(1_500_000m, outcome.SocialSecurityIbc);
        Assert.Equal(1_300_000m, outcome.ArlBase);
        Assert.Equal(1_500_000m, outcome.ParafiscalBase);
        Assert.Equal(1_500_000m, outcome.Line.Amount);
        Assert.Contains(outcome.Line.Trace.Inputs, item => item.Name == "IBC anterior a las vacaciones" && Equals(item.Value, 3_000_000m));
        Assert.Contains(outcome.Line.Trace.Inputs, item => item.Name == "Días de vacaciones del mes" && Equals(item.Value, 2));
        Assert.Contains(outcome.Line.Trace.Inputs, item => item.Name == "Parte de vacaciones" && Equals(item.Value, 200_000m));
    }

    [Fact]
    public void TheSecondHalfCountsTheFirstHalfsVacationDays()
    {
        var prior = MonthAccumulators.Empty with { WorkedDays = 13, SalaryRaw = 1_300_000m, Salary = 1_300_000m };

        var outcome = IbcWithVacations(WithVacation(new DateOnly(2026, 12, 16), prior));

        Assert.Equal(3_000_000m, outcome.SocialSecurityIbc);
        Assert.Equal(1_300_000m, outcome.ArlBase);
        Assert.Equal(3_000_000m, outcome.ParafiscalBase);
    }

    [Fact]
    public void FallbackSalaryNote()
    {
        var outcome = IbcWithVacations(WithVacation(
            new DateOnly(2026, 12, 1),
            MonthAccumulators.Empty,
            vacation => vacation with { PreviousIbcSource = VacationIbcSource.Salary }));

        Assert.Equal("Sin IBC del mes anterior en QEP: se usa el salario", outcome.Line.Trace.Note);
    }

    [Fact]
    public void WithoutVacationsAllThreeBasesAgree()
    {
        var outcome = IbcWithVacations(EngineTestData.Input(new DateOnly(2026, 11, 1)));

        Assert.Equal(outcome.SocialSecurityIbc, outcome.ArlBase);
        Assert.Equal(outcome.SocialSecurityIbc, outcome.ParafiscalBase);
        Assert.DoesNotContain(outcome.Line.Trace.Inputs, item => item.Name == "Parte de vacaciones");
    }

    [Fact]
    public void WithoutNonSalaryTheIbcIsTheSalaryEarnings()
    {
        var input = EngineTestData.Input(new DateOnly(2026, 8, 1), 2_100_000m) with
        {
            Overtime = [EngineTestData.Overtime(SystemConceptKey.ExtraDay, 10m)],
            Incomes = [EngineTestData.Income(SystemConceptKey.Commissions, 100_000m, true)],
        };

        var outcome = Ibc(input);

        Assert.Equal(1_275_000m, outcome.ParafiscalBase);
        Assert.Equal(1_275_000m, outcome.SocialSecurityIbc);
        Assert.Equal("ibc", outcome.Line.Code);
        Assert.Equal(PayrollLineGroup.Info, outcome.Line.Group);
        Assert.Equal(1_275_000m, outcome.Line.Amount);
    }

    [Fact]
    public void NonSalaryOverFortyPercentAddsTheExcess()
    {
        var input = EngineTestData.Input(FirstHalf, 2_000_000m) with
        {
            Incomes = [EngineTestData.Income(SystemConceptKey.OtherIncome, 1_000_000m, false)],
        };

        var outcome = Ibc(input);

        Assert.Equal(1_200_000m, outcome.SocialSecurityIbc);
        Assert.Equal(1_000_000m, outcome.ParafiscalBase);
    }

    // D-1 (owner, 2026-12-02): an occasional payment enters neither the 40 % total nor what is compared against it. By itself it is
    // far over the 40 % here and moves nothing; the same amount as plain non-salary adds its excess.
    [Fact]
    public void AnOccasionalIncomeOverFortyPercentAddsNothing()
    {
        var plain = EngineTestData.Input(new DateOnly(2026, 11, 16), 5_000_000m) with
        {
            Prior = MonthAccumulators.Empty with { WorkedDays = 15, SalaryRaw = 2_500_000m, Salary = 2_500_000m },
        };

        var without = Ibc(plain);
        var occasional = Ibc(plain with { Incomes = [EngineTestData.Occasional(5_000_000m)] });
        var nonSalary = Ibc(plain with { Incomes = [EngineTestData.Income(SystemConceptKey.OtherIncome, 5_000_000m, false)] });

        Assert.Equal(5_000_000m, without.SocialSecurityIbc);
        Assert.Equal(5_000_000m, occasional.SocialSecurityIbc);
        Assert.Equal(5_000_000m, occasional.ArlBase);
        Assert.Equal(5_000_000m, occasional.ParafiscalBase);
        Assert.Equal(6_000_000m, nonSalary.SocialSecurityIbc);
        Assert.Equal(6_000_000m, nonSalary.ArlBase);
        Assert.Equal(5_000_000m, nonSalary.ParafiscalBase);
    }

    [Fact]
    public void TheOccasionalIncomeIsOnlyInTheTraceOfTheIbc()
    {
        var input = EngineTestData.Input(new DateOnly(2026, 11, 16), 5_000_000m) with
        {
            Prior = MonthAccumulators.Empty with
            {
                WorkedDays = 15, SalaryRaw = 2_500_000m, Salary = 2_500_000m, OccasionalIncome = 1_000_000m,
            },
            Incomes = [EngineTestData.Occasional(500_000m)],
        };

        var trace = Ibc(input).Line.Trace;
        var plain = Ibc(input with { Prior = input.Prior with { OccasionalIncome = 0m }, Incomes = [] }).Line.Trace;

        Assert.Contains(trace.Inputs, item => item.Name == "Pagos ocasionales del mes (fuera del IBC)" && Equals(item.Value, 1_500_000m));
        Assert.Contains(trace.Inputs, item => item.Name == "Pagos no salariales del mes" && Equals(item.Value, 0m));
        Assert.Equal("Los pagos ocasionales no entran en el IBC ni en el total del 40 %", trace.Note);
        Assert.Equal(
            ["Devengo salarial del mes", "Pagos no salariales del mes", "Días del mes", "Base antes de piso y tope"],
            plain.Inputs.Select(item => item.Name));
        Assert.Null(plain.Note);
    }

    [Fact]
    public void ExactlyFortyPercentAddsNothing()
    {
        var input = EngineTestData.Input(FirstHalf, 2_400_000m) with
        {
            Incomes = [EngineTestData.Income(SystemConceptKey.OtherIncome, 800_000m, false)],
        };

        Assert.Equal(1_200_000m, Ibc(input).SocialSecurityIbc);
    }

    [Fact]
    public void TheFloorLiftsAnIbcBelowTheMinimumByDays()
    {
        // Eligibility would exclude a 1 200 000 salary: the floor is a defensive guard, so the input is built by hand.
        var input = EngineTestData.Input(FirstHalf, 1_200_000m);

        var outcome = Ibc(input);

        Assert.Equal(600_000m, outcome.ParafiscalBase);
        Assert.Equal(875_453m, outcome.SocialSecurityIbc);
    }

    [Fact]
    public void TheCapIsTwentyFiveMinimums()
    {
        var input = EngineTestData.Input(new DateOnly(2026, 11, 16), 50_000_000m) with
        {
            Prior = MonthAccumulators.Empty with { WorkedDays = 15, SalaryRaw = 25_000_000m, Salary = 25_000_000m },
        };

        Assert.Equal(43_772_625m, Ibc(input).SocialSecurityIbc);
    }

    [Fact]
    public void TheIbcRoundsUpToThePeso()
    {
        var input = EngineTestData.Input(FirstHalf, 2_000_000m) with
        {
            Incomes = [EngineTestData.Income(SystemConceptKey.OtherIncome, 1_000_001m, false)],
        };

        // total 2 000 001 x 0.6 = 1 200 000.6
        Assert.Equal(1_200_001m, Ibc(input).SocialSecurityIbc);
    }

    [Fact]
    public void TransportIsOutsideTheIbc()
    {
        var input = EngineTestData.Input(FirstHalf);
        var chain = EngineTestData.Earnings(input);

        var outcome = Ibc(input);

        Assert.Equal(124_548m, chain.Transport.Line.Amount);
        Assert.Equal(875_453m, outcome.SocialSecurityIbc);
    }

    [Fact]
    public void TheTraceCitesTheLegalValues()
    {
        var line = Ibc(EngineTestData.Input(FirstHalf)).Line;

        Assert.Contains(line.Trace.LegalValues, value => value.Key == "NonSalaryCapRate");
        Assert.Contains(line.Trace.LegalValues, value => value.Key == "IbcCapSmmlv");
        Assert.Contains(line.Trace.LegalValues, value => value.Key == "Smmlv");
    }

    // L-2, L-3, L-4 (spec 2026-12-03): a compensated vacation pays parafiscals only. The first half's travels in the prior.
    [Fact]
    public void CompensatedEntersOnlyTheParafiscalBase()
    {
        var input = EngineTestData.Input(new DateOnly(2026, 12, 16), 3_000_000m) with
        {
            Prior = MonthAccumulators.Empty with { WorkedDays = 15, SalaryRaw = 1_500_000m, Salary = 1_500_000m, CompensatedVacationPay = 100_000m },
        };
        var chain = EngineTestData.Earnings(input);

        var without = IbcRule.Compute(input, chain.Worked, chain.Vacations, chain.Salary.Line.Amount, chain.Month);
        var with = IbcRule.Compute(input, chain.Worked, chain.Vacations, chain.Salary.Line.Amount, chain.Month, compensatedVacationPay: 750_000m);

        Assert.Equal(without.SocialSecurityIbc, with.SocialSecurityIbc);
        Assert.Equal(without.ArlBase, with.ArlBase);
        Assert.Equal(3_000_000m + 850_000m, with.ParafiscalBase);
        Assert.Contains(with.Line.Trace.Inputs, item => item.Name == "Vacaciones compensadas del mes (sólo parafiscales)" && Equals(item.Value, 850_000m));
        Assert.DoesNotContain(
            IbcRule.Compute(EngineTestData.Input(new DateOnly(2026, 12, 1)), chain.Worked, chain.Salary.Line.Amount, chain.Month).Line.Trace.Inputs,
            item => item.Name.StartsWith("Vacaciones compensadas", StringComparison.Ordinal));
    }

    // L-5: neither the numerator nor the total of the 40 %. With 1 100 000 non-salary on 1 500 000 of salary the excess is added;
    // counting the compensation in the total would hide it.
    [Fact]
    public void CompensatedStaysOutOfFortyPercent()
    {
        var plain = EngineTestData.Input(new DateOnly(2026, 12, 1), 3_000_000m) with
        {
            Incomes = [EngineTestData.Income(SystemConceptKey.OtherIncome, 1_100_000m, false)],
        };

        var without = PayrollEngine.Liquidate(plain).Lines.Single(line => line.Code == "ibc");
        var with = PayrollEngine.Liquidate(CompensatedVacationRuleTests.WithCompensated(plain)).Lines.Single(line => line.Code == "ibc");

        Assert.Equal(without.Amount, with.Amount);
        Assert.Contains("superan el 40 %", with.Trace.Note, StringComparison.Ordinal);
    }

    // L-6, L-7: a paid severance or its interest is in no base, not even the total of the 40 %.
    [Fact]
    public void SeverancePaymentStaysOutOfFortyPercent()
    {
        var plain = EngineTestData.Input(new DateOnly(2027, 1, 1), 3_000_000m) with
        {
            Incomes = [EngineTestData.Income(SystemConceptKey.OtherIncome, 1_100_000m, false)],
        };
        var paid = plain with
        {
            Incomes =
            [
                .. plain.Incomes,
                EngineTestData.Income(SystemConceptKey.SeverancePayment, 3_000_000m, false),
                EngineTestData.Income(SystemConceptKey.SeveranceInterestPayment, 360_000m, false),
            ],
        };

        var without = PayrollEngine.Liquidate(plain);
        var with = PayrollEngine.Liquidate(paid);

        foreach (var code in new[] { "ibc", "health_employee", "pension_employee", "compensation_fund", "arl" })
        {
            Assert.Equal(without.Lines.Single(line => line.Code == code).Amount, with.Lines.Single(line => line.Code == code).Amount);
        }

        Assert.Equal(without.Month, with.Month);
    }
}
