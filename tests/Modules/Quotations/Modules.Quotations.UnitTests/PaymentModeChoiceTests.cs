using FluentValidation;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>La tabla del contrato que elige el medio de pago efectivo (spec 2026-12-05, «Contrato»).</summary>
public sealed class PaymentModeChoiceTests
{
    private static ShippingRequest Shipping(bool cashOnDelivery) => new(null, null, 0m, cashOnDelivery);

    // Fila 1: paymentMode presente manda y shipping.cashOnDelivery se ignora.
    [Theory]
    [InlineData("CashOnDelivery", false, PaymentMode.CashOnDelivery)]
    [InlineData("Prepaid", true, PaymentMode.Prepaid)]
    public void APresentPaymentModeWins(string paymentMode, bool shippingCashOnDelivery, PaymentMode expected)
    {
        var choice = PaymentModeChoice.Resolve(paymentMode, Shipping(shippingCashOnDelivery), PaymentMode.Prepaid, false);

        Assert.Equal(expected, choice.Mode);
        Assert.True(choice.FromPaymentMode);
        Assert.Equal("PaymentMode", choice.ErrorFieldKey);
    }

    [Fact]
    public void APresentPaymentModeWinsWithoutShippingToo()
    {
        var choice = PaymentModeChoice.Resolve("CashOnDelivery", null, null, false);

        Assert.Equal(PaymentMode.CashOnDelivery, choice.Mode);
        Assert.True(choice.FromPaymentMode);
    }

    // Fila 2: sin paymentMode, manda shipping.cashOnDelivery como hoy, y los errores no llevan el campo.
    [Theory]
    [InlineData(true, PaymentMode.CashOnDelivery)]
    [InlineData(false, PaymentMode.Prepaid)]
    public void WithoutPaymentModeTheShippingFlagDecides(bool shippingCashOnDelivery, PaymentMode expected)
    {
        var choice = PaymentModeChoice.Resolve(null, Shipping(shippingCashOnDelivery), PaymentMode.CashOnDelivery, false);

        Assert.Equal(expected, choice.Mode);
        Assert.False(choice.FromPaymentMode);
        Assert.Null(choice.ErrorFieldKey);
    }

    // Fila 3, al crear: D-4.
    [Fact]
    public void WithNeitherACreationIsPrepaid()
    {
        var choice = PaymentModeChoice.Resolve(null, null, current: null, false);

        Assert.Equal(PaymentMode.Prepaid, choice.Mode);
        Assert.False(choice.FromPaymentMode);
    }

    // Fila 3, al editar: se conserva el que tenía el documento.
    [Fact]
    public void WithNeitherAnEditKeepsTheMode()
    {
        var choice = PaymentModeChoice.Resolve(null, null, PaymentMode.CashOnDelivery, false);

        Assert.Null(choice.Mode);
    }

    // Con recogida queda Prepaid venga lo que venga, sin marcar el campo: es lo que hace el envío.
    [Theory]
    [InlineData("CashOnDelivery")]
    [InlineData(null)]
    public void PickupIsAlwaysPrepaid(string? paymentMode)
    {
        var choice = PaymentModeChoice.Resolve(paymentMode, Shipping(true), PaymentMode.CashOnDelivery, isStorePickup: true);

        Assert.Equal(PaymentMode.Prepaid, choice.Mode);
        Assert.Null(choice.ErrorFieldKey);
    }

    [Theory]
    [InlineData("Prepaid", true)]
    [InlineData("CashOnDelivery", true)]
    [InlineData(null, true)]
    [InlineData("cashOnDelivery", false)]
    [InlineData("1", false)]
    [InlineData("", false)]
    public void OnlyTheExactNamesAreValid(string? paymentMode, bool valid) =>
        Assert.Equal(valid, PaymentModeChoice.IsValid(paymentMode));

    // Quien llegue sin pasar por el validador recibe el mismo 422 con el campo, no un 500 de Enum.Parse.
    [Fact]
    public void AnUnknownValueIsAValidationErrorOnTheField()
    {
        var error = Assert.Throws<ValidationException>(() => PaymentModeChoice.Resolve("Credit", null, null, false));

        Assert.Equal("PaymentMode", Assert.Single(error.Errors).PropertyName);
    }
}
