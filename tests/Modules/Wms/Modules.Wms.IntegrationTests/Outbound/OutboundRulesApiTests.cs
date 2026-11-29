using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Outbound;

/// <summary>Las reglas por fuente (spec T5 §5.1, §7, decisión O-2): las cinco fuentes siempre presentes con su default, la versión en el cuerpo
/// (<c>0</c> crea la fila), el 412 de una versión vieja, la bodega propia y activa, y la auditoría atómica.</summary>
public sealed class OutboundRulesApiTests
{
    private static readonly string[] Sources = ["Manual", "Shopify", "Store", "Quotation", "Wholesale"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<HttpResponseMessage> PutAsync(
        OutboundFixture f, string source, object body, HttpClient? client = null) =>
        (client ?? f.Manager).PutAsJsonAsync($"{f.Url}/outbound-rules/{source}", body, Ct);

    private static async Task<OutboundRuleListDto> ListAsync(OutboundFixture f)
    {
        var response = await f.Manager.GetAsync($"{f.Url}/outbound-rules", Ct);
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        return (await response.Content.ReadFromJsonAsync<OutboundRuleListDto>(Ct))!;
    }

    [Fact]
    public async Task GetRulesReturnsAllFiveSourcesWithDefaults()
    {
        await using var f = await OutboundFixture.CreateAsync();

        var list = await ListAsync(f);

        Assert.Equal(Sources, list.Items.Select(rule => rule.Source));
        Assert.All(list.Items, rule =>
        {
            Assert.Equal("Manual", rule.ReleaseMode);
            Assert.Equal("Supervisor", rule.AllocationMode);
            Assert.Null(rule.WarehouseId);
            Assert.True(rule.IsDefault);
            Assert.Equal(0, rule.Version);
        });
    }

    [Fact]
    public async Task PutRuleWithVersionZeroCreatesIt()
    {
        await using var f = await OutboundFixture.CreateAsync();

        var response = await PutAsync(
            f, "Shopify", new { releaseMode = "Auto", allocationMode = "Rules", warehouseId = f.WarehouseId, version = 0 });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var rule = (await response.Content.ReadFromJsonAsync<OutboundRuleDto>(Ct))!;
        Assert.Equal(("Shopify", "Auto", "Rules", f.WarehouseId, false, 1), (rule.Source, rule.ReleaseMode, rule.AllocationMode, rule.WarehouseId, rule.IsDefault, (int)rule.Version));
        Assert.False(string.IsNullOrWhiteSpace(rule.WarehouseName));

        var list = await ListAsync(f);
        Assert.Equal(["Auto"], list.Items.Where(item => item.Source == "Shopify").Select(item => item.ReleaseMode));
        // Las demás siguen en su default: la regla de una fuente no toca a las otras.
        Assert.All(list.Items.Where(item => item.Source != "Shopify"), item => Assert.True(item.IsDefault));
        Assert.Equal(1, await CountAuditEntriesAsync(f.Factory, "wms.outbound_rule.updated", "Shopify"));
    }

    [Fact]
    public async Task PutRuleWithAStaleVersionIs412()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var created = await PutAsync(
            f, "Store", new { releaseMode = "Manual", allocationMode = "Rules", warehouseId = (Guid?)null, version = 0 });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);

        // Crear otra vez con versión 0 y cambiar con una versión que no es la actual: la misma respuesta.
        var again = await PutAsync(
            f, "Store", new { releaseMode = "Manual", allocationMode = "Supervisor", warehouseId = (Guid?)null, version = 0 });
        var wrong = await PutAsync(
            f, "Store", new { releaseMode = "Manual", allocationMode = "Supervisor", warehouseId = (Guid?)null, version = 7 });

        Assert.Equal(HttpStatusCode.PreconditionFailed, again.StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, wrong.StatusCode);
        Assert.Equal("Rules", (await ListAsync(f)).Items.Single(item => item.Source == "Store").AllocationMode);

