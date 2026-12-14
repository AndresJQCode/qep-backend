using Modules.Payroll.Domain;

namespace Modules.Payroll.UnitTests;

/// <summary>Regla del saldo de vacaciones (spec 2026-12-13 § 2). Los esperados son literales resueltos a mano.</summary>
public sealed class VacationBalanceCalculatorTests
{
    private static readonly DateOnly Today = new(2026, 12, 13);

    private static VacationAccrualSpan Employee(DateOnly start, DateOnly? endedOn = null) => new("Employee", start, endedOn);

    private static VacationBalance Initial(decimal days, DateOnly asOfDate) => VacationBalance.Create(
        VacationBalanceId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), days, asOfDate,
        DateTimeOffset.UnixEpoch);

    private static Vacation Enjoyed(DateOnly start, int businessDays) => Vacation.Create(
        VacationId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), VacationOrigin.Qep, start,
        start.AddDays(businessDays - 1), businessDays, start.AddDays(businessDays), null, [], DateTimeOffset.UnixEpoch);

    private static Vacation Compensated(DateOnly paidOn, decimal days) => Vacation.Create(
        VacationId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), VacationOrigin.Qep, paidOn,
        paidOn, 0, paidOn, null, [], DateTimeOffset.UnixEpoch, VacationKind.Compensated, days);

    private static VacationBalanceFigures Compute(
        VacationAccrualSpan contract, VacationBalance? initial = null, params Vacation[] vacations) =>
        VacationBalanceCalculator.Compute([contract], initial, vacations, Today);

    [Fact]
    public void OneYearAndAHalfWithoutInitialNorVacationsIsTwentyTwoAndAHalf()
    {
        var figures = Compute(Employee(new DateOnly(2025, 6, 13)));

        Assert.Equal(22.5m, figures.AccruedDays);
        Assert.Equal(22.5m, figures.AvailableDays);
        Assert.Null(figures.InitialDays);
        Assert.Null(figures.AsOfDate);
    }

    [Fact]
    public void ACurrentContractStartingTodayAccruesNothing() =>
        Assert.Equal(0m, Compute(Employee(Today)).AccruedDays);

    [Fact]
    public void TheInitialBalanceAccruesFromItsDate()
    {
        var figures = Compute(Employee(new DateOnly(2020, 1, 15)), Initial(10m, new DateOnly(2026, 6, 13)));

        Assert.Equal(10m, figures.InitialDays);
        Assert.Equal(new DateOnly(2026, 6, 13), figures.AsOfDate);
        Assert.Equal(7.5m, figures.AccruedDays);
        Assert.Equal(17.5m, figures.AvailableDays);
    }

    [Fact]
    public void EnjoyedAndCompensatedAfterTheBaseAreSubtracted()
    {
        var figures = Compute(
            Employee(new DateOnly(2020, 1, 15)),
            Initial(10m, new DateOnly(2026, 6, 13)),
            Enjoyed(new DateOnly(2026, 9, 1), 5),
            Compensated(new DateOnly(2026, 10, 15), 2.5m));

        Assert.Equal(7.5m, figures.TakenDays);
        Assert.Equal(10.0m, figures.AvailableDays);
    }

    [Fact]
    public void VacationsOnOrBeforeTheBaseDateAreAlreadyInTheInitialBalance()
    {
        var figures = Compute(
            Employee(new DateOnly(2020, 1, 15)),
            Initial(10m, new DateOnly(2026, 6, 13)),
            Enjoyed(new DateOnly(2026, 6, 13), 5));

        Assert.Equal(0m, figures.TakenDays);
    }

    [Fact]
    public void AFutureRegisteredVacationIsSubtracted()
    {
        var figures = Compute(Employee(new DateOnly(2025, 6, 13)), null, Enjoyed(new DateOnly(2026, 12, 21), 5));

        Assert.Equal(17.5m, figures.AvailableDays);
    }

    [Fact]
    public void AnEndedContractStopsAccruingTheDayAfterItsEnd() =>
        Assert.Equal(15m, Compute(Employee(new DateOnly(2025, 1, 1), new DateOnly(2025, 12, 31))).AccruedDays);

    // El extremo final es exclusivo: terminar el 30 o el 31 deja el mes comercial completo.
    [Theory]
    [InlineData(30)]
    [InlineData(31)]
    public void AContractWorkingAWholeMonthAccruesThirtyDays(int lastDay) =>
        Assert.Equal(
            1.25m,
            Compute(Employee(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, lastDay))).AccruedDays);

    [Fact]
    public void OnlyEmployeeContractsAccrue() =>
        Assert.Equal(0m, Compute(new VacationAccrualSpan("Contractor", new DateOnly(2025, 6, 13), null)).AccruedDays);

    [Fact]
    public void TwoSuccessiveContractsOfTheCompanyAddUp()
    {
        var figures = VacationBalanceCalculator.Compute(
            [Employee(new DateOnly(2024, 1, 1), new DateOnly(2024, 6, 30)), Employee(new DateOnly(2025, 1, 1))],
            null,
            [],
            new DateOnly(2025, 7, 1));

        Assert.Equal(15m, figures.AccruedDays);
    }

    [Fact]
    public void EnjoyedThisYearCountsEnjoyedOnesStartedThisYearUpToToday()
    {
        var figures = Compute(
            Employee(new DateOnly(2020, 1, 15)),
            null,
            Enjoyed(new DateOnly(2025, 12, 20), 3),
            Enjoyed(new DateOnly(2026, 3, 2), 5),
            Enjoyed(new DateOnly(2026, 12, 21), 4),
            Compensated(new DateOnly(2026, 5, 4), 2m));

        Assert.Equal(5m, figures.EnjoyedThisYearDays);
    }

    [Theory]
    [InlineData("2025-06-13", "2026-12-13", 540)]
    [InlineData("2025-01-31", "2025-03-01", 31)]
    [InlineData("2026-02-28", "2026-03-31", 33)]
    [InlineData("2026-01-01", "2026-01-01", 0)]
    public void Days360UsesThirtyDayMonths(string from, string to, int expected) =>
        Assert.Equal(
            expected,
            VacationBalanceCalculator.Days360(
                DateOnly.Parse(from, System.Globalization.CultureInfo.InvariantCulture),
                DateOnly.Parse(to, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public void TheAvailableCanBeNegative()
    {
        var figures = Compute(
            Employee(new DateOnly(2020, 1, 15)),
            Initial(0m, new DateOnly(2026, 12, 1)),
            Enjoyed(new DateOnly(2026, 12, 7), 10));

        Assert.Equal(0.5m, figures.AccruedDays);
        Assert.Equal(-9.5m, figures.AvailableDays);
    }

    [Fact]
    public void ADayOfWorkRoundsToTwoDecimals() =>
        Assert.Equal(0.04m, Compute(Employee(new DateOnly(2026, 12, 12))).AccruedDays);
}
