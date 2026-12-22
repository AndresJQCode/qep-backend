using BuildingBlocks.Application;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// Tarjeta 611, CA-4 y CA-7: los productos propios que se pueden elegir para vincular un producto del mayorista. Sólo marca el
/// código igual y sugiere uno libre; nunca elige por el código.
/// </summary>
public sealed class ListLinkCandidatesHandlerTests
{
    private static readonly Guid TenantId = PurchaseOrderTestData.TenantId;
    private static readonly Guid SupplierId = PurchaseOrderTestData.SupplierId;

    private readonly FakeSupplierLookup _suppliers = new();
    private readonly FakeWholesaleCatalog _wholesale = new();
    private readonly FakeCatalogLookup _catalog = new();
    private readonly FakeSupplierProductRepository _links = new();
    private readonly FakeStockReader _stock = new();

    // El literal de wms.stock.read: Compras no ve el WMS, y Bootstrapper.UnitTests amarra que sea el mismo de WmsPermissions.StockRead.
    private const string WmsStockRead = "wms.stock.read";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ListLinkCandidatesHandlerTests() =>
        _suppliers.Add(SupplierId, "Mayorista Central", linkedTenantId: PurchaseOrderTestData.SupplierTenantId);

    private static FakeExecutionContext Context(Guid? activeTenant, string[] permissions) =>
        new(activeTenant ?? TenantId, permissions.Length == 0 ? [PurchasesPermissions.OrderManage, WmsStockRead] : permissions);

    private ListLinkCandidatesHandler Handler(Guid? activeTenant = null, params string[] permissions) =>
        new(
            Context(activeTenant, permissions),
            _suppliers,
            _wholesale,
            _catalog,
            _links,
            new VisibleStockReader(Context(activeTenant, permissions), _stock),
            new OwnCodeSuggester(_catalog, _links));

    private Task<LinkCandidatesDto> ListAsync(Guid supplierVariantId, string? search = null, Guid? supplierId = null) =>
        Handler().HandleAsync(new ListLinkCandidatesQuery(TenantId, supplierId ?? SupplierId, supplierVariantId, search), Ct);

    [Fact]
    public async Task TheSameCodeIsMarkedAndNeverChosen()
    {
        var wholesale = _wholesale.Add("001", 14000m, 15m, 11900m, 19m);
        var sameCode = _catalog.Add("001", "Interruptor sencillo blanco", 19m);
        var other = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);

        var result = await ListAsync(wholesale.VariantId);

