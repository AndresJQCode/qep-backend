using Modules.Quotations.Application;

namespace Modules.Quotations.UnitTests;

public sealed class ShippingRequestValidatorTests
{
    // La columna `freight_amount` es numeric(14,2): doce enteros y dos decimales.
    [Fact]
    public void AnAmountThatDoesNotFitInTheColumnIsAFieldError()
    {
        var result = new ShippingRequestValidator().Validate(new ShippingRequest(null, "Charged", 1_000_000_000_000m));

        Assert.Equal("FreightAmount", Assert.Single(result.Errors).PropertyName);
    }

    [Fact]
    public void TheLargestAmountOfTheColumnIsAccepted()
    {
        var result = new ShippingRequestValidator().Validate(new ShippingRequest(null, "Charged", 999_999_999_999.99m));

        Assert.True(result.IsValid);
    }
}
