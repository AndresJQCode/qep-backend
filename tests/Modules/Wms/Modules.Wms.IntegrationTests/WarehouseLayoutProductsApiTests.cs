using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.LayoutTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>Spec 2026-12-07: <c>GET …/layout/products</c> por HTTP contra el catálogo real. La lista trae las variantes que el plano puede
/// resaltar, con la búsqueda y el orden de <c>/wms/variants</c>.</summary>
public sealed class WarehouseLayoutProductsApiTests
{
    private const string Barcode = "7709999000011";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Stocked(Plan Plan, Guid Camiseta, Guid Arroz);

    private static string ProductsUrl(Guid warehouseId, string query = "") =>
        $"{WmsUrl()}/warehouses/{warehouseId}/layout/products{query}";

    /// <summary>La «Camiseta» (con código de barras) en dos bins de la estantería y el «Arroz» (sin él) en un tercero.</summary>
    private static async Task<Stocked> ArrangeStockedAsync(PostgreSqlContainer database, QepApiFactory factory)
    {
        var plan = await ArrangePlanAsync(database, factory);
        var camiseta = await CreateVariantAsync(factory, "CAM-1", Barcode, [12], name: "Camiseta");
        var arroz = await CreateVariantAsync(factory, "ARR-1", null, [12], name: "Arroz");
        await StockAsync(factory, plan.Setup, plan.Bin1A, 4, variant: camiseta);
        await StockAsync(factory, plan.Setup, plan.Bin1B, 3, variant: camiseta);
        await StockAsync(factory, plan.Setup, plan.Bin2A, 2, variant: arroz);
        return new Stocked(plan, camiseta, arroz);
    }

    private static async Task<LayoutProductPageDto> ListAsync(HttpClient client, Guid warehouseId, string query = "")
    {
        var response = await client.GetAsync(ProductsUrl(warehouseId, query), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{query}: {response.StatusCode} {await BodyAsync(response)}");
        return (await response.Content.ReadFromJsonAsync<LayoutProductPageDto>(Ct))!;
    }

    [Fact]
    public async Task OnlyTheVariantsOfTheDrawableBinsAreListedOnceInCatalogOrder()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeStockedAsync(database, factory);
        var manager = s.Plan.Setup.Manager;
        var warehouse = s.Plan.Setup.WarehouseId;
        // Un bin sin elemento propio ni de ancestro: tiene existencias pero no está en el plano. La variante de ArrangeAsync no tiene saldo.
        var offPlanZone = await CreateLocationAsync(manager, warehouse, null, "ZB", "Zone");
        var offPlanBin = await CreateLocationAsync(manager, warehouse, offPlanZone, "ZB-01", "Bin", stores: true);
        var offPlan = await CreateVariantAsync(factory, "FUE-1", null, [12], name: "Fuera del plano");
        await StockAsync(factory, s.Plan.Setup, offPlanBin, 5, variant: offPlan);

        var page = await ListAsync(manager, warehouse);

        var catalog = (await manager.GetFromJsonAsync<WmsVariantPageDto>($"{WmsUrl()}/variants", Ct))!.Items
            .ToDictionary(item => item.VariantId);
        Assert.Equal(2, page.TotalCount);
        Assert.Equal((1, WmsPaging.DefaultPageSize), (page.Page, page.PageSize));
        Assert.Equal(
            [
                new LayoutProductDto(s.Arroz, "Arroz", catalog[s.Arroz].VariantName, "ARR-1", null),
                new LayoutProductDto(s.Camiseta, "Camiseta", catalog[s.Camiseta].VariantName, "CAM-1", Barcode),
            ],
            page.Items);
    }

    [Fact]
    public async Task AnInactiveVariantOrProductWithStockIsStillListed()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeStockedAsync(database, factory);
        await ExecuteAsync(database, "UPDATE catalog.product_variants SET is_active = false WHERE id = @id", ("id", s.Camiseta));
        await ExecuteAsync(database, "UPDATE catalog.products SET is_active = false WHERE id = @id", ("id", s.Arroz));

        var page = await ListAsync(s.Plan.Setup.Manager, s.Plan.Setup.WarehouseId);

