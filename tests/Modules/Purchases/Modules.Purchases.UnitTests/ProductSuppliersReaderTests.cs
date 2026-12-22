using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// Tarjeta 615, CA-1 y CA-4: lo que la pantalla «Proveedores del producto» dibuja. El costo de un mayorista sale de su lista vigente y
/// nunca de la fila; el de un externo, de lo guardado. La cantidad recibida sale del ledger con inventario activo y de lo confirmado
/// en las órdenes recibidas sin él. Todo se lee por lotes.
/// </summary>
public sealed class ProductSuppliersReaderTests
{
    private static readonly Guid TenantId = PurchaseOrderTestData.TenantId;
    private static readonly DateTimeOffset Now = PurchaseOrderTestData.Now;

    private readonly FakeCatalogLookup _catalog = new();
    private readonly FakeSupplierLookup _suppliers = new();
    private readonly FakeWholesaleCatalog _wholesale = new() { Currency = "COP" };
    private readonly FakeSupplierProductRepository _links = new();
    private readonly FakePurchaseOrderRepository _orders = new();
    private readonly FakeReceiptsReader _receipts = new();
    private readonly Guid _productId = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ProductSuppliersReader Reader() => new(_catalog, _links, _suppliers, new SupplierProductCostReader(_wholesale), new ReceivedQuantityReader(_orders, _receipts));

    private Guid AddWholesaler(string name, Guid? tenant = null, bool isActive = true)
    {
        var id = Guid.CreateVersion7();
        _suppliers.Add(id, name, isActive, linkedTenantId: tenant ?? Guid.CreateVersion7());
        return id;
    }

    private Guid AddExternal(string name, bool isActive = true)
    {
        var id = Guid.CreateVersion7();
        _suppliers.Add(id, name, isActive);
        return id;
    }

    private SupplierProduct LinkWholesaler(Guid supplierId, Guid supplierVariantId, Guid variantId, string code = "ACE-1") =>
        _links.Seed(SupplierProduct.LinkedTo(TenantId, supplierId, supplierVariantId, code, variantId, Now));

    private SupplierProduct LinkExternal(Guid supplierId, Guid variantId, decimal cost = 12500m, string? code = "TA-10") =>
        _links.Seed(SupplierProduct.ForExternal(TenantId, supplierId, variantId, code, SupplierCost.From(cost, "COP"), Now));

    private async Task<ProductSuppliersDto> ReadAsync() =>
        (await Reader().ReadAsync(TenantId, _productId, Ct))!;

    [Fact]
    public async Task AWholesalerCostComesFromItsListWithoutVat()
    {
        var variant = _catalog.AddToProduct(_productId, "SEG-008");
        var supplierId = AddWholesaler("Mayorista Central");
        var item = _wholesale.Add("001", 14000m, 15m, 11900m, 19m);
        LinkWholesaler(supplierId, item.VariantId, variant.VariantId, "001");

        var result = await ReadAsync();

        var row = Assert.Single(result.Items);
        Assert.Equal((10000m, "COP"), (row.UnitCost, row.Currency));
        Assert.Equal(new ProductSupplierRefDto(supplierId, "Mayorista Central", IsLinked: true, IsActive: true), row.Supplier);
        Assert.Equal("001", row.SupplierCode);
    }

    // El costo guardado de la fila de un mayorista vinculado no se usa nunca: si alguien lo escribió, se ignora.
    [Fact]
    public async Task AWholesalerNeverShowsTheStoredCostOfItsRow()
    {
        var variant = _catalog.AddToProduct(_productId, "SEG-008");
        var supplierId = AddWholesaler("Mayorista Central");
        var item = _wholesale.Add("001", 14000m, 15m, 11900m, 19m);
        var link = LinkWholesaler(supplierId, item.VariantId, variant.VariantId, "001");
        link.Edit("001", SupplierCost.From(777m, "USD"), Now.AddHours(1));
        _wholesale.HiddenVariants.Add(item.VariantId);

        var result = await ReadAsync();

        var row = Assert.Single(result.Items);
        Assert.Null(row.UnitCost);
        Assert.Null(row.Currency);
    }

