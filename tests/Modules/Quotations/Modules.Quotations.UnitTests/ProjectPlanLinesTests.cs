using BuildingBlocks.Domain.Catalog;
using BuildingBlocks.Domain.Pricing;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>Las líneas del documento que salen del plan (spec 2026-12-15 de precio, §2 y D-4): una por variante, con la base
/// que escribió el líder y el precio con IVA que la deja exacta.</summary>
public sealed class ProjectPlanLinesTests
{
    private readonly ProjectPricingFixtures _fixtures = new();
    private readonly IReadOnlySet<Guid> _noOptional = new HashSet<Guid>();

    [Fact]
    public void TheCanvasPlanAddsUp()
    {
        var plan = _fixtures.Plan();
        var pricing = _fixtures.Pricing();

        var lines = ProjectPlanLines.Build(plan, pricing, _noOptional);

        Assert.Equal(2, lines.Count);
        var implantation = lines.Single(line => line.VariantId == _fixtures.ImplantationVariant);
        var development = lines.Single(line => line.VariantId == _fixtures.DevelopmentVariant);
        Assert.Equal(7_000_000m, implantation.Base);
        Assert.Equal(19, implantation.TaxPercentage);
        Assert.Equal(61_000_000m, development.Base);
        Assert.Equal(0, development.TaxPercentage);
        Assert.Equal(8_330_000m, ProjectPlanLines.PriceWithVat(implantation.Base, implantation.TaxPercentage));
        Assert.Equal(1_330_000m, ProjectPlanLines.TaxOf(implantation.Base, implantation.TaxPercentage));
        Assert.Equal(68_000_000m, lines.Sum(line => line.Base));
    }

    [Fact]
    public void AnAcceptedOptionalPhaseAddsToTheLines()
    {
        var lines = ProjectPlanLines.Build(_fixtures.Plan(), _fixtures.Pricing(), new HashSet<Guid> { _fixtures.Mobile });

        Assert.Equal(77_500_000m, lines.Sum(line => line.Base));
    }

    public static TheoryData<string, int, string> EveryCurrencyRateAndValue()
    {
        var data = new TheoryData<string, int, string>();
        foreach (var currency in new[] { "COP", "USD", "EUR" })
        {
            foreach (var rate in new[] { 0, 5, 19, 21 })
            {
                foreach (var value in new[] { "0.01", "1", "333333.33", "68000000" })
                {
                    data.Add(currency, rate, value);
                }
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EveryCurrencyRateAndValue))]
    public void TheLineBaseIsExactlyTheWrittenValue(string currency, int taxPercentage, string value)
    {
        var written = decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
        // Sólo el IVA del país de la moneda se discrimina; en otra moneda la tasa efectiva es 0 (spec 2026-12-07).
        var effective = currency == "COP" ? taxPercentage : 0;
        var rounding = new PriceRounding(2, PriceRoundingMode.Nearest);

        var item = QuotationItem.Create(
            QuotationItemId.New(), QuotationId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), 1m,
            ProjectPlanLines.PriceWithVat(written, effective), 0m, taxPercentage, true, 1, currency, null, rounding,
            ProductKind.Service, SalesUnit.Service, DateTimeOffset.UnixEpoch);

        Assert.Equal(written, item.Subtotal);
    }

    [Fact]
    public void TwoServiceTypesOfTheSameVariantShareALine()
    {
        var twin = Guid.CreateVersion7();
        var pricing = _fixtures.Pricing() with
        {
            ServiceTypes = [.. _fixtures.ServiceTypes, _fixtures.Development with { Id = twin, Name = "Desarrollo (copia)" }]
        };
        var scope = ProjectPlanScope.Create(
            [
                new ProjectPlanPhase(
                    Guid.CreateVersion7(), "Fase", false,
                    [
                        new ProjectPlanItem(Guid.CreateVersion7(), "A", null, [], _fixtures.DevelopmentType, 100m),
                        new ProjectPlanItem(Guid.CreateVersion7(), "B", null, [], twin, 250m)
                    ],
                    350m)
            ],
            [],
            string.Empty,
            string.Empty);

        var lines = ProjectPlanLines.Build(_fixtures.Plan(scope), pricing, _noOptional);

        var line = Assert.Single(lines);
        Assert.Equal(_fixtures.DevelopmentVariant, line.VariantId);
        Assert.Equal(350m, line.Base);
    }

    [Fact]
    public void SupportWithPriceAddsToItsLine()
    {
        var pricing = _fixtures.Pricing(support: new ProjectSupport(30, 2_000_000m, _fixtures.ImplantationType));

        var lines = ProjectPlanLines.Build(_fixtures.Plan(), pricing, _noOptional);

        Assert.Equal(2, lines.Count);
        Assert.Equal(9_000_000m, lines.Single(line => line.VariantId == _fixtures.ImplantationVariant).Base);
        Assert.Equal(70_000_000m, lines.Sum(line => line.Base));
    }

    [Fact]
    public void SupportOfANewVariantGoesLast()
    {
        var other = Guid.CreateVersion7();
        var pricing = _fixtures.Pricing(support: new ProjectSupport(30, 500m, other)) with
        {
            ServiceTypes = [.. _fixtures.ServiceTypes, _fixtures.Development with { Id = other, VariantId = Guid.CreateVersion7() }]
        };

        var lines = ProjectPlanLines.Build(_fixtures.Plan(), pricing, _noOptional);

        Assert.Equal(3, lines.Count);
        Assert.Equal(500m, lines[^1].Base);
    }

    [Fact]
    public void AnItemWithoutTypeTakesTheDefault()
    {
        var scope = ProjectPlanScope.Create(
            [],
            [new ProjectPlanItem(Guid.CreateVersion7(), "Suelto", null, [], null, 1_000m)],
            string.Empty,
            string.Empty);
        var pricing = _fixtures.Pricing() with { Mode = ProjectPricingMode.Global, GlobalPrice = 1_000m };

        var lines = ProjectPlanLines.Build(_fixtures.Plan(scope), pricing, _noOptional);

        var line = Assert.Single(lines);
        Assert.Equal(_fixtures.DevelopmentVariant, line.VariantId);
        Assert.Equal(1_000m, line.Base);
    }

    [Fact]
    public void OptionalPhasesAreLeftOutUnlessAccepted()
    {
        var lines = ProjectPlanLines.Build(_fixtures.Plan(), _fixtures.Pricing(), _noOptional);

        Assert.Equal(68_000_000m, lines.Sum(line => line.Base));
    }
}
