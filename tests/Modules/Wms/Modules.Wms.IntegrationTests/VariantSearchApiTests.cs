using System.Net;
using System.Net.Http.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>G-2 (<c>GET /wms/variants</c>) y G-1 (<c>GET /variant-profiles/list</c>) contra el catálogo real: nombre, código, código de
/// barras exacto, inactivas, paginación por variante y permisos.</summary>
public sealed class VariantSearchApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Catalog(Guid Cafe, Guid Te, Guid Azucar, Guid InactiveVariant, Guid InactiveProduct, HttpClient Manager);

    private static async Task<Catalog> ArrangeCatalogAsync(Testcontainers.PostgreSql.PostgreSqlContainer database, QepApiFactory factory)
    {
        var cafe = await CreateVariantAsync(factory, "CAF-1", "7701234567890", [12], name: "Café Molido");
        var te = await CreateVariantAsync(factory, "TE_1", null, [12], name: "Té Verde");
        var azucar = await CreateVariantAsync(factory, "AZU-1", null, [12], name: "Azúcar");
        var inactiveVariant = await CreateVariantAsync(factory, "SAL-1", null, [12], name: "Sal Vieja");
        var inactiveProduct = await CreateVariantAsync(factory, "HAR-1", null, [12], name: "Harina Vieja");
        await ExecuteAsync(database, "UPDATE catalog.product_variants SET is_active = false WHERE id = @id", ("id", inactiveVariant));
        await ExecuteAsync(database, "UPDATE catalog.products SET is_active = false WHERE id = @id", ("id", inactiveProduct));
        return new Catalog(cafe, te, azucar, inactiveVariant, inactiveProduct, CreateManager(factory));
    }

    private static async Task<WmsVariantPageDto> SearchAsync(HttpClient client, string query)
    {
        var response = await client.GetAsync($"{WmsUrl()}/variants{query}", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<WmsVariantPageDto>(Ct))!;
    }

    [Fact]
    public async Task SearchFindsByProductNameVariantCodeAndExactBarcodeAndSkipsInactiveOnes()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var c = await ArrangeCatalogAsync(database, factory);

        var all = await SearchAsync(c.Manager, string.Empty);
        var byName = await SearchAsync(c.Manager, "?search=caf%C3%A9");
        var byCode = await SearchAsync(c.Manager, "?search=azu");
        var byBarcode = await SearchAsync(c.Manager, "?search=7701234567890");
        var byPartialBarcode = await SearchAsync(c.Manager, "?search=770123");
        var literalUnderscore = await SearchAsync(c.Manager, "?search=E_1");
        var literalPercent = await SearchAsync(c.Manager, "?search=%25");

        Assert.Equal(3, all.TotalCount);
        Assert.Equal(["AZU-1", "CAF-1", "TE_1"], all.Items.Select(item => item.Code));
        Assert.Equal("UND", all.Items[0].BaseUom);
        Assert.Equal([c.Cafe], byName.Items.Select(item => item.VariantId));
        Assert.Equal([c.Azucar], byCode.Items.Select(item => item.VariantId));
        var barcodeHit = Assert.Single(byBarcode.Items);
        Assert.Equal(("CAF-1", "7701234567890"), (barcodeHit.Code, barcodeHit.Barcode));
        Assert.Empty(byPartialBarcode.Items);
        Assert.Equal([c.Te], literalUnderscore.Items.Select(item => item.VariantId));
        Assert.Empty(literalPercent.Items);
    }

    [Fact]
    public async Task SearchPaginatesByVariant()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var c = await ArrangeCatalogAsync(database, factory);

        var second = await SearchAsync(c.Manager, "?page=2&pageSize=2");

        Assert.Equal((2, 2, 3), (second.Page, second.PageSize, second.TotalCount));
        Assert.Equal([c.Te], second.Items.Select(item => item.VariantId));
    }

    [Fact]
    public async Task SearchNeedsDocumentReadAndRejectsALongTerm()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var c = await ArrangeCatalogAsync(database, factory);
        using var withoutPermission = CreateClient(factory, SubjectId, TenantId, "catalog.product.manage");

        var forbidden = await withoutPermission.GetAsync($"{WmsUrl()}/variants", Ct);
        var tooLong = await c.Manager.GetAsync($"{WmsUrl()}/variants?search={new string('a', 101)}", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooLong.StatusCode);
    }

    [Fact]
    public async Task ProfilesListEveryVariantWithItsSavedProfileOrTheDefault()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var c = await ArrangeCatalogAsync(database, factory);
        await SetTrackingAsync(c.Manager, c.Cafe, "None");

        var response = await c.Manager.GetAsync($"{WmsUrl()}/variant-profiles/list?pageSize=100", Ct);
        var page = (await response.Content.ReadFromJsonAsync<VariantProfilePageDto>(Ct))!;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // Las cinco, también la variante y el producto dados de baja.
        Assert.Equal(5, page.TotalCount);
        Assert.Equal(["AZU-1", "CAF-1", "HAR-1", "SAL-1", "TE_1"], page.Items.Select(item => item.VariantCode).Order());
        var saved = page.Items.Single(item => item.VariantId == c.Cafe);
        Assert.True(saved.Version > 0);
        Assert.All(page.Items.Where(item => item.VariantId != c.Cafe), item => Assert.Equal(0, item.Version));
        Assert.All(page.Items, item => Assert.False(item.HasStock));

        var filtered = await c.Manager.GetFromJsonAsync<VariantProfilePageDto>($"{WmsUrl()}/variant-profiles/list?search=vieja", Ct);
        Assert.Equal(["HAR-1", "SAL-1"], filtered!.Items.Select(item => item.VariantCode).Order());
    }

    [Fact]
    public async Task TheBatchRouteStillAnswers422WithoutIds()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);

        var response = await manager.GetAsync($"{WmsUrl()}/variant-profiles", Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }
}