    [Fact]
    public async Task HiddenPricesOrAnInactiveRelationshipLeaveTheCostNull()
    {
        var variant = _catalog.AddToProduct(_productId, "SEG-008");
        var wholesalerId = AddWholesaler("Mayorista Central");
        var externalId = AddExternal("Textiles Andinos");
        var item = _wholesale.Add("001", 14000m, 15m, 11900m, 19m);
        LinkWholesaler(wholesalerId, item.VariantId, variant.VariantId, "001");
        LinkExternal(externalId, variant.VariantId);

        _wholesale.ShowPrices = false;
        var hidden = await ReadAsync();
        _wholesale.ShowPrices = true;
        _wholesale.Forbidden = true;
        var inactive = await ReadAsync();

        foreach (var result in new[] { hidden, inactive })
        {
            // La lectura no falla, el mayorista queda sin costo y los demás proveedores conservan el suyo.
            Assert.Equal(2, result.Items.Count);
            var wholesaler = result.Items.Single(row => row.Supplier.Id == wholesalerId);
            Assert.Equal((null, null), (wholesaler.UnitCost, wholesaler.Currency));
            var external = result.Items.Single(row => row.Supplier.Id == externalId);
            Assert.Equal((12500m, "COP"), (external.UnitCost, external.Currency));
        }
    }

    [Fact]
    public async Task AProductHiddenByOneWholesalerDoesNotHideTheOthersOfThatWholesaler()
    {
        var first = _catalog.AddToProduct(_productId, "SEG-008", "M");
        var second = _catalog.AddToProduct(_productId, "SEG-009", "L");
        var supplierId = AddWholesaler("Mayorista Central");
        var hiddenItem = _wholesale.Add("001", 14000m, 15m, 11900m, 19m);
        var visibleItem = _wholesale.Add("002", 7000m, 15m, 5950m, 19m);
        LinkWholesaler(supplierId, hiddenItem.VariantId, first.VariantId, "001");
        LinkWholesaler(supplierId, visibleItem.VariantId, second.VariantId, "002");
        _wholesale.HiddenVariants.Add(hiddenItem.VariantId);

        var result = await ReadAsync();

        Assert.Null(result.Items.Single(row => row.VariantId == first.VariantId).UnitCost);
        Assert.Equal(5000m, result.Items.Single(row => row.VariantId == second.VariantId).UnitCost);
    }

    [Fact]
    public async Task AnExternalCostAndThatOfAnUnlinkedWholesalerAreTheStoredOnes()
    {
        var variant = _catalog.AddToProduct(_productId, "SEG-008");
        var externalId = AddExternal("Textiles Andinos");
        // Un mayorista que se desvinculó: ya no es de lista, así que manda el costo de su fila.
        var unlinkedId = AddExternal("Mayorista que se fue");
        var withCost = LinkWholesaler(unlinkedId, Guid.CreateVersion7(), variant.VariantId, "OLD-1");
        withCost.Edit("OLD-1", SupplierCost.From(9000m, "COP"), Now.AddHours(1));
        var recentlyUnlinkedId = AddExternal("Otro que se fue");
        LinkWholesaler(recentlyUnlinkedId, Guid.CreateVersion7(), variant.VariantId, "OLD-2");
        LinkExternal(externalId, variant.VariantId, 12500.5m, code: null);

        var result = await ReadAsync();

        Assert.Equal(3, result.Items.Count);
        var external = result.Items.Single(row => row.Supplier.Id == externalId);
        Assert.Equal((12500.5m, "COP", null), (external.UnitCost, external.Currency, external.SupplierCode));
        Assert.False(external.Supplier.IsLinked);
        var unlinked = result.Items.Single(row => row.Supplier.Id == unlinkedId);
        Assert.Equal((9000m, "COP"), (unlinked.UnitCost, unlinked.Currency));
        // Recién desvinculado y sin costo guardado: nulo hasta que alguien lo edite o confirme una orden.
        var recent = result.Items.Single(row => row.Supplier.Id == recentlyUnlinkedId);
        Assert.Equal((null, null), (recent.UnitCost, recent.Currency));
        Assert.Empty(_wholesale.VisiblePriceRequests);
    }

