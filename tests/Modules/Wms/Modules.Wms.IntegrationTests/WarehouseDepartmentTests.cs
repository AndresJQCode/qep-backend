using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>G-3: la bodega trae el departamento de su ciudad para que el formulario preseleccione el selector de municipio.</summary>
public sealed class WarehouseDepartmentTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonElement> ListedAsync(HttpClient client, string code)
    {
        var response = await client.GetAsync($"{WmsUrl()}/warehouses", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await BodyAsync(response));
        return document.RootElement.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("code").GetString() == code).Clone();
    }

    [Fact]
    public async Task TheListAndTheCreateCarryTheDepartmentOfTheCity()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        var cityId = await AnyCityIdAsync(factory);
        var created = await client.PostAsJsonAsync($"{WmsUrl()}/warehouses", new { code = "BOG", name = "Bogotá", cityId }, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var createdBody = JsonDocument.Parse(await BodyAsync(created));

        var listed = await ListedAsync(client, "BOG");

        foreach (var warehouse in new[] { createdBody.RootElement, listed })
        {
            Assert.NotEqual(Guid.Empty, warehouse.GetProperty("departmentId").GetGuid());
            Assert.False(string.IsNullOrWhiteSpace(warehouse.GetProperty("departmentName").GetString()));
        }
    }

    [Fact]
    public async Task AWarehouseWithoutCityHasNoDepartment()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        await client.PostAsJsonAsync($"{WmsUrl()}/warehouses", new { code = "BOG", name = "Bogotá" }, Ct);

        var listed = await ListedAsync(client, "BOG");

        Assert.Equal(JsonValueKind.Null, listed.GetProperty("departmentId").ValueKind);
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("departmentName").ValueKind);
    }
}
