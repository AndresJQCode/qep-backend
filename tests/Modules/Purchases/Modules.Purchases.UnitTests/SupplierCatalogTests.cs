using BuildingBlocks.Application;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.UnitTests;

/// <summary>Mayorista fase 3 (Task 6): el catálogo del mayorista para armar una orden, con el costo que la orden guardaría.</summary>
public sealed class SupplierCatalogTests
{
    private static readonly Guid TenantId = PurchaseOrderTestData.TenantId;
    private static readonly Guid Wholesaler = PurchaseOrderTestData.SupplierTenantId;

    private readonly FakeSupplierLookup _suppliers = new();
    private readonly FakeWholesaleCatalog _wholesale = new();
    private readonly FakeSupplierProductRepository _links = new();
    private readonly FakeCatalogLookup _ownCatalog = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ListSupplierCatalogHandler Handler(params string[] permissions) =>
        new(new FakeExecutionContext(TenantId, permissions.Length == 0 ? [PurchasesPermissions.OrderManage] : permissions),
            _suppliers, _wholesale, _links, new OwnProductResolver(_ownCatalog));

    [Fact]
    public async Task CatalogOfANonLinkedSupplierIs422()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Textiles del Valle");

        var error = await Assert.ThrowsAsync<PurchasesDomainException>(() =>
            Handler().HandleAsync(new ListSupplierCatalogQuery(TenantId, PurchaseOrderTestData.SupplierId, null, 1, 50), Ct));

