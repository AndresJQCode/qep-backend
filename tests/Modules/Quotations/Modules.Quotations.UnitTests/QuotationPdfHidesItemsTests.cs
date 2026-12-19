using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// Tarjeta 555: si el PDF de una cotización oculta sus líneas lo decide una sola propiedad del agregado, que combina el plan
/// con el precio guardado. Con plan y precio por fase con el precio de las fases oculto, el PDF no imprime las líneas; en
/// cualquier otro caso sí.
/// </summary>
public sealed class QuotationPdfHidesItemsTests
{
    private readonly ProjectPricingFixtures fixtures = new();

    private static void Seed(Quotation quotation, string property, object? value) =>
        typeof(Quotation).GetProperty(property)!.SetValue(quotation, value);

    [Fact]
    public void APlanPricedPerPhaseHidingPhasePricesHidesItems()
    {
        var quotation = fixtures.PricedQuotation(new ProjectClientViewSettings(ShowPhasePrices: false, ShowHours: false));

        Assert.True(quotation.PdfHidesItems);
    }

    [Fact]
    public void APlanShowingPhasePricesShowsItems()
    {
        var quotation = fixtures.PricedQuotation(new ProjectClientViewSettings(ShowPhasePrices: true, ShowHours: false));

        Assert.False(quotation.PdfHidesItems);
    }

    [Fact]
    public void AGlobalPlanShowsItemsEvenWithPhasePricesOff()
    {
        var quotation = fixtures.PricedQuotation();
        Seed(
            quotation,
            nameof(Quotation.ProjectPricing),
            ProjectPricing.Initial with
            {
                Mode = ProjectPricingMode.Global,
                ClientView = new ProjectClientViewSettings(ShowPhasePrices: false, ShowHours: false)
            });

        Assert.False(quotation.PdfHidesItems);
    }

    [Fact]
    public void AQuotationWithoutAPlanShowsItemsEvenWithAPricingThatHides()
    {
        var quotation = fixtures.PricedQuotation(new ProjectClientViewSettings(ShowPhasePrices: false, ShowHours: false));
        Seed(quotation, nameof(Quotation.ProjectPlan), null);

        Assert.False(quotation.HasProjectPlan);
        Assert.NotNull(quotation.ProjectPricing);
        Assert.False(quotation.PdfHidesItems);
    }

    [Fact]
    public void APlanWithoutAStoredPricingShowsItems()
    {
        var quotation = fixtures.PricedQuotation();
        Seed(quotation, nameof(Quotation.ProjectPricing), null);

        Assert.True(quotation.HasProjectPlan);
        Assert.False(quotation.PdfHidesItems);
    }
}
