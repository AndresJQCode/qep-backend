using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Catalog.Application;
using Modules.Catalog.Domain;
using Npgsql;
using Qep.Testing;
using static Modules.Catalog.IntegrationTests.ProductImportFiles;
using QepApiFactory = Modules.Catalog.IntegrationTests.CatalogApiFactory;

namespace Modules.Catalog.IntegrationTests;

/// <summary>
/// Spec 903 §3.1: <c>catalog.pricing.changed.v1</c> queda en el outbox, en el mismo guardado, por cada camino que escribe un precio
/// o un impuesto. Cada prueba usa un tenant propio y lee sólo sus filas.
/// </summary>
public sealed class CatalogPricingChangedEventTests(SharedCatalogHost sharedHost) : IClassFixture<SharedCatalogHost>
{
    private const string SubjectId = "01900000-0000-7000-8000-000000000903";

    private static readonly string[] Permissions =
    [
        CatalogPermissions.ProductRead,
        CatalogPermissions.ProductManage,
        CatalogPermissions.PriceListManage,
        CatalogPermissions.TaxRateRead,
        CatalogPermissions.TaxRateManage
    ];

    private string TenantId { get; } = Guid.CreateVersion7().ToString();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string CatalogUrl => $"/api/v1/tenants/{TenantId}/catalog";

    [Fact]
    public async Task UpdatingAPricePublishesTheEvent()
    {
        using var client = await ClientAsync();
        var product = await CreateProductAsync(client, "Vela", "VEL-1", 45_000m);

        await PutProductAsync(client, product, 50_000m);

        Assert.Equal([product.Only().Id], Assert.Single(await EventsAsync())!);
    }

    [Fact]
    public async Task SavingTheProductUnchangedPublishesNothing()
    {
        using var client = await ClientAsync();
        var product = await CreateProductAsync(client, "Vela", "VEL-1", 45_000m, scales: OneScale());

        await PutProductAsync(client, product, 45_000m, scales: OneScale());

        Assert.Empty(await EventsAsync());
    }

    [Fact]
    public async Task ImportingPublishesOnlyTheChangedVariants()
    {
        using var client = await ClientAsync();
        var changed = await CreateProductAsync(client, "Vela", "VEL-1", 45_000m);
        await CreateProductAsync(client, "Tetera", "TET-1", 30_000m);
        var file = Workbook(
            ["Código", "Producto", "Precio base COP"],
            ["VEL-1", "Vela", "50000"],
            ["TET-1", "Tetera", "30000"]);

        var response = await client.PostAsync($"{CatalogUrl}/products/import", Upload(file), Ct);

        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal([changed.Only().Id], Assert.Single(await EventsAsync())!);
    }