        Assert.Equal(PurchasesErrorCodes.SupplierNotLinked, error.Code);
        Assert.Empty(_wholesale.Searches);
    }

    [Fact]
    public async Task AnotherTenantsSupplierIs404()
    {
        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            Handler().HandleAsync(new ListSupplierCatalogQuery(TenantId, Guid.CreateVersion7(), null, 1, 50), Ct));

        Assert.Equal("suppliers.supplier.not_found", error.Code);
    }

    [Fact]
    public async Task TheCatalogNeedsOrderManage()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central", linkedTenantId: Wholesaler);

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler(PurchasesPermissions.OrderRead)
                .HandleAsync(new ListSupplierCatalogQuery(TenantId, PurchaseOrderTestData.SupplierId, null, 1, 50), Ct));

        Assert.Equal("authorization.denied", error.Code);
    }

    [Fact]
    public async Task CatalogItemsCarryTheNetUnitCost()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central", linkedTenantId: Wholesaler);
        var item = _wholesale.Add("ACE-1", 14000m, 15m, 11900m, 19m);

        var page = await Handler().HandleAsync(
            new ListSupplierCatalogQuery(TenantId, PurchaseOrderTestData.SupplierId, " aceite ", 2, 0), Ct);

        Assert.Equal(("USD", 1, 2, 50), (page.Currency, page.Total, page.Page, page.PageSize));
        Assert.Equal(new SupplierCatalogPriceListDto("Distribuidor estándar", 15m), page.PriceList);
        Assert.Equal(
            new SupplierCatalogItemDto(item.VariantId, "ACE-1", "Producto ACE-1", 14000m, 15m, 11900m, 19m, 10000m),
            Assert.Single(page.Items));
        Assert.Equal([(TenantId, Wholesaler, (string?)"aceite", 2, 50)], _wholesale.Searches);
    }

    // Spec 2026-11-19: el ítem sigue plano por variante pero trae el producto y la foto para agrupar y dibujar tarjetas.
    [Fact]
    public async Task CatalogItemsCarryTheProductAndPhoto()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central", linkedTenantId: Wholesaler);
        var productId = Guid.CreateVersion7();
        var medium = _wholesale.Add("CAM-M", 14000m, 15m, 11900m, 19m);
        var large = _wholesale.Add("CAM-L", 14000m, 15m, 11900m, 19m);
        _wholesale.Items[medium.VariantId] = medium with
        {
            ProductId = productId,
            ProductName = "Camiseta",
            ImageUrl = "https://cdn.example.co/m.png",
        };
        _wholesale.Items[large.VariantId] = large with { ProductId = productId, ProductName = "Camiseta", ImageUrl = null };

        var page = await Handler().HandleAsync(
            new ListSupplierCatalogQuery(TenantId, PurchaseOrderTestData.SupplierId, null, 1, 50), Ct);

        Assert.Equal(
            [(productId, "Camiseta", (string?)"https://cdn.example.co/m.png"), (productId, "Camiseta", null)],
            page.Items.Select(item => (item.ProductId, item.ProductName, item.ImageUrl)));
    }

    // Spec 2026-12-03 miniaturas-pos-mayorista (R3): la miniatura del puerto llega al ítem, también con la lista oculta; sin ella, null.
    [Fact]
    public async Task CatalogItemsCarryTheThumbnailEvenWithAHiddenPriceList()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central", linkedTenantId: Wholesaler);
        var withThumbnail = _wholesale.Add("CAM-M", 14000m, 15m, 11900m, 19m);
        var without = _wholesale.Add("CAM-L", 14000m, 15m, 11900m, 19m);
        _wholesale.Items[withThumbnail.VariantId] = withThumbnail with
        {
            ImageUrl = "https://cdn.example.co/m.png",
            ThumbnailUrl = "https://cdn.example.co/m-t.webp",
        };
        _wholesale.Items[without.VariantId] = without with { ImageUrl = "https://cdn.example.co/l.png", ThumbnailUrl = null };

        var visible = await Handler().HandleAsync(
            new ListSupplierCatalogQuery(TenantId, PurchaseOrderTestData.SupplierId, null, 1, 50), Ct);
        _wholesale.ShowPrices = false;
        var hidden = await Handler().HandleAsync(
            new ListSupplierCatalogQuery(TenantId, PurchaseOrderTestData.SupplierId, null, 1, 50), Ct);

        foreach (var page in new[] { visible, hidden })
        {
            Assert.Equal(
                [(string?)"https://cdn.example.co/m-t.webp", null],
                page.Items.Select(item => item.ThumbnailUrl));
        }
    }

    // Tarjeta 611: cada ítem dice a qué producto propio corresponde (nulo = sin vincular).
    [Fact]
    public async Task ALinkedItemCarriesTheOwnProduct()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central", linkedTenantId: Wholesaler);
        var item = _wholesale.Add("001", 14000m, 15m, 11900m, 19m);
        var own = _ownCatalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        _links.Seed(SupplierProduct.LinkedTo(
            TenantId, PurchaseOrderTestData.SupplierId, item.VariantId, "001", own.VariantId, PurchaseOrderTestData.Now));

        var page = await Handler().HandleAsync(
            new ListSupplierCatalogQuery(TenantId, PurchaseOrderTestData.SupplierId, null, 1, 50), Ct);

        Assert.Equal(
            new OwnProductDto(own.VariantId, "SEG-008", "Guante nitrilo M (par)", false),
            Assert.Single(page.Items).OwnProduct);
    }

    [Fact]
    public async Task APendingItemHasNoVariantAndIsPending()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central", linkedTenantId: Wholesaler);
        var item = _wholesale.Add("001", 14000m, 15m, 11900m, 19m);
        _links.Seed(SupplierProduct.ForNewProduct(
            TenantId, PurchaseOrderTestData.SupplierId, item.VariantId, "001", "Guante nuevo", "001-2", PurchaseOrderTestData.Now));

        var page = await Handler().HandleAsync(
            new ListSupplierCatalogQuery(TenantId, PurchaseOrderTestData.SupplierId, null, 1, 50), Ct);

        Assert.Equal(new OwnProductDto(null, "001-2", "Guante nuevo", true), Assert.Single(page.Items).OwnProduct);
    }

    [Fact]
    public async Task AnUnlinkedItemHasNullOwnProduct()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central", linkedTenantId: Wholesaler);
        _wholesale.Add("001", 14000m, 15m, 11900m, 19m);

        var page = await Handler().HandleAsync(
            new ListSupplierCatalogQuery(TenantId, PurchaseOrderTestData.SupplierId, null, 1, 50), Ct);

        Assert.Null(Assert.Single(page.Items).OwnProduct);
    }

    // Un PUT de producto o la sincronización de Shopify pueden borrar una variante sin pasar por la limpieza: el vínculo queda
    // huérfano y se lee como «sin vincular», no como un producto que ya no existe.
    [Fact]
    public async Task ALinkToAVariantThatNoLongerExistsReadsAsUnlinked()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central", linkedTenantId: Wholesaler);
        var item = _wholesale.Add("001", 14000m, 15m, 11900m, 19m);
        _links.Seed(SupplierProduct.LinkedTo(
            TenantId, PurchaseOrderTestData.SupplierId, item.VariantId, "001", Guid.CreateVersion7(), PurchaseOrderTestData.Now));

        var page = await Handler().HandleAsync(
            new ListSupplierCatalogQuery(TenantId, PurchaseOrderTestData.SupplierId, null, 1, 50), Ct);

        Assert.Null(Assert.Single(page.Items).OwnProduct);
    }

    [Fact]
    public async Task ThePageSizeIsCappedAt200()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central", linkedTenantId: Wholesaler);

        var page = await Handler().HandleAsync(
            new ListSupplierCatalogQuery(TenantId, PurchaseOrderTestData.SupplierId, null, 0, 500), Ct);

        Assert.Equal((1, 200), (page.Page, page.PageSize));
    }

    // Tarjeta 808: la página acotada es la que llega al mayorista, no la pedida.
    [Fact]
    public async Task AHugePageIsCapped()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central", linkedTenantId: Wholesaler);

        var page = await Handler().HandleAsync(
            new ListSupplierCatalogQuery(TenantId, PurchaseOrderTestData.SupplierId, null, 2147483647, 500), Ct);

        Assert.Equal((10737418, 200), (page.Page, page.PageSize));
        var search = Assert.Single(_wholesale.Searches);
        Assert.Equal((10737418, 200), (search.Page, search.PageSize));
    }

    // Spec 2026-11-19: con la lista oculta del mayorista, el BFF no manda montos pero sí lo que identifica al producto.
    [Fact]
    public async Task ACatalogOfAHiddenPriceListHasNoAmounts()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central", linkedTenantId: Wholesaler);
        var item = _wholesale.Add("ACE-1", 14000m, 15m, 11900m, 19m);
        _wholesale.Items[item.VariantId] = item with
        {
            ProductId = Guid.CreateVersion7(),
            ProductName = "Aceite",
            ImageUrl = "https://cdn.example.co/a.png",
        };
        _wholesale.ShowPrices = false;

        var page = await Handler().HandleAsync(
            new ListSupplierCatalogQuery(TenantId, PurchaseOrderTestData.SupplierId, null, 1, 50), Ct);

        Assert.False(page.ShowPrices);
        Assert.Equal(new SupplierCatalogPriceListDto("Distribuidor estándar", null), page.PriceList);
        var shown = Assert.Single(page.Items);
        Assert.Equal((null, null, null, null), (shown.BasePrice, shown.DiscountPercent, shown.ListPrice, shown.UnitCost));
        Assert.Equal(
            (item.VariantId, "ACE-1", "Producto ACE-1", 19m, "Aceite", "https://cdn.example.co/a.png"),
            (shown.VariantId, shown.Code, shown.Name, shown.TaxRatePercent, shown.ProductName, shown.ImageUrl));
        Assert.Equal(1, page.Total);
    }

    [Fact]
    public async Task ACatalogOfAVisiblePriceListKeepsItsAmounts()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central", linkedTenantId: Wholesaler);
        var item = _wholesale.Add("ACE-1", 14000m, 15m, 11900m, 19m);
        _wholesale.ShowPrices = true;

        var page = await Handler().HandleAsync(
            new ListSupplierCatalogQuery(TenantId, PurchaseOrderTestData.SupplierId, null, 1, 50), Ct);

        Assert.True(page.ShowPrices);
        Assert.Equal(new SupplierCatalogPriceListDto("Distribuidor estándar", 15m), page.PriceList);
        Assert.Equal(
            new SupplierCatalogItemDto(item.VariantId, "ACE-1", "Producto ACE-1", 14000m, 15m, 11900m, 19m, 10000m),
            Assert.Single(page.Items));
    }

    // Tarjeta 617, CA-7: cuántos otros proveedores le venden el producto propio al que apunta cada ítem, en una sola lectura de la página.
    private (Guid OwnVariantId, WholesaleCatalogItem Item) LinkedItem(string code)
    {
        var own = _ownCatalog.Add("OWN-" + code, "Propio " + code, 0m);
        var item = _wholesale.Add(code, 14000m, 15m, 11900m, 19m);
        _links.Seed(SupplierProduct.LinkedTo(
            TenantId, PurchaseOrderTestData.SupplierId, item.VariantId, code, own.VariantId, PurchaseOrderTestData.Now));
        return (own.VariantId, item);
    }

    private void OtherSupplierSells(Guid ownVariantId, int links = 1)
    {
        var supplierId = Guid.CreateVersion7();
        _suppliers.Add(supplierId, "Otro " + supplierId.ToString("N")[..6]);
        for (var index = 0; index < links; index++)
        {
            _links.Seed(SupplierProduct.ForExternal(
                TenantId, supplierId, ownVariantId, "X-" + index, SupplierCost.From(5000m, "COP"), PurchaseOrderTestData.Now));
        }
    }

    [Fact]
    public async Task ALinkedItemCountsItsOtherSuppliers()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central", linkedTenantId: Wholesaler);
        var (ownVariantId, item) = LinkedItem("ACE-1");
        OtherSupplierSells(ownVariantId);
        // Un proveedor con dos vínculos a la misma variante cuenta una sola vez.
        OtherSupplierSells(ownVariantId, links: 2);

        var page = await Handler().HandleAsync(
            new ListSupplierCatalogQuery(TenantId, PurchaseOrderTestData.SupplierId, null, 1, 50), Ct);

        var row = Assert.Single(page.Items);
        Assert.Equal(item.VariantId, row.VariantId);
        Assert.Equal(2, row.OtherSupplierCount);
    }

    [Fact]
    public async Task AnUnlinkedPendingOrOrphanItemCountsZero()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central", linkedTenantId: Wholesaler);
        var unlinked = _wholesale.Add("SIN-1", 14000m, 15m, 11900m, 19m);
        var pending = _wholesale.Add("PEN-1", 14000m, 15m, 11900m, 19m);
        var orphan = _wholesale.Add("ORF-1", 14000m, 15m, 11900m, 19m);
        _links.Seed(SupplierProduct.ForNewProduct(
            TenantId, PurchaseOrderTestData.SupplierId, pending.VariantId, "PEN-1", "Nuevo", "NEW-1", PurchaseOrderTestData.Now));
        // Huérfano: el vínculo apunta a una variante propia que ya no existe en el catálogo.
        _links.Seed(SupplierProduct.LinkedTo(
            TenantId, PurchaseOrderTestData.SupplierId, orphan.VariantId, "ORF-1", Guid.CreateVersion7(), PurchaseOrderTestData.Now));

        var page = await Handler().HandleAsync(
            new ListSupplierCatalogQuery(TenantId, PurchaseOrderTestData.SupplierId, null, 1, 50), Ct);

        Assert.Equal(3, page.Items.Count);
        Assert.All(page.Items, row => Assert.Equal(0, row.OtherSupplierCount));
        Assert.Contains(page.Items, row => row.VariantId == unlinked.VariantId);
        Assert.Empty(_links.ListByVariantsRequests);
    }

    [Fact]
    public async Task TheCountIsReadOnceForTheWholePage()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central", linkedTenantId: Wholesaler);
        var first = LinkedItem("AAA-1");
        var second = LinkedItem("BBB-1");
        var third = LinkedItem("CCC-1");
        OtherSupplierSells(first.OwnVariantId);
        OtherSupplierSells(third.OwnVariantId, links: 1);
        OtherSupplierSells(third.OwnVariantId, links: 1);

        var page = await Handler().HandleAsync(
            new ListSupplierCatalogQuery(TenantId, PurchaseOrderTestData.SupplierId, null, 1, 50), Ct);

        Assert.Equal(
            new[] { (first.Item.VariantId, 1), (second.Item.VariantId, 0), (third.Item.VariantId, 2) }.OrderBy(pair => pair.Item1),
            page.Items.Select(row => (row.VariantId, row.OtherSupplierCount)).OrderBy(pair => pair.Item1));
        var request = Assert.Single(_links.ListByVariantsRequests);
        Assert.Equal(
            new[] { first.OwnVariantId, second.OwnVariantId, third.OwnVariantId }.Order(),
            request.Order());
    }

    private ListSupplierCatalogCategoriesHandler CategoriesHandler(params string[] permissions) =>
        new(new FakeExecutionContext(TenantId, permissions.Length == 0 ? [PurchasesPermissions.OrderManage] : permissions),
            _suppliers, _wholesale);

    private static ListSupplierCatalogCategoriesQuery CategoriesQuery(Guid supplierId) => new(TenantId, supplierId);

    [Fact]
    public async Task CategoriesOfANonLinkedSupplierIs422()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Textiles del Valle");

        var error = await Assert.ThrowsAsync<PurchasesDomainException>(() =>
            CategoriesHandler().HandleAsync(CategoriesQuery(PurchaseOrderTestData.SupplierId), Ct));

        Assert.Equal(PurchasesErrorCodes.SupplierNotLinked, error.Code);
    }

    [Fact]
    public async Task CategoriesOfAnotherTenantsSupplierIs404()
    {
        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            CategoriesHandler().HandleAsync(CategoriesQuery(Guid.CreateVersion7()), Ct));

        Assert.Equal("suppliers.supplier.not_found", error.Code);
    }

    [Fact]
    public async Task CategoriesNeedOrderManage()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central", linkedTenantId: Wholesaler);

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            CategoriesHandler(PurchasesPermissions.OrderRead)
                .HandleAsync(CategoriesQuery(PurchaseOrderTestData.SupplierId), Ct));

        Assert.Equal("authorization.denied", error.Code);
    }

    [Fact]
    public async Task CategoriesWithAnInactiveRelationshipIs403()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central", linkedTenantId: Wholesaler);
        _wholesale.Forbidden = true;

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            CategoriesHandler().HandleAsync(CategoriesQuery(PurchaseOrderTestData.SupplierId), Ct));

        Assert.Equal(PurchasesErrorCodes.RelationshipInactive, error.Code);
    }

    [Fact]
    public async Task CategoriesComeInTheOrderTheWholesalerGives()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central", linkedTenantId: Wholesaler);
        var zeta = new WholesaleCategory(Guid.CreateVersion7(), "Zeta", null);
        var alfa = new WholesaleCategory(Guid.CreateVersion7(), "Alfa", zeta.Id);
        _wholesale.Categories.AddRange([zeta, alfa]);

        var result = await CategoriesHandler().HandleAsync(CategoriesQuery(PurchaseOrderTestData.SupplierId), Ct);

        Assert.Equal(
            [new SupplierCatalogCategoryDto(zeta.Id, "Zeta", null), new SupplierCatalogCategoryDto(alfa.Id, "Alfa", zeta.Id)],
            result.Items);
    }

    [Fact]
    public async Task CatalogPassesTheCategoryIdToTheWholesaleCatalog()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central", linkedTenantId: Wholesaler);
        var categoryId = Guid.CreateVersion7();

        await Handler().HandleAsync(
            new ListSupplierCatalogQuery(TenantId, PurchaseOrderTestData.SupplierId, null, 1, 50, categoryId), Ct);

        Assert.Equal([(Guid?)categoryId], _wholesale.SearchCategoryIds);
    }

    [Fact]
    public async Task CatalogWithoutCategoryIdPassesNull()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central", linkedTenantId: Wholesaler);

        await Handler().HandleAsync(
            new ListSupplierCatalogQuery(TenantId, PurchaseOrderTestData.SupplierId, null, 1, 50), Ct);

        Assert.Equal([(Guid?)null], _wholesale.SearchCategoryIds);
    }
}
