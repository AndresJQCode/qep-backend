using FluentValidation;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>La tabla del contrato que elige el medio de pago efectivo (spec 2026-12-05, fase 2, «Contrato»).</summary>
public sealed class PaymentModeChoiceTests
{
    // Fila 1: paymentMode presente manda, y los errores de la contraentrega marcan el campo.
    [Theory]
    [InlineData("CashOnDelivery", PaymentMode.CashOnDelivery)]
    [InlineData("Prepaid", PaymentMode.Prepaid)]
    public void APresentPaymentModeWins(string paymentMode, PaymentMode expected)
    {
        var choice = PaymentModeChoice.Resolve(paymentMode, PaymentMode.Prepaid, false);

        Assert.Equal(expected, choice.Mode);
        Assert.Equal("PaymentMode", choice.ErrorFieldKey);
    }

    [Fact]
    public void APresentPaymentModeWinsOnACreationToo()
    {
        var choice = PaymentModeChoice.Resolve("CashOnDelivery", null, false);

        Assert.Equal(PaymentMode.CashOnDelivery, choice.Mode);
        Assert.Equal("PaymentMode", choice.ErrorFieldKey);
    }

    // Fila 2, al crear: D-4.
    [Fact]
    public void WithoutPaymentModeACreationIsPrepaid()
    {
        var choice = PaymentModeChoice.Resolve(null, current: null, false);

        Assert.Equal(PaymentMode.Prepaid, choice.Mode);
        Assert.Equal("PaymentMode", choice.ErrorFieldKey);
    }

    // Fila 3, al editar: se conserva el que tenía el documento, y un error de la contraentrega sigue marcando el campo.
    [Theory]
    [InlineData(PaymentMode.CashOnDelivery)]
    [InlineData(PaymentMode.Prepaid)]
    public void WithoutPaymentModeAnEditKeepsTheMode(PaymentMode current)
    {
        var choice = PaymentModeChoice.Resolve(null, current, false);

        Assert.Null(choice.Mode);
        Assert.Equal("PaymentMode", choice.ErrorFieldKey);
    }

    // Con recogida queda Prepaid venga lo que venga, sin marcar el campo: es lo que hace el envío.
    [Theory]
    [InlineData("CashOnDelivery")]
    [InlineData(null)]
    public void PickupIsAlwaysPrepaid(string? paymentMode)
    {
        var choice = PaymentModeChoice.Resolve(paymentMode, PaymentMode.CashOnDelivery, isStorePickup: true);

        Assert.Equal(PaymentMode.Prepaid, choice.Mode);
        Assert.Null(choice.ErrorFieldKey);
    }

    // Los documentos de proyecto ignoran el medio: nunca dispara errores de contraentrega.
    [Fact]
    public void KeepNeverNamesTheField()
    {
        Assert.Null(PaymentModeChoice.Keep.Mode);
        Assert.Null(PaymentModeChoice.Keep.ErrorFieldKey);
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
        var error = Assert.Throws<ValidationException>(() => PaymentModeChoice.Resolve("Credit", null, false));

        Assert.Equal("PaymentMode", Assert.Single(error.Errors).PropertyName);
    }
}
