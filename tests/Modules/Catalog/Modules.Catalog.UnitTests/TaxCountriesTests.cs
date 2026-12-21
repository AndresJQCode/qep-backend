using BuildingBlocks.Domain.Taxes;

namespace Modules.Catalog.UnitTests;

/// <summary>Spec §7.1: la tabla en código es la única definición de tipos y unidades por país.
/// Vive en Catalog.UnitTests porque BuildingBlocks no tiene proyecto de pruebas propio.</summary>
public sealed class TaxCountriesTests
{
    [Fact]
    public void ColombiaHasItsThreeTypes()
    {
        var co = TaxCountries.Colombia;

        Assert.Equal("CO", co.Country);
        Assert.Equal("UVT", co.TaxUnitName);
        Assert.Equal("COP", co.TaxCurrency);
        Assert.Equal(["IVA", "Retefuente", "ReteICA"], co.Types.Select(t => t.Type));

        var iva = co.Types[0];
        Assert.Equal(TaxBehavior.Adds, iva.Behavior);
        Assert.False(iva.AllowsFraction);
        Assert.False(iva.AllowsMinimumBase);

        foreach (var withheld in co.Types.Skip(1))
        {
            Assert.Equal(TaxBehavior.Withholds, withheld.Behavior);
            Assert.True(withheld.AllowsFraction);
            Assert.True(withheld.AllowsMinimumBase);
        }
    }

    [Fact]
    public void FindIsCaseInsensitiveOnCountry() =>
        Assert.Same(TaxCountries.Colombia, TaxCountries.Find(" co "));

    [Fact]
    public void SpainHasIvaAndRetencion()
    {
        var es = TaxCountries.Find("es");

        Assert.Same(TaxCountries.Spain, es);
        Assert.Equal("ES", es!.Country);
        Assert.Null(es.TaxUnitName);
        Assert.Equal("EUR", es.TaxCurrency);
        Assert.Equal(["IVA", "Retencion"], es.Types.Select(t => t.Type));
        Assert.Equal(
            new TaxTypeDefinition("IVA", TaxBehavior.Adds, false, false, TaxScope.National), es.Types[0]);
        Assert.Equal(
            new TaxTypeDefinition("Retencion", TaxBehavior.Withholds, true, false, TaxScope.National), es.Types[1]);
    }

    [Fact]
    public void ColombiaVatDefaultsAreTodays()
    {
        var defaults = TaxCountries.Colombia.VatDefaults!;

        Assert.Equal(
            [new TaxDefaultRate("IVA general", 19m), new("IVA reducido", 5m), new("Exento", 0m)], defaults.Rates);
        Assert.Equal(19m, defaults.GeneralPercentage);
    }

    [Fact]
    public void SpainVatDefaults()
    {
        var defaults = TaxCountries.Spain.VatDefaults!;

        Assert.Equal(
            [
                new TaxDefaultRate("IVA general", 21m), new("IVA reducido", 10m), new("IVA superreducido", 4m),
                new("Exento", 0m),
            ],
            defaults.Rates);
        Assert.Equal(21m, defaults.GeneralPercentage);
    }

    public static TheoryData<string> CountriesWithVatDefaults() =>
        new(TaxCountries.All.Where(c => c.VatDefaults is not null).Select(c => c.Country));

    [Theory]
    [MemberData(nameof(CountriesWithVatDefaults))]
    public void EveryCountryWithDefaultsIsConsistent(string country)
    {
        var defaults = TaxCountries.Find(country)!.VatDefaults!;

        Assert.Contains(defaults.Rates, rate => rate.Percentage == defaults.GeneralPercentage);
        Assert.Equal(TaxBehavior.Adds, TaxCountries.FindType(country, TaxCountries.IvaType)!.Behavior);
        Assert.All(defaults.Rates, rate => Assert.Equal(decimal.Truncate(rate.Percentage), rate.Percentage));
        Assert.Equal(defaults.Rates.Count, defaults.Rates.Select(rate => rate.Name).Distinct().Count());
        // El porcentaje ya es su propio campo: el nombre no lo repite.
        Assert.All(defaults.Rates, rate =>
        {
            Assert.DoesNotContain("%", rate.Name);
            if (rate.Percentage != 0m)
            {
                Assert.DoesNotContain(
                    rate.Percentage.ToString(System.Globalization.CultureInfo.InvariantCulture), rate.Name);
            }
        });
    }

    // Spec 2026-12-07 §2.1: el IVA se discrimina en la moneda del país de la empresa facturadora; sin país conocido vale
    // la de Colombia.
    [Theory]
    [InlineData("COP", "CO", true)]
    [InlineData("COP", null, true)]
    [InlineData("COP", "US", true)]
    [InlineData("COP", " co ", true)]
    [InlineData("EUR", "ES", true)]
    [InlineData("EUR", " es ", true)]
    [InlineData("EUR", "CO", false)]
    [InlineData("EUR", null, false)]
    [InlineData("EUR", "PT", false)]
    [InlineData("USD", "CO", false)]
    [InlineData("USD", "ES", false)]
    [InlineData("USD", null, false)]
    [InlineData("COP", "ES", false)]
    public void ItemizesTaxInTheCurrencyOfTheBillingCountry(string currency, string? country, bool expected) =>
        Assert.Equal(expected, TaxCountries.ItemizesTaxIn(currency, country));

    [Fact]
    public void RetencionTypeIsTheWireValue() => Assert.Equal("Retencion", TaxCountries.RetencionType);

    [Fact]
    public void CountriesComeInTableOrder() =>
        Assert.Equal([TaxCountries.Colombia, TaxCountries.Spain], TaxCountries.All);

    [Fact]
    public void UnknownCountryIsNull()
    {
        Assert.Null(TaxCountries.Find("PT"));
        Assert.Null(TaxCountries.Find(null));
    }

    [Fact]
    public void FindTypeIsExact()
    {
        Assert.Null(TaxCountries.FindType("CO", "reteica"));
        Assert.NotNull(TaxCountries.FindType("CO", "ReteICA"));
    }

    [Fact]
    public void TypeOfAnotherCountryIsNull()
    {
        Assert.Null(TaxCountries.FindType("ES", "Retefuente"));
        Assert.Null(TaxCountries.FindType("PT", "IVA"));
    }

    // Spec ReteICA por empresa §7.1: el alcance territorial decide las reglas, nunca el nombre del tipo.
    [Fact]
    public void ColombiaScopes()
    {
        Assert.Equal(TaxScope.National, TaxCountries.FindType("CO", "IVA")!.Scope);
        Assert.Equal(TaxScope.National, TaxCountries.FindType("CO", "Retefuente")!.Scope);
        Assert.Equal(TaxScope.Municipal, TaxCountries.FindType("CO", "ReteICA")!.Scope);
    }

    [Fact]
    public void MunicipalTypesOfColombiaIsReteIca() =>
        Assert.Equal(["ReteICA"], TaxCountries.MunicipalTypes(" co ").Select(t => t.Type));

    [Fact]
    public void MunicipalTypesOfUnknownCountryIsEmpty()
    {
        Assert.Empty(TaxCountries.MunicipalTypes("ES"));
        Assert.Empty(TaxCountries.MunicipalTypes(null));
    }

    [Fact]
    public void IsMunicipal()
    {
        Assert.True(TaxCountries.IsMunicipal("CO", "ReteICA"));
        Assert.False(TaxCountries.IsMunicipal("CO", "Retefuente"));
        Assert.False(TaxCountries.IsMunicipal("ES", "ReteICA"));
    }
}
