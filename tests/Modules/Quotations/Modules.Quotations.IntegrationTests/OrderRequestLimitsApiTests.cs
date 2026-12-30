using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Quotations.Application;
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
            "add-proofs" => client.PostAsJsonAsync($"{order}/proofs", body, Ct),
            "convert" => client.PostAsJsonAsync(
                $"/api/v1/tenants/{tenantId}/quotations/{Guid.CreateVersion7()}/order", body, Ct),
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

    // Un pedido manual de una línea.
    private static async Task<(Guid OrderId, Guid VariantId, long Version)> CreateOrderAsync(
        HttpClient client, Guid tenantId, string? notes = null)
    {
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var billing = await CreateCompanyWithBankAccountAsync(client, tenantId);
        var created = await ReadAsync(
            await client.PostAsJsonAsync(
                OrdersUrl(tenantId),
                new CreateOrderRequest(
                    clientId, "Transferencia", notes, false, null, null,
                    new QuotationBillingAccountRequest(billing.CompanyId, billing.BankName, billing.AccountNumber, billing.Currency),
                    [new OrderEditItemRequest(productId, 1m)], []),
                Ct),
            HttpStatusCode.Created);
        var order = created.GetProperty("order");
        return (order.GetProperty("id").GetGuid(), productId, order.GetProperty("version").GetInt64());
    }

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

    // Tarjeta 947: el tope de las listas depende del pedido guardado, así que éste tiene que existir.
    [Theory]
    [InlineData("put")]
    [InlineData("preview")]
    public async Task AListOverTheLimitIs422(string route)
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var (orderId, _, version) = await CreateOrderAsync(client, tenantId);
        var url = $"{OrdersUrl(tenantId)}/{orderId}";
        var body = Body([.. Enumerable.Range(0, 501).Select(_ => Line())]);

        var response = route == "put"
            ? await PutAsync(client, url, body, version)
            : await client.PostAsJsonAsync($"{url}/preview", body, Ct);
        var problem = await ReadAsync(response, HttpStatusCode.UnprocessableEntity);

        AssertFailsOn(problem, "items");
        Assert.Single(problem.GetProperty("errors").EnumerateObject());
    }

    // La nota larga nace por POST /orders, que no tiene tope: el pedido tiene que seguir editándose.
    [Fact]
    public async Task AStoredLongNoteDoesNotBlockTheOrder()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var note = new string('n', 6000);
        var (orderId, variantId, version) = await CreateOrderAsync(client, tenantId, note);
        var url = $"{OrdersUrl(tenantId)}/{orderId}";
        var same = Body([Line(variantId)], notes: note);
        var longer = Body([Line(variantId)], notes: note + "n");

        await ReadAsync(await client.PostAsJsonAsync($"{url}/preview", same, Ct), HttpStatusCode.OK);
        var saved = await ReadAsync(await PutAsync(client, url, same, version), HttpStatusCode.OK);
        var stored = await ReadAsync(await client.GetAsync(url, Ct), HttpStatusCode.OK);

        Assert.Equal(note, stored.GetProperty("order").GetProperty("notes").GetString());
        var current = saved.GetProperty("order").GetProperty("version").GetInt64();
        AssertFailsOn(
            await ReadAsync(await client.PostAsJsonAsync($"{url}/preview", longer, Ct), HttpStatusCode.UnprocessableEntity),
            "notes");
        AssertFailsOn(
            await ReadAsync(await PutAsync(client, url, longer, current), HttpStatusCode.UnprocessableEntity), "notes");
    }

    [Theory]
    [InlineData("put", "proofs.add")]
    [InlineData("put", "proofs.update")]
    [InlineData("put", "withholdingPercentages")]
    [InlineData("preview", "proofs.add")]
    [InlineData("preview", "proofs.update")]
    [InlineData("preview", "withholdingPercentages")]
    [InlineData("create", "paymentProofs")]
    [InlineData("create-preview", "paymentProofs")]
    [InlineData("convert", "paymentProofs")]
    [InlineData("add-proofs", "paymentProofs")]
    [InlineData("add-proofs", "updatedProofs")]
    public async Task ANullElementIs422AtItsPosition(string route, string list)
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        object?[] nulls = [null];
        object body = list switch
        {
            "proofs.add" => new { items = new[] { Line() }, proofs = new { add = nulls } },
            "proofs.update" => new { items = new[] { Line() }, proofs = new { update = nulls } },
            "withholdingPercentages" => new { items = new[] { Line() }, withholdingPercentages = nulls },
            "updatedProofs" => new { paymentProofs = Array.Empty<object>(), updatedProofs = nulls },
            _ => new { clientId = Guid.CreateVersion7(), items = new[] { Line() }, paymentProofs = nulls },
        };

        var problem = await ReadAsync(await SendAsync(client, tenantId, route, body), HttpStatusCode.UnprocessableEntity);

        AssertFailsOn(problem, $"{list}[0]");
    }

    [Theory]
    [InlineData("create")]
    [InlineData("create-preview")]
    public async Task APaymentMethodWithANullCharacterIs422(string route)
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var body = new
        {
            clientId = Guid.CreateVersion7(),
            paymentMethod = "a\0b",
            items = new[] { Line() },
            paymentProofs = Array.Empty<object>(),
        };

        var response = await SendAsync(client, tenantId, route, body);

        AssertFailsOn(await ReadAsync(response, HttpStatusCode.UnprocessableEntity), "paymentMethod");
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