    [Fact]
    public async Task ReceivedQuantityUsesTheLedgerWithInventory()
    {
        var variant = _catalog.AddToProduct(_productId, "SEG-008");
        var withEntries = AddExternal("Con entradas");
        var withoutEntries = AddExternal("Sin entradas");
        LinkExternal(withEntries, variant.VariantId);
        LinkExternal(withoutEntries, variant.VariantId);
        // Las órdenes dicen 10 confirmadas y recibidas, pero lo que entró de verdad fueron 8: el WMS recibe con faltantes.
        _orders.Summaries.Add(new PurchaseSummary(withEntries, variant.VariantId, 10m, Now));
        _orders.Summaries.Add(new PurchaseSummary(withoutEntries, variant.VariantId, 4m, Now));
        _receipts.Received[(withEntries, variant.VariantId)] = 8m;

        var result = await ReadAsync();

        Assert.Equal(8m, result.Items.Single(row => row.Supplier.Id == withEntries).ReceivedQuantity);
        // Con el inventario activo y sin entradas es 0, no lo que dicen las órdenes.
        Assert.Equal(0m, result.Items.Single(row => row.Supplier.Id == withoutEntries).ReceivedQuantity);
    }

    [Fact]
    public async Task ReceivedQuantityUsesTheOrdersWithoutInventory()
    {
        var tracked = _catalog.AddToProduct(_productId, "SEG-008", "M");
        var untracked = _catalog.AddToProduct(_productId, "SEG-009", "L", tracksInventory: false);
        var supplierId = AddExternal("Textiles Andinos");
        LinkExternal(supplierId, tracked.VariantId);
        LinkExternal(supplierId, untracked.VariantId);
        _orders.Summaries.Add(new PurchaseSummary(supplierId, tracked.VariantId, 10m, Now));
        _orders.Summaries.Add(new PurchaseSummary(supplierId, untracked.VariantId, 6m, Now));
        _receipts.Received[(supplierId, tracked.VariantId)] = 8m;
        _receipts.Received[(supplierId, untracked.VariantId)] = 99m;

        // Con el módulo apagado, las dos salen de las órdenes.
        _receipts.WmsOn = false;
        var off = await ReadAsync();
        Assert.Equal(10m, off.Items.Single(row => row.VariantId == tracked.VariantId).ReceivedQuantity);
        Assert.Equal(6m, off.Items.Single(row => row.VariantId == untracked.VariantId).ReceivedQuantity);

        // Con el módulo prendido, el producto que no maneja inventario nunca entra al ledger: sale de las órdenes.
        _receipts.WmsOn = true;
        var on = await ReadAsync();
        Assert.Equal(8m, on.Items.Single(row => row.VariantId == tracked.VariantId).ReceivedQuantity);
        Assert.Equal(6m, on.Items.Single(row => row.VariantId == untracked.VariantId).ReceivedQuantity);
    }

    [Fact]
    public async Task LastPurchasedAtIsTheOrdersAndANeverBoughtOneIsNullWithZero()
    {
        var variant = _catalog.AddToProduct(_productId, "SEG-008");
        var bought = AddExternal("Con compra");
        var never = AddExternal("Sin compra");
        LinkExternal(bought, variant.VariantId);
        LinkExternal(never, variant.VariantId);
        _orders.Summaries.Add(new PurchaseSummary(bought, variant.VariantId, 0m, Now.AddDays(-2)));
        _receipts.WmsOn = false;

        var result = await ReadAsync();

        var row = result.Items.Single(item => item.Supplier.Id == bought);
        Assert.Equal((0m, (DateTimeOffset?)Now.AddDays(-2)), (row.ReceivedQuantity, row.LastPurchasedAt));
        var empty = result.Items.Single(item => item.Supplier.Id == never);
        Assert.Equal((0m, (DateTimeOffset?)null), (empty.ReceivedQuantity, empty.LastPurchasedAt));
    }

