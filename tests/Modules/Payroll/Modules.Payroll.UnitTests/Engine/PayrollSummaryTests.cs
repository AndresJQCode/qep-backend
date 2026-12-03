using System.Text.Json;
using System.Text.Json.Nodes;
using Modules.Payroll.Application;
using Modules.Payroll.Domain;
using Modules.Payroll.Domain.Engine;

namespace Modules.Payroll.UnitTests.Engine;

/// <summary>Los totales con los tres pagos del spec 2026-12-03 (vacaciones compensadas, pago de cesantías y de sus intereses).</summary>
public sealed class PayrollSummaryTests
{
    private static PayrollLine Line(string code, PayrollLineGroup group, decimal amount, bool? salaryConstitutive = null) =>
        new(code, group, code, amount, salaryConstitutive, new LineTrace("f", [], [], null));

    private static readonly IReadOnlyList<PayrollLine> Lines =
    [
        Line("salary", PayrollLineGroup.Earning, 1_000_000m),
        Line("vacation_compensation:" + Guid.Empty, PayrollLineGroup.Earning, 200_000m),
        Line("income:" + Guid.Empty + ":0", PayrollLineGroup.Earning, 50_000m, false),
        Line("severance_payment:1", PayrollLineGroup.Earning, 300_000m, false),
        Line("severance_interest_payment:2", PayrollLineGroup.Earning, 36_000m, false),
        Line("health_employee", PayrollLineGroup.Deduction, 40_000m),
        Line("compensation_fund", PayrollLineGroup.EmployerContribution, 48_000m),
        Line("severance", PayrollLineGroup.Provision, 83_300m),
    ];

    // D-1 (spec 2026-12-03): the three payments are earned and paid, but they settle what was already provisioned, so the employer
    // cost leaves them out. The parafiscals of the compensation do stay: they are a new cost.
    [Fact]
    public void PaymentsCountInEarnedNotInEmployerCost()
    {
        var summary = PayrollSummary.From(Lines);

        Assert.Equal(200_000m, summary.CompensatedVacationPay);
        Assert.Equal(300_000m, summary.SeverancePayment);
        Assert.Equal(36_000m, summary.SeveranceInterestPayment);
        Assert.Equal(50_000m, summary.NonSalaryIncome);
        Assert.Equal(1_586_000m, summary.TotalEarned);
        Assert.Equal(1_546_000m, summary.Net);
        Assert.Equal(1_000_000m + 50_000m + 48_000m + 83_300m, summary.EmployerCost);
    }

    [Fact]
    public void TheSumAddsThePayments()
    {
        var one = PayrollSummary.From(Lines);

        var sum = PayrollSummary.Sum([one, one]);

        Assert.Equal(400_000m, sum.CompensatedVacationPay);
        Assert.Equal(600_000m, sum.SeverancePayment);
        Assert.Equal(72_000m, sum.SeveranceInterestPayment);
        Assert.Equal(2 * one.EmployerCost, sum.EmployerCost);
    }

    // A result saved by 2026.12.3 has none of the three fields: it reads as 0, not as an error.
    [Fact]
    public void OldSummaryJsonReadsZero()
    {
        var node = JsonSerializer.SerializeToNode(PayrollSummary.From(Lines), PayrollJson.Options)!.AsObject();
        Assert.True(node.Remove("compensatedVacationPay"));
        Assert.True(node.Remove("severancePayment"));
        Assert.True(node.Remove("severanceInterestPayment"));

        var old = node.Deserialize<PayrollSummary>(PayrollJson.Options)!;

        Assert.Equal(0m, old.CompensatedVacationPay);
        Assert.Equal(0m, old.SeverancePayment);
        Assert.Equal(0m, old.SeveranceInterestPayment);
        Assert.Equal(1_586_000m, old.TotalEarned);
    }

    [Fact]
    public void TheTotalsDtoCarriesThePayments()
    {
        var dto = PayrollTotalsDto.From(PayrollSummary.From(Lines));

        Assert.Equal(200_000m, dto.CompensatedVacationPay);
        Assert.Equal(300_000m, dto.SeverancePayment);
        Assert.Equal(36_000m, dto.SeveranceInterestPayment);
    }
}
