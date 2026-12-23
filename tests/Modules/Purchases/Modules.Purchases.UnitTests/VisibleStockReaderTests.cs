using Modules.Purchases.Application;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// La regla de quién ve el existente propio (tarjetas 611 y 617), en un solo lugar: sólo con <c>wms.stock.read</c>, el módulo de
/// inventario encendido y un producto que maneja inventario; con inventario y sin saldo, 0.
/// </summary>
public sealed class VisibleStockReaderTests
{
    private static readonly Guid TenantId = PurchaseOrderTestData.TenantId;

    private readonly FakeStockReader _stock = new();
    private readonly FakeCatalogLookup _catalog = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private VisibleStockReader Reader(params string[] permissions) =>
        new(new FakeExecutionContext(TenantId, permissions), _stock);

    [Fact]
    public async Task WithThePermissionATrackedVariantShowsItsBalanceOrZero()
    {
        var withBalance = _catalog.Add("A-1", "Con saldo", 19m);
        var withoutBalance = _catalog.Add("A-2", "Sin saldo", 19m);
        _stock.OnHand[withBalance.VariantId] = 34m;

        var result = await Reader(VisibleStockReader.StockReadPermission)
            .ReadAsync(TenantId, [withBalance, withoutBalance], Ct);

        Assert.Equal(34m, result[withBalance.VariantId]);
        Assert.Equal(0m, result[withoutBalance.VariantId]);
    }

    [Fact]
    public async Task AVariantThatDoesNotTrackInventoryIsNull()
    {
        var untracked = _catalog.Add("A-3", "Servicio", 19m, tracksInventory: false);
        _stock.OnHand[untracked.VariantId] = 7m;

        var result = await Reader(VisibleStockReader.StockReadPermission).ReadAsync(TenantId, [untracked], Ct);

        Assert.Null(result[untracked.VariantId]);
    }

    [Fact]
    public async Task WithoutThePermissionEveryVariantIsNull()
    {
        var variant = _catalog.Add("A-4", "Con saldo", 19m);
        _stock.OnHand[variant.VariantId] = 34m;

        var result = await Reader().ReadAsync(TenantId, [variant], Ct);

        Assert.Null(result[variant.VariantId]);
    }

    [Fact]
    public async Task WithTheWmsModuleOffEveryVariantIsNull()
    {
        var variant = _catalog.Add("A-5", "Con saldo", 19m);
        _stock.WmsOn = false;

        var result = await Reader(VisibleStockReader.StockReadPermission).ReadAsync(TenantId, [variant], Ct);

        Assert.Null(result[variant.VariantId]);
    }
}
