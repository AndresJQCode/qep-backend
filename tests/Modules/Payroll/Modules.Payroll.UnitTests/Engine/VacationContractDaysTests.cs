using Modules.Payroll.Domain;
using Modules.Payroll.Domain.Engine;

namespace Modules.Payroll.UnitTests.Engine;

/// <summary>
/// Los días de vacaciones se cuentan con lo que el contrato cubre de la quincena (la misma regla de <c>WorkedDaysRule</c>): nunca
/// dejan días trabajados negativos ni un día trabajado que el contrato no cubre.
/// </summary>
public sealed class VacationContractDaysTests
{
    private static readonly DateOnly[] MonthStarts =
    [
        new(2027, 2, 1), // 28 days
        new(2028, 2, 1), // 29 days
        new(2027, 4, 1), // 30 days
        new(2027, 1, 1), // 31 days
    ];

    private static EngineInput InputFor(DateOnly quincenaDay, DateOnly contractStart, DateOnly? endedOn, VacationInput vacation) =>
        EngineTestData.Input(quincenaDay, 3_000_000m) with
        {
            ContractStart = contractStart,
            ContractEndedOn = endedOn,
            Vacations = [vacation],
        };

    [Fact]
    public void AContractStartingOnTheTwentiethOfFebruaryWithVacationsToTheEndOfTheMonthLeavesNoDaysWorked()
    {
        var input = InputFor(
            new DateOnly(2027, 2, 20),
            new DateOnly(2027, 2, 20),
            null,
            EngineTestData.Vacation(new DateOnly(2027, 2, 20), new DateOnly(2027, 2, 28), paidHere: true));

        var result = PayrollEngine.Liquidate(input);

        Assert.Equal(9, result.VacationDays);
        Assert.Equal(0, result.WorkedDays);
    }

    [Fact]
    public void AContractStartingOnTheSeventeenthOfAThirtyOneDayMonthWithVacationsToTheEndLeavesNoDaysWorked()
    {
        var input = InputFor(
            new DateOnly(2027, 1, 17),
            new DateOnly(2027, 1, 17),
            null,
            EngineTestData.Vacation(new DateOnly(2027, 1, 17), new DateOnly(2027, 1, 31), paidHere: true));

        var result = PayrollEngine.Liquidate(input);

        Assert.Equal(15, result.VacationDays);
        Assert.Equal(0, result.WorkedDays);
    }

    [Fact]
    public void TheVacationPayAndTheDaysAgree()
    {
        // Paid in advance: 9 days at 3 000 000 ÷ 30, not the 11 of a quincena the contract does not cover.
        var input = InputFor(
            new DateOnly(2027, 2, 20),
            new DateOnly(2027, 2, 20),
            null,
            EngineTestData.Vacation(new DateOnly(2027, 2, 20), new DateOnly(2027, 2, 28), paidHere: true));

        var result = PayrollEngine.Liquidate(input);

        Assert.Equal(900_000m, result.Lines.Single(line => line.Code.StartsWith(VacationPayRule.CodePrefix, StringComparison.Ordinal)).Amount);
    }

    [Fact]
    public void VacationDaysNeverExceedTheCoveredDaysAndTakeAllOfThemWhenTheRangeCoversThem()
    {
        var checkedCases = 0;
        foreach (var monthStart in MonthStarts)
        {
            var last = new DateOnly(monthStart.Year, monthStart.Month, DateTime.DaysInMonth(monthStart.Year, monthStart.Month));
            DateOnly?[] ends = [null, monthStart.AddDays(14), monthStart.AddDays(19), last.AddDays(-1), last];
            foreach (var contractStart in new[] { monthStart, monthStart.AddDays(9), monthStart.AddDays(15), monthStart.AddDays(16), monthStart.AddDays(19), last })
            {
                foreach (var ended in ends)
                {
                    if (ended is { } e && e < contractStart)
                    {
                        continue;
                    }

                    var firstDay = contractStart;
                    var lastDay = ended ?? last.AddDays(10);
                    for (var start = firstDay; start <= lastDay; start = start.AddDays(1))
                    {
                        // Ranges that end inside the contract, up to ten days after the month: they cross quincenas and months.
                        for (var end = start; end <= lastDay; end = end.AddDays(1))
                        {
                            checkedCases += AssertQuincenas(monthStart, contractStart, ended, start, end);
                        }
                    }
                }
            }
        }

        Assert.True(checkedCases > 10_000);
    }

    private static int AssertQuincenas(DateOnly monthStart, DateOnly contractStart, DateOnly? ended, DateOnly start, DateOnly end)
    {
        var count = 0;
        foreach (var quincenaDay in new[] { monthStart, monthStart.AddDays(15) })
        {
            var quincena = QuincenaCalendar.Containing(quincenaDay);
            if (start > quincena.End || end < quincena.Start)
            {
                continue;
            }

            var input = InputFor(quincenaDay, contractStart, ended, EngineTestData.Vacation(start, end, paidHere: false));
            var worked = WorkedDaysRule.Compute(input.Period, input.ContractStart, input.ContractEndedOn);
            var vacation = VacationDaysRule.Compute(input, worked);
            var label = $"contract {contractStart:yyyy-MM-dd}..{ended:yyyy-MM-dd} vacation {start:yyyy-MM-dd}..{end:yyyy-MM-dd} quincena {quincena.Start:yyyy-MM-dd}";

            Assert.True(vacation.Days >= 0, label);
            Assert.True(worked.Days - vacation.Days >= 0, $"{label}: worked {worked.Days} vacation {vacation.Days}");
            Assert.True(vacation.Days <= worked.Days, label);

            // The vacation reaches every day the contract covers: all the covered days are vacation, none is worked.
            if (worked.Days > 0 && start <= worked.CoveredStart && end >= worked.CoveredEnd)
            {
                Assert.True(vacation.Days == worked.Days, $"{label}: worked {worked.Days} vacation {vacation.Days}");
            }

            // It touches none of them: no vacation day.
            if (worked.Days == 0 || end < worked.CoveredStart || start > worked.CoveredEnd)
            {
                Assert.True(vacation.Days == 0, $"{label}: vacation {vacation.Days}");
            }

            count++;
        }

        return count;
    }
}
