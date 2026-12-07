using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Warehousing;

public sealed class OperatingProfileFactsCalculatorTests
{
    private static readonly DateTimeOffset To = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset From = To.AddDays(-90);

    private static OperatingProfileFactsDto Calculate(OperatingProfileFactsSample sample) =>
        OperatingProfileFactsCalculator.Calculate(sample, From, To);

    private static OperatingProfileFactsSample Sample(
        int orders = 0, DateTimeOffset? first = null, int lines = 0, decimal units = 0, int urgent = 0, IReadOnlyList<int>? perVariant = null) =>
        new(orders, first, lines, units, urgent, perVariant ?? []);

    [Fact]
    public void AnEmptySampleGivesNullValuesWithSampleZero()
    {
        var facts = Calculate(Sample());

        Assert.Equal((90, From, To), (facts.WindowDays, facts.From, facts.To));
        Assert.Equal(new FactDto<decimal?>(null, "OutboundOrders", 0), facts.OrdersPerDay);
        Assert.Equal(new FactDto<decimal?>(null, "OutboundOrders", 0), facts.LinesPerOrder);
        Assert.Equal(new FactDto<decimal?>(null, "OutboundOrders", 0), facts.UnitsPerLine);
        Assert.Equal(new FactDto<decimal?>(null, "PickTasks", 0), facts.UrgentPercent);
        Assert.Null(facts.ProductsByClass.Value);
        Assert.Equal(("OutboundOrders", 0), (facts.ProductsByClass.Source, facts.ProductsByClass.SampleSize));
    }

    [Fact]
    public void OrdersPerDayDividesByTheDaysSinceTheFirstOrderCappedAtNinety()
    {
        Assert.Equal(1m, Calculate(Sample(orders: 10, first: To.AddDays(-10))).OrdersPerDay.Value);
        Assert.Equal(10, Calculate(Sample(orders: 10, first: To.AddDays(-10))).OrdersPerDay.SampleSize);

        // 9 días y un minuto cuentan como 10 días (techo).
        Assert.Equal(1m, Calculate(Sample(orders: 10, first: To.AddDays(-9).AddMinutes(-1))).OrdersPerDay.Value);

        // Más viejo que la ventana (no debería pasar): el tope es 90.
        Assert.Equal(1m, Calculate(Sample(orders: 90, first: To.AddDays(-200))).OrdersPerDay.Value);
        Assert.Equal(90, Calculate(Sample(orders: 90, first: To.AddDays(-90))).WindowDays);
    }

    [Fact]
    public void AnOrderReleasedAMinuteAgoCountsAsOneDay()
    {
        var facts = Calculate(Sample(orders: 3, first: To.AddMinutes(-1)));

        Assert.Equal(3m, facts.OrdersPerDay.Value);
        Assert.Equal(3m, Calculate(Sample(orders: 3, first: To)).OrdersPerDay.Value);
    }

    [Fact]
    public void LinesUnitsAndUrgentPercentAreRoundedAwayFromZero()
    {
        // 17 / 8 = 2.125 -> 2.13 (el redondeo bancario daría 2.12).
        var facts = Calculate(Sample(orders: 8, first: To.AddDays(-4), lines: 17, units: 17.25m, urgent: 1));
        Assert.Equal(2.13m, facts.LinesPerOrder.Value);
        Assert.Equal(8, facts.LinesPerOrder.SampleSize);

        // 17.25 / 17 = 1.0147 -> 1.01, con muestra de líneas.
        Assert.Equal(1.01m, facts.UnitsPerLine.Value);
        Assert.Equal(17, facts.UnitsPerLine.SampleSize);

        // 100 * 1 / 16 = 6.25 -> 6.3 (un decimal).
        var urgent = Calculate(Sample(orders: 16, first: To.AddDays(-4), lines: 16, units: 16, urgent: 1)).UrgentPercent;
        Assert.Equal(6.3m, urgent.Value);
        Assert.Equal(16, urgent.SampleSize);

        // 17 pedidos en 8 días = 2.125 -> 2.13
        Assert.Equal(2.13m, Calculate(Sample(orders: 17, first: To.AddDays(-8))).OrdersPerDay.Value);
    }

    [Fact]
    public void AbcPutsTheFirstVariantInAAndSplitsAtEightyAndNinetyFive()
    {
        Assert.Equal(new ProductClassCountsDto(1, 0, 0), Calculate(Sample(orders: 1, first: To, perVariant: [5])).ProductsByClass.Value);

        // 60, 20, 10, 5, 5 de 100: acumulado previo 0, 60, 80, 90, 95 -> A, A, B, B, C.
        var facts = Calculate(Sample(orders: 10, first: To, lines: 100, perVariant: [60, 20, 10, 5, 5]));

        Assert.Equal(new ProductClassCountsDto(2, 2, 1), facts.ProductsByClass.Value);
        Assert.Equal(5, facts.ProductsByClass.SampleSize);
        Assert.Equal("OutboundOrders", facts.ProductsByClass.Source);
    }

    [Fact]
    public void AbcDoesNotDependOnTheOrderOfTheInput()
    {
        int[] lines = [5, 60, 5, 10, 20];
        var expected = Calculate(Sample(orders: 10, first: To, perVariant: [60, 20, 10, 5, 5])).ProductsByClass.Value;

        Assert.Equal(expected, Calculate(Sample(orders: 10, first: To, perVariant: lines)).ProductsByClass.Value);
        Assert.Equal(expected, Calculate(Sample(orders: 10, first: To, perVariant: [.. lines.Reverse()])).ProductsByClass.Value);
        Assert.Equal(expected, Calculate(Sample(orders: 10, first: To, perVariant: [.. lines.Order()])).ProductsByClass.Value);
    }
}
