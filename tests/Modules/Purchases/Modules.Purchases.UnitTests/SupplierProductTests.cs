using Modules.Purchases.Domain;
using static Modules.Purchases.UnitTests.PurchaseOrderTestData;

namespace Modules.Purchases.UnitTests;

public sealed class SupplierProductTests
{
    private static readonly Guid SupplierVariantId = Guid.Parse("0196b8a0-0000-7000-8000-0000000000a1");

    private static readonly Guid VariantId = Guid.Parse("0196b8a0-0000-7000-8000-0000000000a2");

    [Fact]
    public void ALinkedProductHasAVariantAndNoNewProduct()
    {
        var link = SupplierProduct.LinkedTo(TenantId, SupplierId, SupplierVariantId, "001", VariantId, Now);

        Assert.Equal(TenantId, link.TenantId);
        Assert.Equal(SupplierId, link.SupplierId);
        Assert.Equal(SupplierVariantId, link.SupplierVariantId);
        Assert.Equal("001", link.SupplierCode);
        Assert.Equal(VariantId, link.VariantId);
        Assert.Null(link.NewProductName);
        Assert.Null(link.NewProductCode);
        Assert.False(link.IsPending);
        Assert.Equal(Now, link.CreatedAt);
        Assert.Equal(Now, link.UpdatedAt);
    }

    [Fact]
    public void APendingProductKeepsTheChosenNameAndCodeTrimmed()
    {
        var link = SupplierProduct.ForNewProduct(
            TenantId, SupplierId, SupplierVariantId, "  001  ", "  Guante nitrilo  ", "  001-2 ", Now);

        Assert.True(link.IsPending);
        Assert.Null(link.VariantId);
        Assert.Equal("Guante nitrilo", link.NewProductName);
        Assert.Equal("001-2", link.NewProductCode);
        Assert.Equal("001", link.SupplierCode);
    }

    [Fact]
    public void LinkingAPendingProductClearsTheChosenNameAndCode()
    {
        var link = SupplierProduct.ForNewProduct(TenantId, SupplierId, SupplierVariantId, "001", "Guante", "001-2", Now);
        var later = Now.AddHours(1);

        link.LinkTo(VariantId, later);

        Assert.False(link.IsPending);
        Assert.Equal(VariantId, link.VariantId);
        Assert.Null(link.NewProductName);
        Assert.Null(link.NewProductCode);
        Assert.Equal(later, link.UpdatedAt);
        Assert.Equal(Now, link.CreatedAt);
    }

    [Fact]
    public void ChangingALinkedProductToANewOneClearsTheVariant()
    {
        var link = SupplierProduct.LinkedTo(TenantId, SupplierId, SupplierVariantId, "001", VariantId, Now);

        link.LinkToNewProduct(" Guante ", " 001-3 ", Now.AddHours(2));

        Assert.True(link.IsPending);
        Assert.Null(link.VariantId);
        Assert.Equal("Guante", link.NewProductName);
        Assert.Equal("001-3", link.NewProductCode);
    }
}