        var current = await PutAsync(
            f, "Store", new { releaseMode = "Manual", allocationMode = "Supervisor", warehouseId = (Guid?)null, version = 1 });
        Assert.Equal(HttpStatusCode.OK, current.StatusCode);
        Assert.Equal(2, (await current.Content.ReadFromJsonAsync<OutboundRuleDto>(Ct))!.Version);
    }

    [Fact]
    public async Task AnAutoRuleWithoutAWarehouseNeedsAnActivePrincipal()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var body = new { releaseMode = "Auto", allocationMode = "Rules", warehouseId = (Guid?)null, version = 0 };

        var noPrincipal = await PutAsync(f, "Shopify", body);
        await ExecuteAsync(f.Database, "UPDATE wms.warehouses SET is_principal = true WHERE id = @w", ("w", f.WarehouseId));
        var withPrincipal = await PutAsync(f, "Shopify", body);

        Assert.Equal((HttpStatusCode)422, noPrincipal.StatusCode);
        Assert.Equal("wms.outbound.rule_invalid", await CodeOfAsync(noPrincipal));
        Assert.Equal(HttpStatusCode.OK, withPrincipal.StatusCode);
        Assert.Null((await withPrincipal.Content.ReadFromJsonAsync<OutboundRuleDto>(Ct))!.WarehouseId);
    }

    [Fact]
    public async Task ARuleWarehouseMustBeOursAndActive()
    {
        await using var f = await OutboundFixture.CreateAsync();

        var foreign = await PutAsync(
            f, "Shopify", new { releaseMode = "Auto", allocationMode = "Rules", warehouseId = Guid.CreateVersion7(), version = 0 });
        await ExecuteAsync(f.Database, "UPDATE wms.warehouses SET is_active = false WHERE id = @w", ("w", f.WarehouseId));
        var inactive = await PutAsync(
            f, "Shopify", new { releaseMode = "Auto", allocationMode = "Rules", warehouseId = f.WarehouseId, version = 0 });

        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(foreign));
        Assert.Equal((HttpStatusCode)422, inactive.StatusCode);
        Assert.Equal("wms.outbound.warehouse_invalid", await CodeOfAsync(inactive));
        Assert.All((await ListAsync(f)).Items, rule => Assert.True(rule.IsDefault));
    }

    [Fact]
    public async Task InvalidBodiesAre422WithTheErrorsMap()
    {
        await using var f = await OutboundFixture.CreateAsync();

        var source = await PutAsync(f, "Ebay", new { releaseMode = "Manual", allocationMode = "Supervisor", version = 0 });
        var mode = await PutAsync(f, "Shopify", new { releaseMode = "Sometimes", allocationMode = "Supervisor", version = 0 });
        var missing = await PutAsync(f, "Shopify", new { version = 0 });
        var negative = await PutAsync(f, "Shopify", new { releaseMode = "Manual", allocationMode = "Supervisor", version = -1 });

        foreach (var (response, field) in new[] { (source, "source"), (mode, "releaseMode"), (missing, "releaseMode"), (negative, "version") })
        {
            Assert.Equal((HttpStatusCode)422, response.StatusCode);
            Assert.Equal("validation.failed", await CodeOfAsync(response));
            using var body = JsonDocument.Parse(await BodyAsync(response));
            Assert.Contains(
                body.RootElement.GetProperty("errors").EnumerateObject(),
                error => string.Equals(error.Name, field, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task RulesNeedTheOutboundPermissionAndTheOwnTenant()
    {
        await using var f = await OutboundFixture.CreateAsync();
        using var reader = CreateReader(f.Factory);
        using var foreign = CreateClient(f.Factory, OtherSubjectId, OtherTenantId, AllPermissions);

        var responses = new List<HttpResponseMessage>
        {
            await reader.GetAsync($"{f.Url}/outbound-rules", Ct),
            await PutAsync(f, "Shopify", new { releaseMode = "Manual", allocationMode = "Supervisor", version = 0 }, reader),
            await foreign.GetAsync($"{f.Url}/outbound-rules", Ct),
            await PutAsync(f, "Shopify", new { releaseMode = "Manual", allocationMode = "Supervisor", version = 0 }, foreign),
        };

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode));
    }
}
