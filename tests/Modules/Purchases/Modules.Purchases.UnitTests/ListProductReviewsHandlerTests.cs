using BuildingBlocks.Application;
using Modules.Purchases.Application;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// Tarjeta 619, CA-1 y CA-7: <c>GET /purchases/product-reviews</c>. La página va ordenada por nombre y el total cuenta todos los
/// productos pendientes; sólo la página se enriquece (proveedores, existente, recibido y códigos sugeridos), por lotes; el existente
/// sigue la regla de <c>VisibleStockReader</c>; otro tenant o sin permiso es 403.
/// </summary>
public sealed class ListProductReviewsHandlerTests
{
    private static readonly Guid TenantId = PurchaseOrderTestData.TenantId;
    private static readonly DateTimeOffset Now = PurchaseOrderTestData.Now;

    private readonly FakeCatalogLookup _catalog = new();
    private readonly FakeSupplierLookup _suppliers = new();
    private readonly FakeSupplierProductRepository _links = new();
    private readonly FakePurchaseOrderRepository _orders = new();
    private readonly FakeStockReader _stock = new();
    private readonly FakeReceiptsReader _receipts = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FakeExecutionContext Context(Guid? tenantId, string[] permissions) =>
        new(
            tenantId ?? TenantId,
            permissions.Length == 0 ? [PurchasesPermissions.OrderRead, VisibleStockReader.StockReadPermission] : permissions);

    private ListProductReviewsHandler Handler(Guid? tenantId = null, params string[] permissions) =>
        new(
            Context(tenantId, permissions),
            new ProductReviewReader(_orders, _catalog),
            _suppliers,
            new VisibleStockReader(Context(tenantId, permissions), _stock),
            new ReceivedQuantityReader(_orders, _receipts),
            new OwnCodeSuggester(_catalog, _links));

    private Task<ProductReviewsResponse> RunAsync(int page = 1, int pageSize = 50, Guid? tenantId = null, params string[] permissions) =>
        Handler(tenantId, permissions).HandleAsync(new ListProductReviewsQuery(TenantId, page, pageSize), Ct);

    private PurchasesVariantRef Pending(string code, string name, Guid supplierId, string supplierCode = "001", bool tracks = true)
    {
        var product = _catalog.Add(code, name, 0m, tracks);
        _orders.UnlinkedSources.Add(new UnlinkedSource(
            product.VariantId, supplierId, Guid.CreateVersion7(), null, false, Now, supplierCode, "Producto de " + code, "COP", 100m));
        return product;
    }

    private Guid Wholesaler(string name)
    {
        var id = Guid.CreateVersion7();
        _suppliers.Add(id, name, linkedTenantId: Guid.CreateVersion7());
        return id;
    }

    [Fact]
    public async Task ThePageIsOrderedByNameAndTheTotalCountsEveryPendingProduct()
    {
        var supplier = Wholesaler("Mayorista Andina");
        Pending("010", "Zeta", supplier);
        var beta = Pending("020", "Beta", supplier);
        Pending("030", "Alpha", supplier);

        var result = await RunAsync(page: 2, pageSize: 1);

        Assert.Equal((3, 2, 1), (result.Total, result.Page, result.PageSize));
        var item = Assert.Single(result.Items);
        Assert.Equal((beta.VariantId, "020", "Beta"), (item.VariantId, item.Code, item.Name));
    }

    [Fact]
    public async Task TheSourcesCarryTheSupplierTheReceivedQuantityAndAFreeSuggestedCode()
    {
        var andina = Wholesaler("Mayorista Andina");
        var central = Wholesaler("Mayorista Central");
        var product = _catalog.Add("001", "Guante nitrilo M", 0m);
        _catalog.Add("001-2", "Otro", 0m);
        var first = new UnlinkedSource(product.VariantId, andina, Guid.CreateVersion7(), null, true, Now, "001", "Guante nitrilo L", "COP", 100m);
        var second = new UnlinkedSource(product.VariantId, central, Guid.CreateVersion7(), null, false, Now.AddDays(1), "001", "Guante nitrilo S", "COP", 90m);
        _orders.UnlinkedSources.AddRange([first, second]);
        _receipts.Received[(andina, product.VariantId)] = 8m;

        var item = Assert.Single((await RunAsync()).Items);

        Assert.Equal(
            [
                new ProductReviewSourceDto(andina, "Mayorista Andina", first.SupplierVariantId, "001", "Guante nitrilo L", 8m, "001-3"),
                new ProductReviewSourceDto(central, "Mayorista Central", second.SupplierVariantId, "001", "Guante nitrilo S", 0m, "001-4"),
            ],
            item.Sources);
    }

