using System.Text.Json;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// Tarjeta 554: una cotización con plan que muestra el precio por fase y oculta ese precio al cliente no debe imprimir la tabla
/// de líneas, que deja deducirlo. La regla vive una sola vez en el dominio.
/// </summary>
public sealed class ProjectPricingHidesPhasePricesTests
{
    private static readonly JsonSerializerOptions WebOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public void PerPhaseWithPhasePricesHiddenHidesThem()
    {
        var pricing = ProjectPricing.Initial with
        {
            Mode = ProjectPricingMode.PerPhase,
            ClientView = new ProjectClientViewSettings(ShowPhasePrices: false, ShowHours: false)
        };

        Assert.True(pricing.HidesPhasePrices);
    }

    [Fact]
    public void PerPhaseShowingPhasePricesHidesNothing()
    {
        var pricing = ProjectPricing.Initial with
        {
            Mode = ProjectPricingMode.PerPhase,
            ClientView = new ProjectClientViewSettings(ShowPhasePrices: true, ShowHours: false)
        };

        Assert.False(pricing.HidesPhasePrices);
    }

    [Fact]
    public void AGlobalPriceHidesNothingEvenWithPhasePricesOff()
    {
        var pricing = ProjectPricing.Initial with
        {
            Mode = ProjectPricingMode.Global,
            ClientView = new ProjectClientViewSettings(ShowPhasePrices: false, ShowHours: false)
        };

        Assert.False(pricing.HidesPhasePrices);
    }

    [Fact]
    public void HidesPhasePricesIsNotStored()
    {
        var pricing = ProjectPricing.Initial with
        {
            ClientView = new ProjectClientViewSettings(ShowPhasePrices: false, ShowHours: false)
        };

        var json = JsonSerializer.Serialize(pricing, WebOptions);

        Assert.DoesNotContain("hidesPhasePrices", json, StringComparison.OrdinalIgnoreCase);
    }
}
