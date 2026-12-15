using Modules.Payroll.Domain;

namespace Modules.Payroll.UnitTests;

public sealed class VacationBalanceTests
{
    private static readonly DateTimeOffset Created = new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly AsOf = new(2026, 6, 13);

    private static VacationBalance Create(decimal initialDays = 10m) => VacationBalance.Create(
        VacationBalanceId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), initialDays, AsOf, Created);

    [Fact]
    public void ANewBalanceStartsAtVersionOne() => Assert.Equal(1L, Create().Version);

    [Fact]
    public void UpdateRaisesTheVersionAndChangesBothFields()
    {
        var balance = Create();
        var later = Created.AddDays(1);

        balance.Update(12.25m, new DateOnly(2026, 7, 1), later);

        Assert.Equal(2L, balance.Version);
        Assert.Equal(12.25m, balance.InitialDays);
        Assert.Equal(new DateOnly(2026, 7, 1), balance.AsOfDate);
        Assert.Equal(later, balance.UpdatedAt);
        Assert.Equal(Created, balance.CreatedAt);
    }

    [Theory]
    [InlineData("-0.01")]
    [InlineData("360.01")]
    [InlineData("1.234")]
    public void InitialDaysOutOfRangeOrWithMoreThanTwoDecimalsAreRejected(string days)
    {
        var value = decimal.Parse(days, System.Globalization.CultureInfo.InvariantCulture);

        Assert.Throws<ArgumentException>(() => Create(value));
        var balance = Create();
        Assert.Throws<ArgumentException>(() => balance.Update(value, AsOf, Created));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(360)]
    public void TheLimitsAreAccepted(int days) => Assert.Equal(days, Create(days).InitialDays);
}
