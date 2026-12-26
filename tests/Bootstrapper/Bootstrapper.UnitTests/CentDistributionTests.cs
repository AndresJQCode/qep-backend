using BuildingBlocks.Domain.Pricing;

namespace Bootstrapper.UnitTests;

/// <summary>El reparto en centavos por mayor residuo (spec 2026-12-15 de precio, D-5), que desde la tarjeta 655 comparten Quotations y Projects:
/// en proporción a los pesos, con el residuo en la mayor fracción.</summary>
public sealed class CentDistributionTests
{
    [Fact]
    public void DistributesByTheSuggestionAndLeavesTheResidueInTheLast()
    {
        Assert.Equal([333.33m, 666.67m], CentDistribution.Distribute(1000m, [1m, 2m]));
        Assert.Equal([31_000_000m], CentDistribution.Distribute(31_000_000m, [1_920_000m]));
    }

    // El descuento del anticipo de la mesa 16 (tarjeta 655): 4.000.000 entre una base gravada que es un doceavo del total y la exenta.
    [Fact]
    public void FourMillionOverATwelfthGivesTheCentToTheLargestFraction() =>
        Assert.Equal([333_333.33m, 3_666_666.67m], CentDistribution.Distribute(4_000_000m, [480_000m, 5_280_000m]));

    [Fact]
    public void AZeroSuggestionSplitsInEqualParts()
    {
        Assert.Equal([33.33m, 33.33m, 33.34m], CentDistribution.Distribute(100m, [0m, 0m, 0m]));
    }

    // El residuo de redondear cada parte no puede dejar la última en negativo (100,01 entre 1, 1 y 0 daba 50,01 + 50,01 y -0,01).
    [Fact]
    public void NoPartIsNegativeWhenTheRoundingOvershoots()
    {
        var parts = CentDistribution.Distribute(100.01m, [1m, 1m, 0m]);

        Assert.Equal(100.01m, parts.Sum());
        Assert.All(parts, part => Assert.True(part >= 0m));
        Assert.Equal(0m, parts[2]);
    }

    // Tarifas y horas en su máximo (tarjeta 753): centavos por peso pasaba de lo que cabe en un decimal.
    [Fact]
    public void EnormousWeightsDoNotOverflow() =>
        Assert.Equal(
            [675_000_000_000m, 225_000_000_000m],
            CentDistribution.Distribute(900_000_000_000m, [30_000_000_000_000_000m, 10_000_000_000_000_000m]));

    [Fact]
    public void AnEmptyListDistributesNothing()
    {
        Assert.Empty(CentDistribution.Distribute(100m, []));
    }

    [Fact]
    public void ThePartsAlwaysAddUpToThePrice()
    {
        var random = new Random(493);
        for (var round = 0; round < 200; round++)
        {
            // Con sugeridos en 0 y repetidos, y precios con centavos: donde el redondeo de cada parte se pasa del precio.
            var suggested = Enumerable.Range(0, random.Next(1, 9))
                .Select(_ => random.Next(3) == 0 ? 0m : random.Next(1, 4) * 1m)
                .ToList();
            var price = random.Next(1, 900_000_000) / 100m;

            var parts = CentDistribution.Distribute(price, suggested);

            Assert.Equal(suggested.Count, parts.Count);
            Assert.Equal(price, parts.Sum());
            Assert.All(parts, part => Assert.True(part >= 0m));
        }
    }
}
