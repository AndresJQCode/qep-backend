using System.Reflection;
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

    // Tarjeta 615: un proveedor externo no tiene variante propia suya; el código y el costo son del vínculo.
    [Fact]
    public void AnExternalLinkKeepsItsCodeCostAndCurrency()
    {
        var link = SupplierProduct.ForExternal(TenantId, SupplierId, VariantId, "  TA-10 ", SupplierCost.From(12500m, "COP"), Now);

        Assert.Equal((TenantId, SupplierId, VariantId), (link.TenantId, link.SupplierId, link.VariantId));
        Assert.Null(link.SupplierVariantId);
        Assert.Equal("TA-10", link.SupplierCode);
        Assert.Equal((12500m, "COP"), (link.Cost?.UnitCost, link.Cost?.Currency));
        Assert.False(link.IsPreferred);
        Assert.False(link.IsPending);
        Assert.Equal(1, link.Version);
        Assert.Equal((Now, Now), (link.CreatedAt, link.UpdatedAt));
    }

    // Tarjeta 680, CA-4: el costo y su moneda son un solo valor, con la moneda normalizada.
    [Fact]
    public void ACostKeepsItsAmountAndNormalizesItsCurrency()
    {
        var cost = SupplierCost.From(12500m, " cop ");

        Assert.Equal((12500m, "COP"), (cost.UnitCost, cost.Currency));
    }

    // Tarjeta 690, CA-5: sólo From construye un costo, para que la moneda llegue siempre normalizada.
    [Fact]
    public void ACostIsBuiltOnlyThroughFrom()
    {
        var constructors = typeof(SupplierCost).GetConstructors(BindingFlags.Instance | BindingFlags.Public);

        Assert.Empty(constructors);
    }

    [Fact]
    public void AWholesalerLinkIsBornWithoutACost()
    {
        var link = SupplierProduct.LinkedTo(TenantId, SupplierId, SupplierVariantId, "001", VariantId, Now);

        Assert.Null(link.Cost);
    }

    [Fact]
    public void AnExternalLinkWithoutCodeKeepsItNull()
    {
        var link = SupplierProduct.ForExternal(TenantId, SupplierId, VariantId, "  ", SupplierCost.From(100m, "COP"), Now);

        Assert.Null(link.SupplierCode);
    }

    [Fact]
    public void ALinkedProductStartsAtVersionOneWithoutCostOrPreference()
    {
        var link = SupplierProduct.LinkedTo(TenantId, SupplierId, SupplierVariantId, "001", VariantId, Now);

        Assert.Equal(1, link.Version);
        Assert.False(link.IsPreferred);
        Assert.Null(link.Cost?.UnitCost);
        Assert.Null(link.Cost?.Currency);
    }

    [Fact]
    public void EditingWithTheSameValuesChangesNothing()
    {
        var link = SupplierProduct.ForExternal(TenantId, SupplierId, VariantId, "TA-10", SupplierCost.From(12500m, "COP"), Now);

        var changed = link.Edit(" TA-10 ", SupplierCost.From(12500m, "COP"), Now.AddHours(1));

        Assert.False(changed);
        Assert.Equal(1, link.Version);
        Assert.Equal(Now, link.UpdatedAt);
    }

    [Fact]
    public void EditingRaisesTheVersion()
    {
        var link = SupplierProduct.ForExternal(TenantId, SupplierId, VariantId, "TA-10", SupplierCost.From(12500m, "COP"), Now);
        var later = Now.AddHours(1);

        var changed = link.Edit("TA-11", SupplierCost.From(13000m, "USD"), later);

        Assert.True(changed);
        Assert.Equal(("TA-11", 13000m, "USD"), (link.SupplierCode, link.Cost?.UnitCost, link.Cost?.Currency));
        Assert.Equal(2, link.Version);
        Assert.Equal(later, link.UpdatedAt);
        Assert.Equal(Now, link.CreatedAt);
    }

    [Fact]
    public void AnEmptyCodeOnEditLeavesItNull()
    {
        var link = SupplierProduct.ForExternal(TenantId, SupplierId, VariantId, "TA-10", SupplierCost.From(12500m, "COP"), Now);

        Assert.True(link.Edit("", SupplierCost.From(12500m, "COP"), Now.AddHours(1)));

        Assert.Null(link.SupplierCode);
    }

    [Fact]
    public void RecordingACostReplacesTheCostAndKeepsTheSupplierCode()
    {
        var link = SupplierProduct.ForExternal(TenantId, SupplierId, VariantId, "TA-10", SupplierCost.From(12500m, "COP"), Now);

        var changed = link.RecordCost(SupplierCost.From(13000m, "COP"), Now.AddHours(1));
        var repeated = link.RecordCost(SupplierCost.From(13000m, "COP"), Now.AddHours(2));

        Assert.True(changed);
        Assert.False(repeated);
        Assert.Equal(("TA-10", 13000m, "COP"), (link.SupplierCode, link.Cost?.UnitCost, link.Cost?.Currency));
        Assert.Equal(2, link.Version);
        Assert.Equal(Now.AddHours(1), link.UpdatedAt);
    }

    [Fact]
    public void SettingThePreferenceRaisesTheVersionOnlyWhenItChanges()
    {
        var link = SupplierProduct.ForExternal(TenantId, SupplierId, VariantId, "TA-10", SupplierCost.From(12500m, "COP"), Now);

        Assert.True(link.SetPreferred(true, Now.AddHours(1)));
        Assert.False(link.SetPreferred(true, Now.AddHours(2)));
        Assert.True(link.IsPreferred);
        Assert.Equal(2, link.Version);

        Assert.True(link.SetPreferred(false, Now.AddHours(3)));
        Assert.False(link.IsPreferred);
        Assert.Equal(3, link.Version);
    }

    [Fact]
    public void APendingProductCannotBePreferred()
    {
        var link = SupplierProduct.ForNewProduct(TenantId, SupplierId, SupplierVariantId, "001", "Guante", "001-2", Now);

        Assert.Throws<InvalidOperationException>(() => link.SetPreferred(true, Now));
        Assert.False(link.SetPreferred(false, Now));
    }

    [Fact]
    public void ChangingTheTargetDropsThePreference()
    {
        var toOther = SupplierProduct.LinkedTo(TenantId, SupplierId, SupplierVariantId, "001", VariantId, Now);
        toOther.SetPreferred(true, Now.AddHours(1));
        var toNew = SupplierProduct.LinkedTo(TenantId, SupplierId, SupplierVariantId, "001", VariantId, Now);
        toNew.SetPreferred(true, Now.AddHours(1));

        toOther.LinkTo(Guid.CreateVersion7(), Now.AddHours(2));
        toNew.LinkToNewProduct("Guante", "001-3", Now.AddHours(2));

        Assert.False(toOther.IsPreferred);
        Assert.False(toNew.IsPreferred);
        Assert.Equal(3, toOther.Version);
        Assert.Equal(3, toNew.Version);
    }
}
