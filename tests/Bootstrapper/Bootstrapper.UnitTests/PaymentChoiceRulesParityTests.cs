using Modules.Invoicing.Application;
using Modules.Siigo.Application.Invoicing;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Tarjeta 520 (CA-3): las reglas de las formas de pago tienen dos copias a propósito (la ruta vieja de Siigo da el 422 con sus claves y
/// Facturación electrónica con las neutras, y los módulos no se ven). La ruta vieja valida con la suya y el gateway vuelve a validar con la
/// de Invoicing, así que las dos tienen que aceptar y rechazar lo mismo.
/// </summary>
public sealed class PaymentChoiceRulesParityTests
{
    private static readonly Guid TenantId = Guid.Parse("0193a1b2-000a-7000-8000-00000000000a");
    private static readonly Guid OrderId = Guid.Parse("0193a1b2-000b-7000-8000-00000000000b");
    private static readonly Guid ProofId = Guid.Parse("0193a1b2-000c-7000-8000-00000000000c");

    [Theory]
    [InlineData("valid", null, true, "5101", true)]
    [InlineData("freight", "Freight", true, "5101", true)]
    [InlineData("unknownKind", "Gift", true, "5101", false)]
    [InlineData("noProof", null, false, "5101", false)]
    [InlineData("noId", null, true, "", false)]
    [InlineData("idOf50", null, true, "12345678901234567890123456789012345678901234567890", true)]
    [InlineData("idOf51", null, true, "123456789012345678901234567890123456789012345678901", false)]
    public void TheOldAndTheNewRulesAgree(string shape, string? kind, bool withProof, string paymentTypeId, bool expected)
    {
        var proofId = withProof ? ProofId : Guid.Empty;

        var old = new CreateSiigoInvoiceBatchValidator().Validate(
            new CreateSiigoInvoiceBatchCommand(TenantId, [OrderId], [new SiigoPaymentChoice(kind, proofId, paymentTypeId)]));
        var neutral = new CreateInvoiceBatchValidator().Validate(
            new CreateInvoiceBatchCommand(TenantId, [OrderId], [new InvoicePaymentInput(kind, proofId, paymentTypeId)]));

        Assert.True(old.IsValid == expected, $"The old rules disagree on the case '{shape}'.");
        Assert.True(neutral.IsValid == expected, $"The new rules disagree on the case '{shape}'.");
    }
}