    [Fact]
    public async Task RowsComeByVariantPreferredFirstAndThenByName()
    {
        var first = _catalog.AddToProduct(_productId, "SEG-008", "M / Azul");
        var second = _catalog.AddToProduct(_productId, "SEG-009", null);
        var zeta = AddExternal("Zeta");
        var alfa = AddExternal("alfa");
        var beta = AddExternal("Beta");
        // La segunda variante primero en el almacén, para que el orden salga de la posición y no del orden de llegada.
        LinkExternal(beta, second.VariantId);
        LinkExternal(zeta, first.VariantId);
        LinkExternal(alfa, first.VariantId);
        var preferred = LinkExternal(beta, first.VariantId);
        preferred.SetPreferred(true, Now.AddHours(1));

        var result = await ReadAsync();

        Assert.Equal(
            new (string? VariantName, string SupplierName)[]
            {
                ("M / Azul", "Beta"), ("M / Azul", "alfa"), ("M / Azul", "Zeta"), (null, "Beta"),
            },
            result.Items.Select(row => (row.VariantName, row.Supplier.Name)));
        Assert.True(result.Items[0].IsPreferred);
        Assert.All(result.Items.Skip(1), row => Assert.False(row.IsPreferred));
        Assert.Equal(preferred.Version, result.Items[0].Version);
    }

    [Fact]
    public async Task PendingAndOrphanLinksAreNotInTheList()
    {
        var variant = _catalog.AddToProduct(_productId, "SEG-008");
        var supplierId = AddWholesaler("Mayorista Central");
        _links.Seed(SupplierProduct.ForNewProduct(TenantId, supplierId, Guid.CreateVersion7(), "001", "Guante", "G-1", Now));
        // Huérfano: su variante propia ya no es de este producto (borrada o de otro), así que no sale.
        _links.Seed(SupplierProduct.LinkedTo(TenantId, supplierId, Guid.CreateVersion7(), "002", Guid.CreateVersion7(), Now));
        LinkExternal(AddExternal("Textiles Andinos"), variant.VariantId);

        var result = await ReadAsync();

        Assert.Single(result.Items);
    }

    [Fact]
    public async Task AnUnknownProductIsNull()
    {
        Assert.Null(await Reader().ReadAsync(TenantId, Guid.CreateVersion7(), Ct));
    }

    [Fact]
    public async Task AProductWithoutSuppliersIsAnEmptyListAndReadsNothingElse()
    {
        _catalog.AddToProduct(_productId, "SEG-008");

        var result = await ReadAsync();

        Assert.Empty(result.Items);
        Assert.Empty(_orders.SummaryRequests);
        Assert.Empty(_receipts.Requests);
        Assert.Empty(_wholesale.VisiblePriceRequests);
    }

    // Todo por lotes: una lectura de compras, una del ledger y una de precios por mayorista, sin importar cuántos vínculos haya.
    [Fact]
    public async Task EverythingIsReadInBatches()
    {
        var first = _catalog.AddToProduct(_productId, "SEG-008", "M");
        var second = _catalog.AddToProduct(_productId, "SEG-009", "L");
        var tenantA = Guid.CreateVersion7();
        var tenantB = Guid.CreateVersion7();
        var wholesalerA = AddWholesaler("Mayorista A", tenantA);
        var wholesalerB = AddWholesaler("Mayorista B", tenantB);
        var itemA1 = _wholesale.Add("A1", 100m, 0m, 119m, 19m);
        var itemA2 = _wholesale.Add("A2", 100m, 0m, 119m, 19m);
        var itemB1 = _wholesale.Add("B1", 100m, 0m, 119m, 19m);
        LinkWholesaler(wholesalerA, itemA1.VariantId, first.VariantId);
        LinkWholesaler(wholesalerA, itemA2.VariantId, second.VariantId);
        LinkWholesaler(wholesalerB, itemB1.VariantId, first.VariantId);
        LinkExternal(AddExternal("Textiles Andinos"), first.VariantId);
        LinkExternal(AddExternal("Hilos del Sur"), second.VariantId);

        var result = await ReadAsync();

        Assert.Equal(5, result.Items.Count);
        Assert.Equal(1, _suppliers.FindManyCalls);
        Assert.Single(_orders.SummaryRequests);
        Assert.Single(_receipts.Requests);
        // Una llamada por mayorista, con todos sus productos juntos.
        Assert.Equal(2, _wholesale.VisiblePriceRequests.Count);
        var forA = _wholesale.VisiblePriceRequests.Single(request => request.WholesalerTenantId == tenantA);
        Assert.Equal(new[] { itemA1.VariantId, itemA2.VariantId }.Order(), forA.VariantIds.Order());
    }
}
