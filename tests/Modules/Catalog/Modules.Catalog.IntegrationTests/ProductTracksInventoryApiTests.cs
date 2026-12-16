using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Catalog.Application;
using Npgsql;
using Qep.Testing;

namespace Modules.Catalog.IntegrationTests;

/// <summary>
/// Spec 2026-12-15: <c>tracksInventory</c> en el alta, la edición, el detalle y el listado de productos. Ausente es
/// <c>true</c> en el POST y conserva en el PUT; un servicio responde siempre <c>false</c>.
/// </summary>
public sealed class ProductTracksInventoryApiTests(SharedCatalogHost sharedHost) : IClassFixture<SharedCatalogHost>
{
    private string TenantId { get; } = Guid.CreateVersion7().ToString();
    private const string SubjectId = "01900000-0000-7000-8000-0000000000a4";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string ProductsUrl => $"/api/v1/tenants/{TenantId}/catalog/products";

    [Fact]
    public async Task CreateWithoutTheFieldTracksInventory()
    {
        using var client = await ClientAsync();

        var response = await client.PostAsJsonAsync(ProductsUrl, ProductBodies.Create("Vela", "V-1"), Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.True(await TracksInventoryOfAsync(response));
    }

    [Fact]
    public async Task CreateWithoutTrackingRoundTripsToTheDetail()
    {
        using var client = await ClientAsync();
        var body = Body("Vela", "V-1", tracksInventory: false);

        using var post = new HttpRequestMessage(HttpMethod.Post, ProductsUrl) { Content = JsonContent.Create(body) };
        var response = await client.SendAsync(post, Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.False(await TracksInventoryOfAsync(response));
        await ApiEvidence.WriteAsync("Catalogo_producto_crear_sin_inventario_201.json", post, body, response);
        var created = await ReadProductAsync(response);

        using var get = new HttpRequestMessage(HttpMethod.Get, $"{ProductsUrl}/{created.Id}");
        var detail = await client.SendAsync(get, Ct);

        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        Assert.False(await TracksInventoryOfAsync(detail));
        await ApiEvidence.WriteAsync("Catalogo_producto_detalle_maneja_inventario_200.json", get, null, detail);
    }

    [Fact]
    public async Task UpdateWithoutTheFieldKeepsItAndWithTheFieldChangesIt()
    {
        using var client = await ClientAsync();
        var created = await CreateAsync(client, Body("Vela", "V-1", tracksInventory: false));
        var body = ProductBodies.Update(created, "Vela", "V-1");

        using var put = new HttpRequestMessage(HttpMethod.Put, $"{ProductsUrl}/{created.Id}")
        {
            Content = JsonContent.Create(body)
        };
        var response = await client.SendAsync(put, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(await TracksInventoryOfAsync(response));
        await ApiEvidence.WriteAsync("Catalogo_producto_put_sin_campo_conserva_200.json", put, body, response);
        var kept = await ReadProductAsync(response);

        var changed = await client.PutAsJsonAsync(
            $"{ProductsUrl}/{created.Id}", UpdateBody(kept, "V-1", "Physical", tracksInventory: true), Ct);

        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.True(await TracksInventoryOfAsync(changed));
    }

    [Fact]
    public async Task AServiceAlwaysAnswersFalse()
    {
        using var client = await ClientAsync();
        var body = new
        {
            name = "Instalación",
            kind = "Service",
            salesUnit = "Hour",
            tracksInventory = true,
            variants = new[] { ProductBodies.Variant(null, "SRV-1", ProductBodies.UsdPricing()) }
        };

        using var post = new HttpRequestMessage(HttpMethod.Post, ProductsUrl) { Content = JsonContent.Create(body) };
        var response = await client.SendAsync(post, Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.False(await TracksInventoryOfAsync(response));
        await ApiEvidence.WriteAsync("Catalogo_servicio_nunca_maneja_inventario_201.json", post, body, response);

        var physical = await CreateAsync(client, Body("Asesoría", "A-1", tracksInventory: true));
        var turned = await client.PutAsJsonAsync(
            $"{ProductsUrl}/{physical.Id}", UpdateBody(physical, "A-1", "Service", tracksInventory: true), Ct);

        Assert.Equal(HttpStatusCode.OK, turned.StatusCode);
        Assert.False(await TracksInventoryOfAsync(turned));
    }

    [Fact]
    public async Task AServiceSavedByAnOldPodAnswersFalseInTheDetail()
    {
        using var client = await ClientAsync();
        var service = await CreateAsync(client, ServiceBody("Instalación", "SRV-1"));
        await SaveAsAnOldPodWouldAsync(service.Id);

        var detail = await client.GetAsync($"{ProductsUrl}/{service.Id}", Ct);

        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        Assert.False(await TracksInventoryOfAsync(detail));
    }

    [Fact]
    public async Task AServiceSavedByAnOldPodAnswersFalseInTheList()
    {
        using var client = await ClientAsync();
        var service = await CreateAsync(client, ServiceBody("Instalación", "SRV-1"));
        await SaveAsAnOldPodWouldAsync(service.Id);

        var response = await client.GetAsync(ProductsUrl, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var row = Assert.Single(
            document.RootElement.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("id").GetGuid() == service.Id);
        Assert.False(row.GetProperty("tracksInventory").GetBoolean());
    }

    [Fact]
    public async Task ListCarriesTracksInventory()
    {
        using var client = await ClientAsync();
        var tracked = await CreateAsync(client, Body("Vela", "V-1", tracksInventory: true));
        var untracked = await CreateAsync(client, Body("Velón a pedido", "V-2", tracksInventory: false));

        using var get = new HttpRequestMessage(HttpMethod.Get, ProductsUrl);
        var response = await client.SendAsync(get, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var rows = document.RootElement.GetProperty("items").EnumerateArray()
            .ToDictionary(
                row => row.GetProperty("id").GetGuid(),
                row => row.GetProperty("tracksInventory").GetBoolean());
        Assert.True(rows[tracked.Id]);
        Assert.False(rows[untracked.Id]);
        await ApiEvidence.WriteAsync("Catalogo_productos_lista_maneja_inventario_200.json", get, null, response);
    }

    [Fact]
    public async Task ManagingWithoutPermissionIsStillForbidden()
    {
        using var client = await ClientAsync(CatalogPermissions.ProductRead);

        var response = await client.PostAsJsonAsync(ProductsUrl, Body("Vela", "V-1", tracksInventory: false), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private static object Body(string name, string code, bool tracksInventory) =>
        new
        {
            name,
            tracksInventory,
            variants = new[] { ProductBodies.Variant(null, code, ProductBodies.UsdPricing()) }
        };

    private static object ServiceBody(string name, string code) =>
        new
        {
            name,
            kind = "Service",
            salesUnit = "Hour",
            variants = new[] { ProductBodies.Variant(null, code, ProductBodies.UsdPricing()) }
        };

    // Arreglo: un pod viejo no conoce la columna, así que su INSERT toma el default de la base (true).
    private async Task SaveAsAnOldPodWouldAsync(Guid productId)
    {
        await using var connection = new NpgsqlConnection(sharedHost.Database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "UPDATE catalog.products SET tracks_inventory = true WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", productId);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
    }

    private static object UpdateBody(ProductResponse current, string code, string kind, bool tracksInventory) =>
        new
        {
            expectedVersion = current.Version,
            name = current.Name,
            kind,
            tracksInventory,
            variants = new[] { ProductBodies.Variant(current.Only().Id, code, ProductBodies.UsdPricing()) }
        };

    private Task<HttpClient> ClientAsync() =>
        ClientAsync(CatalogPermissions.ProductRead, CatalogPermissions.ProductManage);

    private async Task<HttpClient> ClientAsync(params string[] permissions)
    {
        var factory = await sharedHost.StartTestAsync();
        var client = factory.CreateUntrackedClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", SubjectId);
        client.DefaultRequestHeaders.Add("X-Tenant-Id", TenantId);
        client.DefaultRequestHeaders.Add("X-Permissions", string.Join(',', permissions));
        return client;
    }

    private async Task<ProductResponse> CreateAsync(HttpClient client, object body)
    {
        var response = await client.PostAsJsonAsync(ProductsUrl, body, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await ReadProductAsync(response);
    }

    // Se lee del JSON y no del DTO: el campo viaja siempre, y un DTO llenaría con false uno ausente.
    private static async Task<bool> TracksInventoryOfAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return document.RootElement.GetProperty("tracksInventory").GetBoolean();
    }

    private static async Task<ProductResponse> ReadProductAsync(HttpResponseMessage response)
    {
        var product = await response.Content.ReadFromJsonAsync<ProductResponse>(Ct);
        Assert.NotNull(product);
        return product;
    }
}