        var marks = result.Items.ToDictionary(item => item.VariantId, item => item.SameCode);
        Assert.Equal(2, marks.Count);
        Assert.True(marks[sameCode.VariantId]);
        Assert.False(marks[other.VariantId]);
        // Con el código en uso, el sugerido es uno libre; nada lo propone como elegido.
        Assert.Equal("001-2", result.SuggestedCode);
    }

    [Fact]
    public async Task TheVariantWithTheSameCodeComesEvenIfTheSearchDoesNotMatchIt()
    {
        var wholesale = _wholesale.Add("001", 14000m, 15m, 11900m, 19m);
        var glove = _catalog.Add("SEG-008", "Guante nitrilo M (par)", 19m);
        var sameCode = _catalog.Add("001", "Interruptor sencillo blanco", 19m);

        var result = await ListAsync(wholesale.VariantId, "guante");

        Assert.Equal([glove.VariantId, sameCode.VariantId], result.Items.Select(item => item.VariantId));
        Assert.Equal([false, true], result.Items.Select(item => item.SameCode));
    }

    [Fact]
    public async Task TheSameCodeIsNotRepeatedWhenTheSearchAlreadyFindsIt()
    {
        var wholesale = _wholesale.Add("001", 14000m, 15m, 11900m, 19m);
        var sameCode = _catalog.Add("001", "Interruptor sencillo blanco", 19m);

        var result = await ListAsync(wholesale.VariantId, "interruptor");

        Assert.Equal(sameCode.VariantId, Assert.Single(result.Items).VariantId);
    }

    [Fact]
    public async Task ACodeThatDiffersOnlyInCaseIsNotTheSameCode()
    {
        var wholesale = _wholesale.Add("abc", 14000m, 15m, 11900m, 19m);
        _catalog.Add("ABC", "Producto en mayúsculas", 19m);

        var result = await ListAsync(wholesale.VariantId);

        Assert.False(Assert.Single(result.Items).SameCode);
        Assert.Equal("abc", result.SuggestedCode);
    }

    [Fact]
    public async Task ThePageHasAtMostTwentyVariantsByName()
    {
        var wholesale = _wholesale.Add("001", 14000m, 15m, 11900m, 19m);
        foreach (var number in Enumerable.Range(1, 25))
        {
            _catalog.Add($"P-{number:00}", $"Producto {number:00}", 19m);
        }

        var result = await ListAsync(wholesale.VariantId);

        Assert.Equal(20, result.Items.Count);
        Assert.Equal("Producto 01", result.Items[0].Name);
        Assert.Equal("Producto 20", result.Items[^1].Name);
    }

    [Fact]
    public async Task StockIsNullWithoutInventoryAndZeroWithoutBalance()
    {
        var wholesale = _wholesale.Add("001", 14000m, 15m, 11900m, 19m);
        var withBalance = _catalog.Add("A-1", "Con saldo", 19m);
        var withoutBalance = _catalog.Add("B-2", "Sin saldo", 19m);
        var untracked = _catalog.Add("C-3", "Servicio", 19m, tracksInventory: false);
        _stock.OnHand[withBalance.VariantId] = 34m;
        _stock.OnHand[untracked.VariantId] = 7m;

        var result = await ListAsync(wholesale.VariantId);

        var stock = result.Items.ToDictionary(item => item.VariantId, item => item.Stock);
        Assert.Equal(34m, stock[withBalance.VariantId]);
        Assert.Equal(0m, stock[withoutBalance.VariantId]);
        Assert.Null(stock[untracked.VariantId]);
    }

    // El existente es del WMS y allá lo protege wms.stock.read: purchases.order.manage sola no lo muestra.
    [Fact]
    public async Task StockIsNullWithoutTheWmsStockReadPermission()
    {
        var wholesale = _wholesale.Add("001", 14000m, 15m, 11900m, 19m);
        var variant = _catalog.Add("A-1", "Con saldo", 19m);
        _stock.OnHand[variant.VariantId] = 34m;

        var result = await Handler(permissions: PurchasesPermissions.OrderManage)
            .HandleAsync(new ListLinkCandidatesQuery(TenantId, SupplierId, wholesale.VariantId, null), Ct);

        Assert.Null(Assert.Single(result.Items).Stock);
    }

    [Fact]
    public async Task StockIsNullWhenTheWmsModuleIsOff()
    {
        var wholesale = _wholesale.Add("001", 14000m, 15m, 11900m, 19m);
        var variant = _catalog.Add("A-1", "Con saldo", 19m);
        _stock.OnHand[variant.VariantId] = 34m;
        _stock.WmsOn = false;

        var result = await ListAsync(wholesale.VariantId);

        Assert.Null(Assert.Single(result.Items).Stock);
    }

    [Fact]
    public async Task SupplierNamesComeFromTheLinks()
    {
        var wholesale = _wholesale.Add("001", 14000m, 15m, 11900m, 19m);
        var shared = _catalog.Add("A-1", "Producto con dos proveedores", 19m);
        var alone = _catalog.Add("B-2", "Producto sin proveedores", 19m);
        var other = Guid.CreateVersion7();
        var another = Guid.CreateVersion7();
        _suppliers.Add(other, "Hilos del Sur");
        _suppliers.Add(another, "Andina");
        _links.Seed(SupplierProduct.LinkedTo(TenantId, SupplierId, Guid.CreateVersion7(), "X", shared.VariantId, PurchaseOrderTestData.Now));
        _links.Seed(SupplierProduct.LinkedTo(TenantId, other, Guid.CreateVersion7(), "Y", shared.VariantId, PurchaseOrderTestData.Now));
        // Dos productos del mismo proveedor hacia la misma variante: el nombre no se repite.
        _links.Seed(SupplierProduct.LinkedTo(TenantId, other, Guid.CreateVersion7(), "Z", shared.VariantId, PurchaseOrderTestData.Now));
        _links.Seed(SupplierProduct.ForNewProduct(TenantId, another, Guid.CreateVersion7(), "W", "Nuevo", "N-1", PurchaseOrderTestData.Now));

        var result = await ListAsync(wholesale.VariantId);

        Assert.Equal(["Hilos del Sur", "Mayorista Central"], result.Items.Single(item => item.VariantId == shared.VariantId).SupplierNames);
        Assert.Empty(result.Items.Single(item => item.VariantId == alone.VariantId).SupplierNames);
    }

    [Fact]
    public async Task TheThumbnailIsTheOneOfTheOwnPhoto()
    {
        var wholesale = _wholesale.Add("001", 14000m, 15m, 11900m, 19m);
        var withPhoto = _catalog.Add("A-1", "Con foto", 19m);
        _catalog.Add("B-2", "Sin foto", 19m);
        _catalog.Images[withPhoto.VariantId] = new PurchasesLineImage("https://cdn.example.co/a.png", "https://cdn.example.co/a-t.webp");

        var result = await ListAsync(wholesale.VariantId);

        var thumbnails = result.Items.ToDictionary(item => item.Name, item => item.ThumbnailUrl);
        Assert.Equal("https://cdn.example.co/a-t.webp", thumbnails["Con foto"]);
        Assert.Null(thumbnails["Sin foto"]);
    }

    [Fact]
    public async Task ItNeedsOrderManageInTheActiveTenant()
    {
        var wholesale = _wholesale.Add("001", 14000m, 15m, 11900m, 19m);
        var query = new ListLinkCandidatesQuery(TenantId, SupplierId, wholesale.VariantId, null);

        var reader = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler(permissions: PurchasesPermissions.OrderRead).HandleAsync(query, Ct));
        var otherTenant = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler(activeTenant: Guid.CreateVersion7()).HandleAsync(query, Ct));

        Assert.Equal("authorization.denied", reader.Code);
        Assert.Equal("authorization.denied", otherTenant.Code);
        Assert.Empty(_catalog.SearchRequests);
    }

    [Fact]
    public async Task ASupplierThatIsNotAWholesalerIs422AndAnUnknownOneIs404()
    {
        var external = Guid.CreateVersion7();
        _suppliers.Add(external, "Textiles del Valle");
        var variantId = Guid.CreateVersion7();

        var notLinked = await Assert.ThrowsAsync<PurchasesDomainException>(() => ListAsync(variantId, supplierId: external));
        var unknown = await Assert.ThrowsAsync<ResourceNotFoundException>(() => ListAsync(variantId, supplierId: Guid.CreateVersion7()));

        Assert.Equal(PurchasesErrorCodes.SupplierNotLinked, notLinked.Code);
        Assert.Equal("suppliers.supplier.not_found", unknown.Code);
    }

    [Fact]
    public async Task AProductTheWholesalerDoesNotShowIs422()
    {
        var error = await Assert.ThrowsAsync<PurchasesDomainException>(() => ListAsync(Guid.CreateVersion7()));

        Assert.Equal(PurchasesErrorCodes.ProductNotVisible, error.Code);
    }
}
