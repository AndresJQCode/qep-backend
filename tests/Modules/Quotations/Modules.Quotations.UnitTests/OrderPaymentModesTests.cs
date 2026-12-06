using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>Spec 2026-12-05 §2.1 (CA-10): la fila y el detalle escriben el nombre del enum del dominio, y los DTO usan estas
/// constantes como valor por defecto: tienen que ser los mismos nombres que lee el frontend.</summary>
public sealed class OrderPaymentModesTests
{
    [Fact]
    public void TheNamesAreTheOnesTheFrontendReads() =>
        Assert.Equal(("CashOnDelivery", "Prepaid"), (OrderPaymentModes.CashOnDelivery, OrderPaymentModes.Prepaid));

    [Fact]
    public void TheConstantsMatchTheDomainEnumNames() =>
        Assert.Equal(
            (PaymentMode.CashOnDelivery.ToString(), PaymentMode.Prepaid.ToString()),
            (OrderPaymentModes.CashOnDelivery, OrderPaymentModes.Prepaid));
}
