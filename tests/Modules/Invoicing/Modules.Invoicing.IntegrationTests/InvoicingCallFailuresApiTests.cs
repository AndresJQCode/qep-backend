using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Invoicing.Application;
using Modules.Siigo.Application;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>
/// Spec 2026-12-16: las rutas <c>…/invoicing/call-failures</c>, de punta a punta con el host entero contra Postgres. Las filas se siembran
/// por SQL: la escritura la prueban <c>InvoicingCallFailureLogTests</c> y <c>MultiProviderCallFailuresApiTests</c>.
/// </summary>
public sealed class InvoicingCallFailuresApiTests
{
    private const string SeededCurl = "curl.exe -X POST \"https://api.example.co/v1/invoices\" -H \"Authorization: Bearer <TOKEN>\"";
    private const string SeededResponse = """{"Errors":[{"Code":"invalid_customer"}]}""";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheListShowsEachFailureWithItsProviderAndWithoutTheCurlOrTheResponse()
    {
        await using var setup = await CreateAsync();
        var siigo = await setup.World.SeedCallFailureAsync(minutesAgo: 20, requestCurl: SeededCurl);
        var fake = await setup.World.SeedCallFailureAsync("fake", "Send", minutesAgo: 10, providerInvoiceId: "fake-9");

        var page = await setup.OkAsync(HttpMethod.Get, setup.Failures(), evidence: "invoicing_call_failures_list.json");

        Assert.Equal(
            (2, 1, 25),
            (page.GetProperty("total").GetInt32(), page.GetProperty("page").GetInt32(), page.GetProperty("pageSize").GetInt32()));
        var items = page.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([fake, siigo], items.Select(item => item.GetProperty("id").GetGuid()));
        Assert.Equal([("fake", "Proveedor de pruebas"), ("siigo", "Siigo")], items.Select(ProviderOf));
        Assert.Equal(["fake-9", "sid-1"], items.Select(item => item.GetProperty("providerInvoiceId").GetString()));
        Assert.All(items, item =>
        {
            Assert.False(item.TryGetProperty("requestCurl", out _));
            Assert.False(item.TryGetProperty("responseBody", out _));
            Assert.False(item.TryGetProperty("siigoInvoiceId", out _));
        });
    }

    [Fact]
    public async Task TheProviderFilterKeepsOnlyThatProvider()
    {
        await using var setup = await CreateAsync();
        await setup.World.SeedCallFailureAsync();
        var fake = await setup.World.SeedCallFailureAsync("fake", "Send");

        var page = await setup.OkAsync(
            HttpMethod.Get, setup.Failures("?provider=fake"), evidence: "invoicing_call_failures_list_by_provider.json");

        Assert.Equal(1, page.GetProperty("total").GetInt32());
        Assert.Equal([fake], Ids(page));
    }

    [Fact]
    public async Task TheDetailCarriesTheCurlTheResponseAndTheProvider()
    {
        await using var setup = await CreateAsync();
        var id = await setup.World.SeedCallFailureAsync(requestCurl: SeededCurl, responseBody: SeededResponse);

        var detail = await setup.OkAsync(HttpMethod.Get, setup.Failures($"/{id}"), evidence: "invoicing_call_failure_detail.json");

        Assert.Equal(id, detail.GetProperty("id").GetGuid());
        Assert.Equal(("siigo", "Siigo"), ProviderOf(detail));
        Assert.Equal("sid-1", detail.GetProperty("providerInvoiceId").GetString());
        Assert.Equal(SeededCurl, detail.GetProperty("requestCurl").GetString());
        Assert.Equal(SeededResponse, detail.GetProperty("responseBody").GetString());
    }

