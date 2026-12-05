using Modules.Quotations.Application;

namespace Modules.Quotations.UnitTests;

/// <summary>Spec 2026-12-05 §2.1 (CA-10): el modo de pago de la fila y del detalle sale de la contraentrega del envío, con el
/// nombre que lee el frontend.</summary>
public sealed class OrderPaymentModesTests
{
    [Theory]
    [InlineData(true, "CashOnDelivery")]
    [InlineData(false, "Prepaid")]
    public void ThePaymentModeFollowsCashOnDelivery(bool cashOnDelivery, string expected) =>
        Assert.Equal(expected, OrderPaymentModes.Of(cashOnDelivery));

    [Fact]
    public void TheNamesAreTheOnesTheFrontendReads() =>
        Assert.Equal(("CashOnDelivery", "Prepaid"), (OrderPaymentModes.CashOnDelivery, OrderPaymentModes.Prepaid));
}
