using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Las tarifas de un rol, una por moneda (spec 2026-12-22, tarjeta 713): al menos una, sin moneda repetida, cada una de 0 al tope.
/// Domain sólo valida la forma del código; que esté en el catálogo lo valida Application.</summary>
public sealed class RoleRatesTests
{
    [Fact]
    public void TheRatesKeepTheOrderTheyWereGiven()
    {
        var rates = RoleRates.Of(("USD", 35m), ("COP", 120_000m));

        Assert.Equal(["USD", "COP"], rates.Entries.Select(entry => entry.Currency));
        Assert.Equal([35m, 120_000m], rates.Entries.Select(entry => entry.HourlyRate));
    }

    [Fact]
    public void ARateIsFoundByItsCurrencyAndAnotherCurrencyHasNone()
    {
        var rates = RoleRates.Of(("COP", 120_000m), ("USD", 35m));

        Assert.Equal(120_000m, rates.RateIn("COP"));
        Assert.Equal(35m, rates.RateIn("USD"));
        Assert.Null(rates.RateIn("EUR"));
    }

    [Fact]
    public void WithReplacesTheRateOfThatCurrencyInPlaceAndAddsANewCurrencyAtTheEnd()
    {
        var rates = RoleRates.Of(("COP", 120_000m), ("USD", 35m));

        var replaced = rates.With("USD", 40m);
        var added = rates.With("EUR", 30m);

        Assert.Equal(["COP", "USD"], replaced.Entries.Select(entry => entry.Currency));
        Assert.Equal([120_000m, 40m], replaced.Entries.Select(entry => entry.HourlyRate));
        Assert.Equal(["COP", "USD", "EUR"], added.Entries.Select(entry => entry.Currency));
        Assert.Equal([120_000m, 35m, 30m], added.Entries.Select(entry => entry.HourlyRate));
        // El original no cambia.
        Assert.Equal([120_000m, 35m], rates.Entries.Select(entry => entry.HourlyRate));
    }

    [Fact]
    public void ARateOfZeroAndOneAtTheCapAreValid()
    {
        var rates = RoleRates.Of(("COP", 0m), ("USD", ProjectRole.MaxHourlyRate));

        Assert.Equal(0m, rates.RateIn("COP"));
        Assert.Equal(999_999_999_999.99m, rates.RateIn("USD"));
    }

    [Fact]
    public void NoRatesIsRejected() =>
        Assert.Throws<ArgumentException>(() => RoleRates.Of());

    [Fact]
    public void ARepeatedCurrencyIsRejected() =>
        Assert.Throws<ArgumentException>(() => RoleRates.Of(("COP", 1m), ("COP", 2m)));

    [Theory]
    [InlineData("usd")]
    [InlineData("US")]
    [InlineData("USDX")]
    [InlineData("U5D")]
    [InlineData("")]
    public void ACurrencyThatIsNotThreeCapitalLettersIsRejected(string code) =>
        Assert.Throws<ArgumentException>(() => RoleRates.Of((code, 1m)));

    [Fact]
    public void ANegativeRateIsRejected() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => RoleRates.Of(("COP", -0.01m)));

    [Fact]
    public void ARateOverTheCapIsRejected() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => RoleRates.Of(("COP", 1_000_000_000_000m)));
}
