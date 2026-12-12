using BuildingBlocks.Domain;
using BuildingBlocks.Domain.Identification;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// La regla del consumidor final por país de la empresa facturadora (spec 2026-12-12). Los valores
/// esperados son literales independientes: nunca las constantes de <see cref="FinalConsumers"/>.
/// </summary>
public sealed class FinalConsumersTests
{
    [Fact]
    public void ColombiaKeepsTheGenericNit()
    {
        var identity = FinalConsumers.For("CO");

        Assert.Equal("Consumidor final", identity.Name);
        Assert.Equal("222222222222", identity.IdentificationNumber);
        Assert.False(identity.SimplifiedInvoice);
        Assert.Null(identity.Limit);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" co ")]
    public void ABlankOrNullCountryUsesTheColombianRule(string? country)
    {
        var identity = FinalConsumers.For(country);

        Assert.Equal("Consumidor final", identity.Name);
        Assert.Equal("222222222222", identity.IdentificationNumber);
        Assert.False(identity.SimplifiedInvoice);
        Assert.Null(identity.Limit);
    }

    [Fact]
    public void SpainHasNoDocumentAndASimplifiedInvoiceUpTo400Euros()
    {
        var identity = FinalConsumers.For("es");

        Assert.Equal("Consumidor final", identity.Name);
        Assert.Null(identity.IdentificationNumber);
        Assert.True(identity.SimplifiedInvoice);
        Assert.Equal(400m, identity.Limit);
        Assert.Equal("EUR", identity.LimitCurrency);
    }

    [Theory]
    [InlineData("CR")]
    [InlineData("US")]
    public void AnotherCountryHasNoDocumentAndNoLimit(string country)
    {
        var identity = FinalConsumers.For(country);

        Assert.Equal("Consumidor final", identity.Name);
        Assert.Null(identity.IdentificationNumber);
        Assert.False(identity.SimplifiedInvoice);
        Assert.Null(identity.Limit);
    }

    [Fact]
    public void OverTheSpanishLimitThrowsWithLimitAndCurrency()
    {
        var ex = Assert.Throws<FinalConsumerOverLimitException>(
            () => FinalConsumers.For("ES").EnsureWithinLimit(400.01m, "EUR", "x.code"));

        Assert.Equal("x.code", ex.Code);
        Assert.Equal(400m, ex.ProblemExtensions["limit"]);
        Assert.Equal("EUR", ex.ProblemExtensions["currency"]);
    }

    [Fact]
    public void TheSpanishLimitIsInclusive() =>
        FinalConsumers.For("ES").EnsureWithinLimit(400m, "EUR", "x.code");

    [Fact]
    public void TheSpanishLimitOnlyAppliesInEuros() =>
        FinalConsumers.For("ES").EnsureWithinLimit(5000m, "COP", "x.code");

    [Fact]
    public void NoOtherCountryHasALimit()
    {
        FinalConsumers.For("CO").EnsureWithinLimit(1_000_000m, "EUR", "x");
        FinalConsumers.For("US").EnsureWithinLimit(1_000_000m, "EUR", "x");
    }
}