    [Fact]
    public async Task CopyingScalesPublishesTheTargets()
    {
        using var client = await ClientAsync();
        var source = await CreateProductAsync(client, "Vela", "VEL-1", 45_000m, scales: OneScale());
        var target = await CreateProductAsync(client, "Tetera", "TET-1", 30_000m);

        var response = await client.PostAsJsonAsync(
            $"{CatalogUrl}/products/price-scales/copy",
            new { sourceVariantId = source.Only().Id, targetVariantIds = new[] { target.Only().Id } },
            Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([target.Only().Id], Assert.Single(await EventsAsync())!);
    }

    // El camino de Shopify y Compras: sin HTTP ni handler del PUT.
    [Fact]
    public async Task AnExternalUpdatePublishesTheVariant()
    {
        var factory = await sharedHost.StartTestAsync();
        var created = await WriteAsync(factory, writer => writer.CreateAsync(External(50_000m), Ct));

        await WriteAsync(factory, writer => writer.UpdateAsync(created.ProductId, External(60_000m), created.VariantIdsByKey, Ct));

        Assert.Equal([created.VariantIdsByKey["1"]], Assert.Single(await EventsAsync())!);
    }

    [Fact]
    public async Task UpdatingTheTaxRatePublishesTheTenant()
    {
        using var client = await ClientAsync();
        var created = await client.PostAsJsonAsync($"{CatalogUrl}/tax-rates", new { name = "IVA", percentage = 19 }, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var rateId = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();

        var response = await client.PutAsJsonAsync($"{CatalogUrl}/tax-rates/{rateId}", new { name = "IVA", percentage = 5 }, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(Assert.Single(await EventsAsync()));
    }

    [Fact]
    public async Task UpdatingTheListOrItsOverridesPublishes()
    {
        using var client = await ClientAsync();
        var product = await CreateProductAsync(client, "Vela", "VEL-1", 45_000m);
        var list = await CreateListAsync(client, "Mayorista", -10m);
        var url = $"{CatalogUrl}/price-lists/{list.Id}";

        var overrides = await SendAsync(client, $"{url}/overrides", list.Version, new
        {
            set = new[] { new { variantId = product.Only().Id, currency = "COP", amount = 40_000m } },
        });
        Assert.Equal(HttpStatusCode.OK, overrides.StatusCode);
        Assert.Equal([product.Only().Id], Assert.Single(await EventsAsync())!);

        var version = (await overrides.Content.ReadFromJsonAsync<PriceListOverridesWriteDto>(Ct))!.Version;
        var updated = await SendAsync(client, url, version, new { name = "Mayorista", adjustmentPercent = -15m, visibility = "AllActive" });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var events = await EventsAsync();
        Assert.Equal(2, events.Count);
        Assert.Single(events, variantIds => variantIds is null);
    }

    [Fact]
    public async Task AssigningTheQuotationsChannelPublishesTheTenant()
    {
        using var client = await ClientAsync();
        var list = await CreateListAsync(client, "Cotizaciones", 5m);

        var response = await client.PutAsJsonAsync(
            $"{CatalogUrl}/channel-prices",
            new { channels = new[] { new { channel = "Quotations", priceListId = (Guid?)list.Id } } },
            Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(Assert.Single(await EventsAsync()));
    }

    [Fact]
    public async Task ARejectedUpdatePublishesNothing()
    {
        using var client = await ClientAsync();
        var product = await CreateProductAsync(client, "Vela", "VEL-1", 45_000m);

        var response = await client.PutAsJsonAsync(
            $"{CatalogUrl}/products/{product.Id}",
            ProductBodies.Update(product.Version + 1, product.Only().Id, "Vela", "VEL-1", ProductBodies.CopPricing(50_000m)),
            Ct);

        Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
        Assert.Empty(await EventsAsync());
    }

    private async Task<HttpClient> ClientAsync()
    {
        var factory = await sharedHost.StartTestAsync();
        var client = factory.CreateUntrackedClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", SubjectId);
        client.DefaultRequestHeaders.Add("X-Tenant-Id", TenantId);
        client.DefaultRequestHeaders.Add("X-Permissions", string.Join(',', Permissions));
        return client;
    }

    private static object[] OneScale() =>
        [new { fromUnit = 1, toUnit = 9, discount = 10m, restriction = "multiple", multiple = 3 }];

    private static object Pricing(decimal cop, object[]? scales) =>
        new { prices = new Dictionary<string, decimal> { ["COP"] = cop }, scales = scales ?? [] };

    private async Task<ProductResponse> CreateProductAsync(
        HttpClient client, string name, string code, decimal cop, object[]? scales = null)
    {
        var response = await client.PostAsJsonAsync(
            $"{CatalogUrl}/products", ProductBodies.Create(name, code, Pricing(cop, scales)), Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<ProductResponse>(Ct))!;
    }

    private async Task PutProductAsync(HttpClient client, ProductResponse current, decimal cop, object[]? scales = null)
    {
        var response = await client.PutAsJsonAsync(
            $"{CatalogUrl}/products/{current.Id}",
            ProductBodies.Update(current, current.Name, current.Only().Code, Pricing(cop, scales)),
            Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private async Task<PriceListDetailDto> CreateListAsync(HttpClient client, string name, decimal adjustmentPercent)
    {
        var response = await client.PostAsJsonAsync(
            $"{CatalogUrl}/price-lists", new { name, adjustmentPercent, visibility = "AllActive" }, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PriceListDetailDto>(Ct))!;
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string url, long version, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, url) { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        return client.SendAsync(request, Ct);
    }

    private ExternalProductDraft External(decimal price) =>
        new(
            Guid.Parse(TenantId),
            Product.ShopifySource,
            "Gorra",
            IsActive: true,
            TaxRateId: null,
            Currency: "COP",
            [],
            [new ExternalVariantDraft("1", "GOR-1", Barcode: null, OptionValues: [], price)],
            Guid.CreateVersion7(),
            new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));

    private static async Task<T> WriteAsync<T>(QepApiFactory factory, Func<IExternalProductWriter, Task<T>> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<IExternalProductWriter>());
    }

    /// <summary>Los <c>variantIds</c> de cada evento del tenant de la prueba; null es «cualquier línea del tenant».</summary>
    private async Task<IReadOnlyList<Guid[]?>> EventsAsync()
    {
        await using var connection = new NpgsqlConnection(sharedHost.Database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT payload::text FROM platform.outbox_messages WHERE event_name = @name AND payload->>'tenantId' = @tenant ORDER BY occurred_at, id",
            connection);
        command.Parameters.AddWithValue("name", CatalogIntegrationEvents.PricingChanged);
        command.Parameters.AddWithValue("tenant", TenantId);

        var events = new List<Guid[]?>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            using var payload = JsonDocument.Parse(reader.GetString(0));
            var ids = payload.RootElement.GetProperty("variantIds");
            events.Add(ids.ValueKind == JsonValueKind.Null ? null : ids.EnumerateArray().Select(id => id.GetGuid()).ToArray());
        }

        return events;
    }
}
