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
        var quotation = fixtures.PricedQuotation(
            new ProjectClientViewSettings(ShowPhasePrices: false, ShowHours: false),
            edit: fixtures.GlobalEdit());

        Assert.Equal(ProjectPricingMode.Global, quotation.ProjectPricing!.Mode);
        Assert.False(quotation.ProjectPricing.ClientView.ShowPhasePrices);
        Assert.False(quotation.PdfHidesItems);
    }

    [Fact]
    public void AQuotationWithoutAPlanShowsItemsEvenWithAPricingThatHides()
    {
        var quotation = fixtures.PricedQuotation(new ProjectClientViewSettings(ShowPhasePrices: false, ShowHours: false));
        // El dominio nunca deja el plan nulo con un precio guardado; es lo que EF haría al leer una fila así. Por eso este es el
        // único estado que se siembra por reflexión: sin él, la prueba no fallaría si la propiedad olvidara `HasProjectPlan`.
        typeof(Quotation).GetProperty(nameof(Quotation.ProjectPlan))!.SetValue(quotation, null);

        Assert.False(quotation.HasProjectPlan);
        Assert.NotNull(quotation.ProjectPricing);
        Assert.False(quotation.PdfHidesItems);
    }

    [Fact]
    public void APlanWithoutAStoredPricingShowsItems()
    {
        var quotation = fixtures.UnpricedQuotation();

        Assert.True(quotation.HasProjectPlan);
        Assert.Null(quotation.ProjectPricing);
        Assert.False(quotation.PdfHidesItems);
    }
}
