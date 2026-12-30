using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>Tarjeta 947: los cuerpos de un pedido que antes respondían 500 y los topes de su edición, por HTTP. Los cuerpos se
/// arman anónimos porque llevan lo que los DTO no dejan escribir.</summary>
public sealed class OrderRequestLimitsApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string OrdersUrl(Guid tenantId) => $"/api/v1/tenants/{tenantId}/orders";

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<HttpResponseMessage> PutAsync(HttpClient client, string url, object body, long version)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, url) { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        return await client.SendAsync(request, Ct);
    }

    // El validador corre antes de cargar el pedido: un id suelto y la versión 1 alcanzan.
    private static Task<HttpResponseMessage> SendAsync(HttpClient client, Guid tenantId, string route, object body)
    {
        var order = $"{OrdersUrl(tenantId)}/{Guid.CreateVersion7()}";
        return route switch
        {
            "put" => PutAsync(client, order, body, 1),
            "preview" => client.PostAsJsonAsync($"{order}/preview", body, Ct),
            "create" => client.PostAsJsonAsync(OrdersUrl(tenantId), body, Ct),
            "create-preview" => client.PostAsJsonAsync($"{OrdersUrl(tenantId)}/preview", body, Ct),
            "add-items" => client.PostAsJsonAsync($"{order}/items", body, Ct),
            _ => throw new ArgumentOutOfRangeException(nameof(route), route, null),
        };
    }

    private static void AssertFailsOn(JsonElement problem, string key)
    {
        Assert.Equal("validation.failed", problem.GetProperty("code").GetString());
        Assert.True(problem.GetProperty("errors").TryGetProperty(key, out var _), problem.ToString());
    }

    private static object Line(Guid? variantId = null) => new { variantId = variantId ?? Guid.CreateVersion7(), quantity = 1m };

    private static object Body(object?[] items, object?[]? gifts = null, string? notes = null) => new
    {
        clientId = Guid.CreateVersion7(),
        items,
        gifts,
        notes,
        paymentProofs = Array.Empty<object>(),
    };

    [Theory]
    [InlineData("put", "items")]
    [InlineData("put", "gifts")]
    [InlineData("preview", "items")]
    [InlineData("preview", "gifts")]
    [InlineData("create", "items")]
    [InlineData("create", "gifts")]
    [InlineData("create-preview", "items")]
    [InlineData("create-preview", "gifts")]
    [InlineData("add-items", "toAdd")]
    public async Task ANullLineIs422AtItsPosition(string route, string list)
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var body = list switch
        {
            "items" => Body([null]),
            "gifts" => Body([Line()], [null]),
            _ => new { toAdd = new object?[] { null } },
        };

        var problem = await ReadAsync(await SendAsync(client, tenantId, route, body), HttpStatusCode.UnprocessableEntity);

        AssertFailsOn(problem, $"{list}[0]");
    }

    [Theory]
    [InlineData("put")]
    [InlineData("preview")]
    public async Task ANoteWithANullCharacterIs422(string route)
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;

        var response = await SendAsync(client, tenantId, route, Body([Line()], notes: "a\0b"));

        AssertFailsOn(await ReadAsync(response, HttpStatusCode.UnprocessableEntity), "notes");
    }

    [Theory]
    [InlineData("{\"toAdd\": null}")]
    [InlineData("{}")]
    public async Task AddingWithoutAListIs422(string json)
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");

        var response = await client.PostAsync($"{OrdersUrl(tenantId)}/{Guid.CreateVersion7()}/items", content, Ct);

        AssertFailsOn(await ReadAsync(response, HttpStatusCode.UnprocessableEntity), "toAdd");
    }
}
