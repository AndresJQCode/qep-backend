using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>El costo por hora de un rol y cuál rige en una fecha (spec 2026-12-23, tarjeta 672). Los montos y fechas son literales.</summary>
public sealed class ProjectRoleCostTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Role = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly DateTimeOffset Created = new(2026, 1, 5, 10, 0, 0, TimeSpan.Zero);

    private static ProjectRoleCost Cost(string currency, DateOnly from, decimal hourlyCost) =>
        ProjectRoleCost.Create(Tenant, Role, currency, from, hourlyCost, Created);

    [Fact]
    public void ACostFromMarchDoesNotMoveJanuary()
    {
        var costs = new ProjectRoleCosts(
        [
            Cost("COP", new DateOnly(2026, 3, 1), 70_000m),
            Cost("COP", new DateOnly(2026, 1, 1), 60_000m),
        ]);

        Assert.Equal(60_000m, costs.InForce(Role, "COP", new DateOnly(2026, 2, 28))!.HourlyCost);
        Assert.Equal(70_000m, costs.InForce(Role, "COP", new DateOnly(2026, 3, 1))!.HourlyCost);
    }

    [Fact]
    public void BeforeTheFirstDateThereIsNoCostAndZeroIsACost()
    {
        var costs = new ProjectRoleCosts([Cost("COP", new DateOnly(2026, 1, 1), 0m)]);

        Assert.Null(costs.InForce(Role, "COP", new DateOnly(2025, 12, 31)));
        Assert.Equal(0m, costs.InForce(Role, "COP", new DateOnly(2026, 1, 1))!.HourlyCost);
        Assert.Null(costs.InForce(Guid.CreateVersion7(), "COP", new DateOnly(2026, 1, 1)));
    }

    [Fact]
    public void ACostInAnotherCurrencyIsNotUsed()
    {
        var costs = new ProjectRoleCosts([Cost("COP", new DateOnly(2026, 1, 1), 60_000m)]);

        Assert.Null(costs.InForce(Role, "USD", new DateOnly(2026, 6, 1)));
    }

    [Fact]
    public void ReplacingWithTheSameValueChangesNothing()
    {
        var cost = Cost("COP", new DateOnly(2026, 1, 1), 60_000m);
        var later = Created.AddDays(2);

        Assert.False(cost.Replace(60_000m, later));
        Assert.Equal((60_000m, Created), (cost.HourlyCost, cost.UpdatedAt));

        Assert.True(cost.Replace(65_000m, later));
        Assert.Equal((65_000m, later, Created), (cost.HourlyCost, cost.UpdatedAt, cost.CreatedAt));
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("1000000000000")]
    public void AnInvalidCostFailsWithoutNamingTheFigure(string figure)
    {
        var value = decimal.Parse(figure, System.Globalization.CultureInfo.InvariantCulture);

        var created = Assert.Throws<ArgumentOutOfRangeException>(() => Cost("COP", new DateOnly(2026, 1, 1), value));
        var replaced = Assert.Throws<ArgumentOutOfRangeException>(
            () => Cost("COP", new DateOnly(2026, 1, 1), 1m).Replace(value, Created));

        Assert.All(new[] { created, replaced }, error =>
        {
            Assert.Null(error.ActualValue);
            Assert.DoesNotContain(figure, error.Message, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData("cop")]
    [InlineData("CO")]
    [InlineData("COPS")]
    public void ACurrencyThatIsNotThreeUppercaseLettersFails(string currency) =>
        Assert.Throws<ArgumentException>(() => Cost(currency, new DateOnly(2026, 1, 1), 1m));
}
