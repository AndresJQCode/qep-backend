using Modules.Catalog.Domain;
using Modules.Purchases.Domain;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Compras no ve Catalog, así que repite los largos del producto que el mayorista confirma. Esta prueba los amarra: si Catalog
/// cambia un tope, el vínculo pendiente dejaría de caber en el producto que se crea.
/// </summary>
public sealed class SupplierProductLimitsTests
{
    [Fact]
    public void TheLimitsAreTheOnesOfTheCatalog()
    {
        Assert.Equal(Product.NameMaxLength, SupplierProduct.NewProductNameMaxLength);
        Assert.Equal(Product.CodeMaxLength, SupplierProduct.NewProductCodeMaxLength);
    }

    // Compras repite el literal del permiso de lectura de stock del WMS (no lo ve); si el WMS lo renombra, los candidatos se quedarían
    // sin stock sin que nada falle.
    [Fact]
    public void TheStockPermissionOfTheCandidatesIsTheWmsOne() =>
        Assert.Equal(Modules.Wms.Application.WmsPermissions.StockRead, Modules.Purchases.Application.ListLinkCandidatesHandler.StockReadPermission);
}
