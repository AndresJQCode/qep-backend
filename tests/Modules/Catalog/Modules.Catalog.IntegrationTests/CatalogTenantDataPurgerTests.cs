using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Catalog.Application;
using Npgsql;
using Qep.Testing;
using QepApiFactory = Modules.Catalog.IntegrationTests.CatalogApiFactory;

namespace Modules.Catalog.IntegrationTests;

/// <summary>
/// Spec 2026-12-09 §2.3: el purgador de Catalog deja sin filas toda tabla suya de la empresa que se elimina y no toca las de la
/// otra. Se siembra por las rutas del módulo y se mira la base, que es donde queda el efecto.
/// </summary>
public sealed class CatalogTenantDataPurgerTests(SharedCatalogHost sharedHost) : IClassFixture<SharedCatalogHost>
{
    private const string SubjectId = "01900000-0000-7000-8000-0000000000f1";

    private static readonly string[] ManagePermissions =
    [
        CatalogPermissions.ProductRead, CatalogPermissions.ProductManage, CatalogPermissions.TaxRateRead,
        CatalogPermissions.TaxRateManage, CatalogPermissions.PriceListManage,
    ];

    private static readonly string[] SizeValues = ["S", "M"];

    private Guid TenantId { get; } = Guid.CreateVersion7();

    private Guid WitnessTenantId { get; } = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ThePurgeLeavesNoCatalogRowOfTheTenantAndKeepsTheOtherOne()
    {
        var factory = await sharedHost.StartTestAsync();
        await SeedAsync(factory, TenantId);
        await SeedAsync(factory, WitnessTenantId);
        using var scope = factory.Services.CreateScope();
        var purger = PurgerOf(scope);
        var witnessBefore = await RowsAsync(purger, WitnessTenantId);
        var before = await RowsAsync(purger, TenantId);
        // Lo que el sembrado deja: sin esto la prueba afirmaría ceros sobre tablas que nunca tuvieron filas.
        foreach (var seeded in new[]
                 {
                     "channel_price_lists", "option_definitions", "price_lists", "product_categories", "product_price_changes",
                     "product_price_scales", "product_variants", "products", "tax_rates",
                 })
        {
            Assert.True(before[seeded] > 0, $"{seeded} was not seeded");
        }

        var purged = await purger.PurgeAsync(TenantId, Ct);

        Assert.True(purged > 0);
        Assert.All(await RowsAsync(purger, TenantId), row => Assert.Equal(0, row.Value));
        Assert.Equal(witnessBefore, await RowsAsync(purger, WitnessTenantId));
        Assert.Equal(0, await purger.PurgeAsync(TenantId, Ct));
    }

    [Fact]
    public async Task TheCountIsTheTenantProducts()
    {
        var factory = await sharedHost.StartTestAsync();
        using var client = Client(factory, TenantId);
        await CreateProductAsync(client, TenantId, "CNT-1");
        await CreateProductAsync(client, TenantId, "CNT-2");
        using var witness = Client(factory, WitnessTenantId);
        await CreateProductAsync(witness, WitnessTenantId, "CNT-3");
        using var scope = factory.Services.CreateScope();

        var counts = await PurgerOf(scope).CountAsync(TenantId, Ct);

        Assert.Equal(TenantDataCounts.Zero with { Products = 2 }, counts);
    }

    private static ITenantDataPurger PurgerOf(IServiceScope scope) =>
        scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == "catalog");

    /// <summary>Un producto con variante, escala y cambio de precio, en una categoría con subcategoría y con impuesto; una lista
    /// de precios asignada a un canal; y una opción de la biblioteca.</summary>
    private static async Task SeedAsync(QepApiFactory factory, Guid tenantId)
    {
        using var client = Client(factory, tenantId);
        var url = $"/api/v1/tenants/{tenantId}/catalog";

        var parent = await ReadAsync(await client.PostAsJsonAsync($"{url}/categories", new { name = "Bebidas" }, Ct));
        var child = await ReadAsync(await client.PostAsJsonAsync(
            $"{url}/categories", new { name = "Gaseosas", parentId = parent.GetProperty("id").GetGuid() }, Ct));
        var tax = await ReadAsync(await client.PostAsJsonAsync($"{url}/tax-rates", new { name = "IVA", percentage = 19 }, Ct));
        var priceList = await ReadAsync(await client.PostAsJsonAsync(
            $"{url}/price-lists", new { name = "Tienda", adjustmentPercent = 5m, visibility = "AllActive" }, Ct));
        (await client.PutAsJsonAsync(
            $"{url}/channel-prices",
            new { channels = new[] { new { channel = "Store", priceListId = (Guid?)priceList.GetProperty("id").GetGuid() } } },
            Ct)).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync($"{url}/options", new { name = "Talla", values = SizeValues }, Ct))
            .EnsureSuccessStatusCode();

        var scales = new object[]
        {
            new { fromUnit = 1, toUnit = 9, discount = 10m, restriction = "multiple", multiple = 3 },
        };
        var created = await ReadAsync(await client.PostAsJsonAsync(
            $"{url}/products",
            ProductBodies.Create(
                "Vela", "VS-1", new { prices = new Dictionary<string, decimal> { ["USD"] = 10m }, scales },
                taxRateId: tax.GetProperty("id").GetGuid(), categoryId: child.GetProperty("id").GetGuid()),
            Ct));

        // Subir el precio deja una fila en product_price_changes.
        (await client.PutAsJsonAsync(
            $"{url}/products/{created.GetProperty("id").GetGuid()}",
            ProductBodies.Update(
                created.GetProperty("version").GetInt64(),
                created.GetProperty("variants")[0].GetProperty("id").GetGuid(),
                "Vela",
                "VS-1",
                new { prices = new Dictionary<string, decimal> { ["USD"] = 12m }, scales },
                taxRateId: tax.GetProperty("id").GetGuid(),
                categoryId: child.GetProperty("id").GetGuid()),
            Ct)).EnsureSuccessStatusCode();
    }

    private static async Task CreateProductAsync(HttpClient client, Guid tenantId, string code) =>
        (await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/products", ProductBodies.Create("Producto " + code, code), Ct))
        .EnsureSuccessStatusCode();

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private static HttpClient Client(QepApiFactory factory, Guid tenantId)
    {
        var client = factory.CreateUntrackedClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", SubjectId);
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId.ToString());
        client.DefaultRequestHeaders.Add("X-Permissions", string.Join(',', ManagePermissions));
        return client;
    }

    private async Task<Dictionary<string, long>> RowsAsync(ITenantDataPurger purger, Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(sharedHost.Database.GetConnectionString());
        await connection.OpenAsync(Ct);
        var rows = new Dictionary<string, long>();
        foreach (var table in purger.Tables)
        {
            // El nombre sale de la lista del propio purgador, nunca de una entrada.
            await using var command = new NpgsqlCommand(
                $"SELECT count(*) FROM {table.Schema}.{table.Table} WHERE {table.Column} = @tenant", connection);
            command.Parameters.AddWithValue("tenant", tenantId);
            rows[table.Table] = (long)(await command.ExecuteScalarAsync(Ct))!;
        }

        return rows;
    }
}