    [Fact]
    public async Task StockIsNullWithoutPermissionModuleOrInventory()
    {
        var supplier = Wholesaler("Mayorista Andina");
        var tracked = Pending("001", "A rastreado", supplier);
        Pending("002", "B servicio", supplier, tracks: false);
        _stock.OnHand[tracked.VariantId] = 14m;

        var withAll = (await RunAsync()).Items;
        Assert.Equal([14m, null], withAll.Select(item => item.Stock).ToArray());

        var withoutPermission = (await RunAsync(permissions: PurchasesPermissions.OrderRead)).Items;
        Assert.Equal([null, null], withoutPermission.Select(item => item.Stock).ToArray());

        _stock.WmsOn = false;
        var withoutModule = (await RunAsync()).Items;
        Assert.Equal([null, null], withoutModule.Select(item => item.Stock).ToArray());
    }

    [Fact]
    public async Task WithInventoryAndNoBalanceTheStockIsZero()
    {
        var supplier = Wholesaler("Mayorista Andina");
        Pending("001", "Sin saldo", supplier);

        Assert.Equal(0m, Assert.Single((await RunAsync()).Items).Stock);
    }

    // Una sola lectura de cada cosa y sólo de la página: nunca una por producto ni de los que no se ven.
    // Cuenta lecturas porque es la única forma de probar que no hay un N+1 (mismo precedente: ProductSuppliersReaderTests).
    [Fact]
    public async Task OnlyThePageIsEnrichedAndInBatches()
    {
        var supplier = Wholesaler("Mayorista Andina");
        var other = Wholesaler("Mayorista Central");
        var a = Pending("001", "Alpha", supplier);
        var b = Pending("002", "Beta", other);
        Pending("003", "Zeta", supplier);

        var result = await RunAsync(pageSize: 2);

        Assert.Equal(2, result.Items.Count);
        Assert.Equal(1, _suppliers.FindManyCalls);
        var summaryRequest = Assert.Single(_orders.SummaryRequests);
        Assert.Equal(new[] { a.VariantId, b.VariantId }.Order(), summaryRequest.Order());
        var receiptsRequest = Assert.Single(_receipts.Requests);
        Assert.Equal(new[] { a.VariantId, b.VariantId }.Order(), receiptsRequest.Order());
        // Una consulta de códigos para sugerir, con los candidatos de los dos orígenes de la página.
        Assert.Single(_catalog.ExistingCodeRequests);
    }

    [Fact]
    public async Task ReadingNeedsOrderReadInTheActiveTenant()
    {
        var supplier = Wholesaler("Mayorista Andina");
        Pending("001", "Alpha", supplier);

        await Assert.ThrowsAsync<RequestForbiddenException>(() => RunAsync(tenantId: Guid.CreateVersion7()));
        await Assert.ThrowsAsync<RequestForbiddenException>(() => RunAsync(permissions: PurchasesPermissions.OrderManage));
        Assert.Empty(_orders.UnlinkedSourceRequests);
    }

    [Fact]
    public async Task APageSizeOverTheCapIsCutAndAnEmptyListIsAnEmptyPage()
    {
        var result = await RunAsync(page: 0, pageSize: 100_000);

        Assert.Empty(result.Items);
        Assert.Equal((0, 1, PurchaseOrderPaging.MaxPageSize), (result.Total, result.Page, result.PageSize));
    }

    // Tarjeta 808: esta lista hace Skip en memoria, así que un salto desbordado (negativo) devolvía la primera página.
    [Fact]
    public async Task AHugePageIsEmptyInsteadOfTheFirstOne()
    {
        var supplier = Wholesaler("Mayorista Andina");
        Pending("001", "Alpha", supplier);

        var result = await RunAsync(page: 2147483647, pageSize: 50);

        Assert.Empty(result.Items);
        Assert.Equal((1, 10737418), (result.Total, result.Page));
    }
}
