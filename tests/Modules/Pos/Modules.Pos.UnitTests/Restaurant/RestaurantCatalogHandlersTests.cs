using BuildingBlocks.Application;
using FluentValidation;
using Modules.Pos.Application;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain;

namespace Modules.Pos.UnitTests.Restaurant;

/// <summary>Spec 907: los productos y categorías del mesero, que no vende en caja.</summary>
public sealed class RestaurantCatalogHandlersTests
{
    private readonly RestaurantWorld _world = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SearchRestaurantProductsHandler Search(params string[] permissions) =>
        new(_world.Products, _world.DefaultCurrency, _world.Context(permissions), new SearchPosProductsValidator());

    private ListRestaurantCategoriesHandler List(params string[] permissions) =>
        new(_world.Categories, _world.Context(permissions));

    private Task<PosPage<PosCatalogProductResponse>> SearchAsync(int pageSize = 40, string? search = null) =>
        Search(RestaurantPermissions.TableServe)
            .HandleAsync(new SearchRestaurantProductsQuery(_world.TenantId, search, 1, pageSize, null), Ct);

    [Fact]
    public async Task AWaiterSearchesProductsWithoutTheSalePermission()
    {
        _world.Products.Add("HAM-1", "Hamburguesa", 18_500m, 8, tenantId: _world.TenantId);
        _world.Products.Add("LIM-1", "Limonada", 6_000m, 8, tenantId: _world.TenantId);

        var page = await SearchAsync(search: "  hambur ");

        Assert.Equal((1, 40, 1), (page.Page, page.PageSize, page.Total));
        var variant = Assert.Single(Assert.Single(page.Items).Variants);
        Assert.Equal(("Hamburguesa", 18_500m, 8, true), (variant.Name, variant.UnitPrice, variant.TaxPercentage, variant.Sellable));
    }

    [Fact]
    public async Task ProductsUseTheTenantCurrencyEvenWithAnOpenRegister()
    {
        _world.Products.Add(
            "HAM-1", "Hamburguesa", null, 8, tenantId: _world.TenantId,
            prices: new Dictionary<string, decimal> { ["COP"] = 18_500m, ["EUR"] = 5m });
        var sessions = new InMemoryCashSessionRepository();
        sessions.Add(PosFixtures.OpenSession(currency: "EUR", chargesVat: false, cashier: new MemberId(_world.WaiterId)));

        var page = await SearchAsync();

        var variant = Assert.Single(Assert.Single(page.Items).Variants);
        Assert.Equal((18_500m, 8), (variant.UnitPrice, variant.TaxPercentage));
    }

    [Fact]
    public async Task TheSearchLimitsAreThoseOfThePos() =>
        await Assert.ThrowsAsync<ValidationException>(() => SearchAsync(pageSize: 61));

    [Fact]
    public async Task CategoriesKeepTheirCounts()
    {
        var drinks = new PosCategoryRef(Guid.CreateVersion7(), "Bebidas", null, 7, 1);
        _world.Categories.Categories.Add((_world.TenantId, drinks));
        _world.Categories.Totals[_world.TenantId] = 9;

        var response = await List(RestaurantPermissions.TableServe)
            .HandleAsync(new ListRestaurantCategoriesQuery(_world.TenantId), Ct);

        Assert.Equal([new PosCategoryResponse(drinks.Id, "Bebidas", null, 7, 1)], response.Items);
        Assert.Equal(9, response.Total);
    }

    [Fact]
    public async Task WithoutServePermissionBothAreForbidden()
    {
        await Assert.ThrowsAsync<RequestForbiddenException>(() => Search(PosPermissions.SaleCreate)
            .HandleAsync(new SearchRestaurantProductsQuery(_world.TenantId, null, 1, 40, null), Ct));
        await Assert.ThrowsAsync<RequestForbiddenException>(() => List(PosPermissions.SaleCreate)
            .HandleAsync(new ListRestaurantCategoriesQuery(_world.TenantId), Ct));
    }
}