    [Fact]
    public async Task TheListFiltersByOperationStatusAndDatesNewestFirstAndPaged()
    {
        await using var setup = await CreateAsync();
        var newest = await setup.World.SeedCallFailureAsync(status: 400, minutesAgo: 10);
        var middle = await setup.World.SeedCallFailureAsync(status: 502, minutesAgo: 20);
        var oldest = await setup.World.SeedCallFailureAsync(operation: "ListRead", status: 502, minutesAgo: 30);

        async Task<JsonElement> ListAsync(string query) => await setup.OkAsync(HttpMethod.Get, setup.Failures(query));
        var limit = DateTimeOffset.UtcNow.AddMinutes(-25).ToOffset(TimeSpan.FromHours(-5));
        var limitText = Uri.EscapeDataString(limit.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        var tomorrow = DateTimeOffset.UtcNow.AddDays(1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal([newest, middle, oldest], Ids(await ListAsync(string.Empty)));
        Assert.Equal([newest, middle], Ids(await ListAsync("?operation=invoicecreate")));
        Assert.Equal([middle, oldest], Ids(await ListAsync("?status=502")));
        Assert.Equal([oldest], Ids(await ListAsync($"?to={limitText}")));
        Assert.Equal([newest, middle], Ids(await ListAsync($"?from={limitText}")));
        Assert.Empty(Ids(await ListAsync($"?from={tomorrow}")));
        var second = await ListAsync("?pageSize=1&page=2");
        Assert.Equal([middle], Ids(second));
        Assert.Equal((3, 2, 1), Paging(second));
        var huge = await ListAsync($"?page={int.MaxValue}&pageSize=100");
        Assert.Empty(Ids(huge));
        Assert.Equal((3, int.MaxValue / 100, 100), Paging(huge));
    }

    [Fact]
    public async Task ADateWithoutTimeIsReadAsUtcMidnight()
    {
        await using var setup = await CreateAsync();
        var id = await setup.World.SeedCallFailureAsync(minutesAgo: 10);
        var tomorrow = DateTimeOffset.UtcNow.AddDays(1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var yesterday = DateTimeOffset.UtcNow.AddDays(-1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        Assert.Empty(Ids(await setup.OkAsync(HttpMethod.Get, setup.Failures($"?from={tomorrow}"))));
        Assert.Equal([id], Ids(await setup.OkAsync(HttpMethod.Get, setup.Failures($"?from={yesterday}"))));
    }

    [Theory]
    [InlineData("provider=nadie", "provider", "invoicing_call_failures_list_validation.json")]
    [InlineData("operation=Nope", "operation", null)]
    [InlineData("operation=3", "operation", null)]
    [InlineData("operation=Auth,ListRead", "operation", null)]
    [InlineData("status=abc", "status", null)]
    [InlineData("status=99", "status", null)]
    [InlineData("from=ayer", "from", null)]
    [InlineData("to=ayer", "to", null)]
    [InlineData("page=x", "page", null)]
    [InlineData("pageSize=x", "pageSize", null)]
    public async Task AnUnreadableOrUnknownFilterIs422WithItsField(string query, string field, string? evidence)
    {
        await using var setup = await CreateAsync();

        var response = await setup.SendAsync(HttpMethod.Get, setup.Failures($"?{query}"), evidence: evidence);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.Status);
        Assert.Equal("validation.failed", response.Body.GetProperty("code").GetString());
        Assert.Contains(
            response.Body.GetProperty("errors").EnumerateObject(),
            entry => string.Equals(entry.Name, field, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ADetailIdOfAnotherTenantIs404WithItsCode()
    {
        await using var setup = await CreateAsync();
        var other = await InvoicingApiHarness.RegisterTenantAsync(setup.World.Factory);
        var foreignId = await setup.World.SeedCallFailureAsync(tenantId: other.TenantId);

        var response = await setup.SendAsync(
            HttpMethod.Get, setup.Failures($"/{foreignId}"), evidence: "invoicing_call_failure_not_found.json");

        Assert.Equal(HttpStatusCode.NotFound, response.Status);
        Assert.Equal("invoicing.call_failure.not_found", response.Body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task AMemberWithoutThePermissionGets403()
    {
        await using var setup = await CreateAsync(SiigoPermissions.CallsRead);
        var id = await setup.World.SeedCallFailureAsync();

        Assert.Equal(HttpStatusCode.Forbidden, (await setup.SendAsync(HttpMethod.Get, setup.Failures())).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await setup.SendAsync(HttpMethod.Get, setup.Failures($"/{id}"))).Status);
    }

    [Fact]
    public async Task AnotherTenantsRouteGets403AndNeverLeaksItsRows()
    {
        await using var setup = await CreateAsync();
        var other = await InvoicingApiHarness.RegisterTenantAsync(setup.World.Factory);
        await InvoicingApiHarness.EnableModulesAsync(setup.World.ConnectionString, other.TenantId);
        var foreignId = await setup.World.SeedCallFailureAsync(tenantId: other.TenantId);
        var route = $"/api/v1/tenants/{other.TenantId}/invoicing/call-failures";

        var list = await setup.SendAsync(HttpMethod.Get, route);
        var detail = await setup.SendAsync(HttpMethod.Get, $"{route}/{foreignId}");

        Assert.Equal(HttpStatusCode.Forbidden, list.Status);
        Assert.Equal(HttpStatusCode.Forbidden, detail.Status);
        Assert.Equal("authorization.denied", list.Body.GetProperty("code").GetString());
        Assert.DoesNotContain(foreignId.ToString(), list.Body.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("invalid_customer", detail.Body.GetRawText(), StringComparison.Ordinal);
    }

    private static (string Key, string Name) ProviderOf(JsonElement item) =>
        (item.GetProperty("provider").GetProperty("key").GetString()!, item.GetProperty("provider").GetProperty("name").GetString()!);

    private static List<Guid> Ids(JsonElement page) =>
        [.. page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid())];

    private static (int Total, int Page, int PageSize) Paging(JsonElement page) =>
        (page.GetProperty("total").GetInt32(), page.GetProperty("page").GetInt32(), page.GetProperty("pageSize").GetInt32());

    /// <summary>El mundo sin conexiones, con el proveedor ficticio registrado junto a Siigo y un cliente con ese permiso.</summary>
    private static async Task<Setup> CreateAsync(string permission = InvoicingPermissions.CallsRead)
    {
        var world = await InvoicingWorld.CreateAsync(
            withConnections: false,
            configureServices: services => services.AddSingleton<IInvoicingProvider>(new FakeInvoicingProvider()));
        return new Setup(world, world.ClientWith(permission));
    }

    private sealed record Setup(InvoicingWorld World, HttpClient Client) : InvoicingHttpSetup(World, Client, TimeProvider.System, null)
    {
        public string Failures(string tail = "") => $"/api/v1/tenants/{World.TenantId}/invoicing/call-failures{tail}";
    }
}