        Assert.Equal(2, page.TotalCount);
        Assert.Equal([s.Arroz, s.Camiseta], page.Items.Select(item => item.VariantId));
    }

    [Fact]
    public async Task AVariantWhoseStockLeftTheWarehouseIsNoLongerListed()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeStockedAsync(database, factory);
        var setup = s.Plan.Setup;
        await PostAsync(factory, Batch(setup, Entry(
            setup, s.Plan.Bin2A, StockStatus.Available, setup.Adjustment, StockStatus.Available, 2, variant: s.Arroz)));

        var page = await ListAsync(setup.Manager, setup.WarehouseId);

        Assert.Equal(1, page.TotalCount);
        Assert.Equal([s.Camiseta], page.Items.Select(item => item.VariantId));
    }

    [Fact]
    public async Task TheSearchFindsByProductNameCodeAndExactBarcodeOnlyAmongTheWarehouseVariants()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeStockedAsync(database, factory);
        var manager = s.Plan.Setup.Manager;
        var warehouse = s.Plan.Setup.WarehouseId;
        // Coincide por nombre y código, pero no está en la bodega.
        await CreateVariantAsync(factory, "CAM-2", null, [12], name: "Camiseta Polo");

        var byName = await ListAsync(manager, warehouse, "?search=%20mise%20");
        var byCode = await ListAsync(manager, warehouse, "?search=cam-");
        var byBarcode = await ListAsync(manager, warehouse, $"?search={Barcode}");
        var byPartialBarcode = await ListAsync(manager, warehouse, "?search=770999");
        var blank = await ListAsync(manager, warehouse, "?search=%20%20");

        foreach (var found in new[] { byName, byCode, byBarcode })
        {
            Assert.Equal(1, found.TotalCount);
            Assert.Equal([s.Camiseta], found.Items.Select(item => item.VariantId));
        }

        Assert.Equal(0, byPartialBarcode.TotalCount);
        Assert.Empty(byPartialBarcode.Items);
        Assert.Equal([s.Arroz, s.Camiseta], blank.Items.Select(item => item.VariantId));
    }

    [Fact]
    public async Task ThePageSplitsTheListAndTheTotalCountsEveryMatch()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeStockedAsync(database, factory);
        var manager = s.Plan.Setup.Manager;
        var warehouse = s.Plan.Setup.WarehouseId;

        var second = await ListAsync(manager, warehouse, "?page=2&pageSize=1");
        var huge = await ListAsync(manager, warehouse, "?page=0&pageSize=5000");

        Assert.Equal((2, 1, 2), (second.Page, second.PageSize, second.TotalCount));
        Assert.Equal([s.Camiseta], second.Items.Select(item => item.VariantId));
        Assert.Equal((1, WmsPaging.MaxPageSize, 2), (huge.Page, huge.PageSize, huge.TotalCount));
        Assert.Equal([s.Arroz, s.Camiseta], huge.Items.Select(item => item.VariantId));
    }

    [Fact]
    public async Task AWarehouseWithoutStockAnswersAnEmptyPage()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var p = await ArrangePlanAsync(database, factory);

        var page = await ListAsync(p.Setup.Manager, p.Setup.WarehouseId);

        Assert.Empty(page.Items);
        Assert.Equal(0, page.TotalCount);
    }

    [Fact]
    public async Task ALongSearchIs422OnSearch()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var p = await ArrangePlanAsync(database, factory);

        var response = await p.Setup.Manager.GetAsync(
            ProductsUrl(p.Setup.WarehouseId, $"?search={new string('a', 101)}"), Ct);

        var body = await BodyAsync(response);
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, body);
        using var document = JsonDocument.Parse(body);
        Assert.Equal("validation.failed", document.RootElement.GetProperty("code").GetString());
        Assert.True(document.RootElement.GetProperty("errors").TryGetProperty("Search", out var _errors), body);
    }

    [Fact]
    public async Task AStrangerWarehouseIsForbiddenAndOnlyTheStockReaderCanList()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeStockedAsync(database, factory);
        using var documentReader = CreateReader(factory);
        using var stockReader = CreateClient(factory, SubjectId, TenantId, WmsPermissions.StockRead);

        var stranger = await s.Plan.Setup.Manager.GetAsync(ProductsUrl(Guid.NewGuid()), Ct);
        var withoutPermission = await documentReader.GetAsync(ProductsUrl(s.Plan.Setup.WarehouseId), Ct);
        var allowed = await ListAsync(stockReader, s.Plan.Setup.WarehouseId);

        Assert.Equal(HttpStatusCode.Forbidden, stranger.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(stranger));
        Assert.Equal(HttpStatusCode.Forbidden, withoutPermission.StatusCode);
        Assert.Equal(2, allowed.TotalCount);
    }
}
