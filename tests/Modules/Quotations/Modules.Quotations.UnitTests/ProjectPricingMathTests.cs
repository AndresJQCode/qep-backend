using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>El reparto del precio del líder entre sus ítems (spec 2026-12-15 de precio, D-5): en proporción al sugerido, con
/// el residuo en el último.</summary>
public sealed class ProjectPricingMathTests
{
    [Fact]
    public void DistributesByTheSuggestionAndLeavesTheResidueInTheLast()
    {
        Assert.Equal([333.33m, 666.67m], ProjectPricingMath.Distribute(1000m, [1m, 2m]));
        Assert.Equal([31_000_000m], ProjectPricingMath.Distribute(31_000_000m, [1_920_000m]));
    }

    [Fact]
    public void AZeroSuggestionSplitsInEqualParts()
    {
        Assert.Equal([33.33m, 33.33m, 33.34m], ProjectPricingMath.Distribute(100m, [0m, 0m, 0m]));
    }

    // El residuo de redondear cada parte no puede dejar la última en negativo (100,01 entre 1, 1 y 0 daba 50,01 + 50,01 y -0,01).
    [Fact]
    public void NoPartIsNegativeWhenTheRoundingOvershoots()
    {
        var parts = ProjectPricingMath.Distribute(100.01m, [1m, 1m, 0m]);

        Assert.Equal(100.01m, parts.Sum());
        Assert.All(parts, part => Assert.True(part >= 0m));
        Assert.Equal(0m, parts[2]);
    }

    [Fact]
    public void AnEmptyListDistributesNothing()
    {
        Assert.Empty(ProjectPricingMath.Distribute(100m, []));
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

            var parts = ProjectPricingMath.Distribute(price, suggested);

            Assert.Equal(suggested.Count, parts.Count);
            Assert.Equal(price, parts.Sum());
            Assert.All(parts, part => Assert.True(part >= 0m));
        }
    }
}
