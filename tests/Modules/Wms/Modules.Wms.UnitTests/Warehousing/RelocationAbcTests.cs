using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-07 (reubicación de placas) §6.4: ventana, días efectivos, clase ABC y alcance.</summary>
public sealed class RelocationAbcTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);

    private static Guid Id(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    private static RelocationPickFact Pick(int variant, int lines, int location = 1, DateTimeOffset? firstAt = null) =>
        new(Id(variant), Id(location), lines, firstAt ?? Now.AddDays(-1));

    private static string[] Classes(
        IReadOnlyDictionary<Guid, string> classes, params int[] variants) => [.. variants.Select(variant => classes[Id(variant)])];

    [Fact]
    public void TheFirstVariantIsAAndTheSplitIsEightyNinetyFive()
    {
        // Acumulado de las anteriores: 0, 70, 85 y 95 %. La variante 1 suma dos ubicaciones.
        var picks = new[] { Pick(1, 40, location: 1), Pick(1, 30, location: 2), Pick(2, 15), Pick(3, 10), Pick(4, 5) };

        var classes = RelocationAbc.Classify([], picks, null);
        var onTheEdge = RelocationAbc.Classify([], [Pick(1, 80), Pick(2, 15), Pick(3, 5)], null);

        Assert.Equal(["A", "A", "B", "C"], Classes(classes, 1, 2, 3, 4));
        Assert.Equal(["A", "B", "C"], Classes(onTheEdge, 1, 2, 3));
        Assert.Equal(["A"], Classes(RelocationAbc.Classify([], [Pick(9, 1)], null), 9));
    }

    [Fact]
    public void ProfileClassCountsCutTheRankingWhenPresent()
    {
        var picks = new[] { Pick(1, 50), Pick(2, 40), Pick(3, 30), Pick(4, 20) };

        var classes = RelocationAbc.Classify([Id(5)], picks, new ProductClassCounts(1, 2, 7));
        var wide = RelocationAbc.Classify([Id(5)], picks, new ProductClassCounts(10, 0, 0));

        Assert.Equal(["A", "B", "B", "C", "C"], Classes(classes, 1, 2, 3, 4, 5));
        // Sin líneas es siempre C, aunque la corrección dé para más.
        Assert.Equal(["A", "A", "A", "A", "C"], Classes(wide, 1, 2, 3, 4, 5));
    }

    [Fact]
    public void VariantsWithoutPickLinesAreC()
    {
        var classes = RelocationAbc.Classify([Id(1), Id(2)], [], null);

        Assert.Equal(["C", "C"], Classes(classes, 1, 2));
        Assert.Equal(2, classes.Count);
    }

    [Fact]
    public void TiesAreBrokenByVariantIdNotByInputOrder()
    {
        var picks = new[] { Pick(3, 10), Pick(1, 10), Pick(2, 10) };

        var forward = RelocationAbc.Classify([], picks, new ProductClassCounts(1, 1, 1));
        var backward = RelocationAbc.Classify([], [.. picks.Reverse()], new ProductClassCounts(1, 1, 1));

        Assert.Equal(["A", "B", "C"], Classes(forward, 1, 2, 3));
        Assert.Equal(["A", "B", "C"], Classes(backward, 1, 2, 3));
    }

    [Fact]
    public void WindowDaysCountFromTheFirstPickCappedAtNinety()
    {
        Assert.Equal((Now.AddDays(-90), Now), RelocationAbc.Window(Now));
        Assert.Equal(0, RelocationAbc.EffectiveDays([], Now));
        Assert.Equal(1, RelocationAbc.EffectiveDays([Pick(1, 1, firstAt: Now.AddMinutes(-1))], Now));
        Assert.Equal(1, RelocationAbc.EffectiveDays([Pick(1, 1, firstAt: Now)], Now));
        Assert.Equal(
            11,
            RelocationAbc.EffectiveDays(
                [Pick(1, 1, firstAt: Now.AddDays(-2)), Pick(2, 1, firstAt: Now.AddDays(-10).AddHours(-1))], Now));
        Assert.Equal(90, RelocationAbc.EffectiveDays([Pick(1, 1, firstAt: Now.AddDays(-120))], Now));
    }

    [Theory]
    [InlineData(nameof(RelocationScope.ClassA), true, false, false)]
    [InlineData(nameof(RelocationScope.ClassAB), true, true, false)]
    [InlineData(nameof(RelocationScope.All), true, true, true)]
    public void TheScopeSaysWhichClassesMove(string scope, bool a, bool b, bool c)
    {
        var value = Enum.Parse<RelocationScope>(scope);

        Assert.Equal(
            [a, b, c],
            [RelocationAbc.InScope("A", value), RelocationAbc.InScope("B", value), RelocationAbc.InScope("C", value)]);
    }
}
