using System.Globalization;
using BuildingBlocks.Domain.Pricing;
using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.UnitTests.Restaurant;

/// <summary>Spec 913, «Partes iguales»: suman exacto el total, también cuando no divide exacto.</summary>
public sealed class EvenSplitTests
{
    private static readonly PriceRounding Pesos = new(0, PriceRoundingMode.Nearest);

    private static decimal D(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("90000", 3, 0, "30000;30000;30000")]
    [InlineData("43000", 3, 0, "14334;14333;14333")]
    [InlineData("10.00", 3, 2, "3.34;3.33;3.33")]
    [InlineData("16666.50", 2, 0, "8333.25;8333.25")]
    public void ThePartsAddUpExactly(string total, int parts, int decimals, string expected)
    {
        var result = EvenSplit.Of(D(total), parts, new PriceRounding(decimals, PriceRoundingMode.Nearest));

        Assert.Equal(expected.Split(';').Select(D), result);
        Assert.Equal(D(total), result.Sum());
    }

    [Fact]
    public void EveryPartsCountAddsUp()
    {
        for (var parts = 2; parts <= 99; parts++)
        {
            var result = EvenSplit.Of(100_001m, parts, Pesos);

            Assert.Equal(parts, result.Count);
            Assert.Equal(100_001m, result.Sum());
            Assert.True(result.Max() - result.Min() <= 1m, $"{parts} partes: {result.Min()} a {result.Max()}");
        }
    }
}
