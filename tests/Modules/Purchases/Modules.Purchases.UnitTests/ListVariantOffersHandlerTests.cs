using BuildingBlocks.Application;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// Tarjeta 617, CA-1 y CA-8: <c>GET /purchases/variants/{variantId}/offers</c>. El producto trae el existente con la regla de
/// <c>link-candidates</c>, cada oferta la fecha de la última compra a ese proveedor, y otro tenant o sin permiso es 403.
/// </summary>
public sealed class ListVariantOffersHandlerTests
{
    private static readonly Guid TenantId = PurchaseOrderTestData.TenantId;
    private static readonly DateTimeOffset Now = PurchaseOrderTestData.Now;

    private readonly FakeCatalogLookup _catalog = new();
    private readonly FakeSupplierLookup _suppliers = new();
    private readonly FakeSupplierProductRepository _links = new();
    private readonly FakePurchaseOrderRepository _orders = new();
    private readonly FakeStockReader _stock = new();
    private readonly FakeWholesaleCatalog _wholesale = new() { Currency = "COP" };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FakeExecutionContext Context(Guid? tenantId, string[] permissions) =>
        new(tenantId ?? TenantId, permissions.Length == 0 ? [PurchasesPermissions.OrderManage, VisibleStockReader.StockReadPermission] : permissions);

    private ListVariantOffersHandler Handler(Guid? tenantId = null, params string[] permissions) =>
        new(
            Context(tenantId, permissions),
            _catalog,
            new SupplierOffersReader(_links, _suppliers, new SupplierProductCostReader(_wholesale), new FakeTenantDefaultCurrency()),
            _orders,
            new VisibleStockReader(Context(tenantId, permissions), _stock));

    private PurchasesVariantRef OwnVariant(bool tracksInventory = true) =>
        _catalog.Add("ELE-014", "Cinta aislante negra 20 m", 19m, tracksInventory);

    private Guid External(PurchasesVariantRef variant, string name, decimal cost)
    {
        var id = Guid.CreateVersion7();
        _suppliers.Add(id, name);
        _links.Seed(SupplierProduct.ForExternal(TenantId, id, variant.VariantId, "X-" + name, SupplierCost.From(cost, "COP"), Now));
        return id;
    }

    private Task<VariantOffersDto> RunAsync(Guid variantId, Guid? tenantId = null, params string[] permissions) =>
        Handler(tenantId, permissions).HandleAsync(new ListVariantOffersQuery(TenantId, variantId), Ct);

    [Fact]
    public async Task TheProductAndItsOffersComeTogether()
    {
        var variant = OwnVariant();
        var supplierId = External(variant, "Tornillos y Cia", 3900m);
        _stock.OnHand[variant.VariantId] = 52m;

        var result = await RunAsync(variant.VariantId);

        Assert.Equal(new VariantOfferProductDto(variant.VariantId, "ELE-014", "Cinta aislante negra 20 m", 52m), result.Product);
        var offer = Assert.Single(result.Items);
        Assert.Equal(new VariantOfferSupplierDto(supplierId, "Tornillos y Cia", IsLinked: false), offer.Supplier);
        Assert.Equal(("X-Tornillos y Cia", 3900m, "COP", false), (offer.SupplierCode, offer.UnitCost, offer.Currency, offer.IsPreferred));
    }

    [Fact]
    public async Task AVariantWithoutSuppliersIsAnEmptyList()
    {
        var variant = OwnVariant();

        var result = await RunAsync(variant.VariantId);

        Assert.Empty(result.Items);
        Assert.Equal(variant.VariantId, result.Product.VariantId);
    }

    [Fact]
    public async Task StockIsNullWithoutPermissionModuleOrInventory()
    {
        var tracked = OwnVariant();
        var untracked = _catalog.Add("SRV-001", "Servicio", 0m, tracksInventory: false);
        _stock.OnHand[tracked.VariantId] = 8m;
        _stock.OnHand[untracked.VariantId] = 8m;

        // Sin wms.stock.read, aunque tenga el permiso de gestionar y el módulo encendido.
        var withoutPermission = await RunAsync(tracked.VariantId, null, PurchasesPermissions.OrderManage);
        // Con el módulo wms apagado el puerto no devuelve nada.
        _stock.WmsOn = false;
        var moduleOff = await RunAsync(tracked.VariantId);
        _stock.WmsOn = true;
        // Un producto que no maneja inventario no tiene existente que mostrar.
        var noInventory = await RunAsync(untracked.VariantId);

        Assert.Null(withoutPermission.Product.Stock);
        Assert.Null(moduleOff.Product.Stock);
        Assert.Null(noInventory.Product.Stock);
    }

    [Fact]
    public async Task StockIsZeroWithInventoryAndNoBalance()
    {
        var variant = OwnVariant();

        var result = await RunAsync(variant.VariantId);

        Assert.Equal(0m, result.Product.Stock);
    }

    [Fact]
    public async Task LastPurchasedAtIsTheOneOfThatSupplier()
    {
        var variant = OwnVariant();
        var first = External(variant, "Primero", 3900m);
        var second = External(variant, "Segundo", 4100m);
        var never = External(variant, "Nunca", 4500m);
        _orders.Summaries.Add(new PurchaseSummary(first, variant.VariantId, 10m, Now.AddDays(-3)));
        _orders.Summaries.Add(new PurchaseSummary(second, variant.VariantId, 2m, Now.AddDays(-9)));
        // La compra de otra variante a ese proveedor no cuenta.
        _orders.Summaries.Add(new PurchaseSummary(never, Guid.CreateVersion7(), 2m, Now));

        var result = await RunAsync(variant.VariantId);

        Assert.Equal(
            [(first, (DateTimeOffset?)Now.AddDays(-3)), (second, Now.AddDays(-9)), (never, null)],
            result.Items.Select(offer => (offer.Supplier.Id, offer.LastPurchasedAt)));
        Assert.Single(_orders.SummaryRequests);
    }

    [Fact]
    public async Task AVariantOfAnotherTenantIsProductNotFound()
    {
        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() => RunAsync(Guid.CreateVersion7()));

        Assert.Equal("catalog.product.not_found", error.Code);
    }

    [Fact]
    public async Task OffersNeedOrderManage()
    {
        var variant = OwnVariant();

        var withoutPermission = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => RunAsync(variant.VariantId, null, PurchasesPermissions.OrderRead));
        var otherTenant = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => RunAsync(variant.VariantId, Guid.CreateVersion7()));

        Assert.Equal("authorization.denied", withoutPermission.Code);
        Assert.Equal("authorization.denied", otherTenant.Code);
    }
}
