using FluentValidation.Results;
using Modules.Purchases.Application;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// Tarjeta 628, CA-3: el alta de un vínculo y el vincular una línea de una orden aceptan el mismo destino (una variante propia o un
/// producto nuevo), así que dan el mismo campo, el mismo código y el mismo mensaje para un destino malo.
/// </summary>
public sealed class SupplierProductTargetRulesTests
{
    private const string ExactlyOne = "Exactly one of variantId or newProduct is required.";

    private static ValidationResult OnLinkLine(Guid? variantId, NewSupplierProductRequest? newProduct) =>
        new LinkPurchaseOrderLineValidator().Validate(
            new LinkPurchaseOrderLineCommand(
                PurchaseOrderTestData.TenantId, Guid.CreateVersion7(), Guid.CreateVersion7(), 1, variantId, newProduct));

    private static ValidationResult OnLinkSupplierProduct(Guid? variantId, NewSupplierProductRequest? newProduct) =>
        new LinkSupplierProductValidator().Validate(
            new LinkSupplierProductCommand(
                PurchaseOrderTestData.TenantId, Guid.CreateVersion7(), Guid.CreateVersion7(), variantId, newProduct));

    // El mensaje literal sólo donde el repo lo escribe; el de FluentValidation depende de la cultura y sólo se compara entre los dos.
    public static TheoryData<Guid?, NewSupplierProductRequest?, string, string, string?> BadTargets => new()
    {
        { null, null, "VariantId", "PredicateValidator", ExactlyOne },
        { Guid.CreateVersion7(), new NewSupplierProductRequest("Guante", "001-2"), "VariantId", "PredicateValidator", ExactlyOne },
        { Guid.Empty, null, "VariantId", "NotEqualValidator", null },
        { null, new NewSupplierProductRequest("", "001-2"), "NewProduct.Name", "NotEmptyValidator", null },
        { null, new NewSupplierProductRequest("Guante", ""), "NewProduct.Code", "NotEmptyValidator", null },
    };

    [Theory]
    [MemberData(nameof(BadTargets))]
    public void BothLinksRejectABadTargetWithTheSameFieldAndMessage(
        Guid? variantId, NewSupplierProductRequest? newProduct, string field, string errorCode, string? message)
    {
        var onLine = Assert.Single(OnLinkLine(variantId, newProduct).Errors);
        var onLink = Assert.Single(OnLinkSupplierProduct(variantId, newProduct).Errors);

        Assert.Equal((field, errorCode), (onLine.PropertyName, onLine.ErrorCode));
        Assert.Equal((field, errorCode, onLine.ErrorMessage), (onLink.PropertyName, onLink.ErrorCode, onLink.ErrorMessage));
        if (message is not null)
        {
            Assert.Equal(message, onLine.ErrorMessage);
        }
    }

    [Fact]
    public void BothLinksAcceptAGoodTarget()
    {
        Assert.True(OnLinkLine(Guid.CreateVersion7(), null).IsValid);
        Assert.True(OnLinkLine(null, new NewSupplierProductRequest("Guante", "001-2")).IsValid);
        Assert.True(OnLinkSupplierProduct(Guid.CreateVersion7(), null).IsValid);
        Assert.True(OnLinkSupplierProduct(null, new NewSupplierProductRequest("Guante", "001-2")).IsValid);
    }
}
