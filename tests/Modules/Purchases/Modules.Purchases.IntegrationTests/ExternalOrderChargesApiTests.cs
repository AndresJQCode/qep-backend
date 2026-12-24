using System.Net;
using System.Net.Http.Json;
using Modules.Purchases.Application;
using static Modules.Purchases.IntegrationTests.PurchasesApiHarness;

namespace Modules.Purchases.IntegrationTests;

/// <summary>
/// Spec 2026-12-18 (rama 2): la orden externa registra el envío y las retenciones escritos a mano. Alta, detalle, edición que
/// conserva, reemplaza y borra, vista previa y rechazo de montos que no caben, por HTTP contra Postgres.
/// </summary>
public sealed class ExternalOrderChargesApiTests(SharedPurchasesHost host) : IClassFixture<SharedPurchasesHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private QepApiFactory Factory => host.Factory;

    // 7 × 10.000 al 19 %: subtotal 70.000, IVA 13.300; envío 10.000 + IVA 1.900; Retefuente 2,5 % sobre 70.000 = 1.750.
    private static Dictionary<string, object?> BodyWithCharges(PurchasesScenario scenario)
    {
        var body = OrderBody(scenario.SupplierId, (scenario.VariantA, 7m, 10_000m));
        body["freight"] = new { subtotal = 10_000m, tax = 1_900m };
        body["withholdings"] = new[] { new { name = "Retefuente", ratePercent = 2.5m, @base = 70_000m, amount = 1_750m } };
        return body;
    }

    [Fact]
    public async Task CreateStoresTheWrittenChargesAndTheDetailRepaintsThem()
    {
        using var scenario = await NewScenarioAsync(Factory);

        var created = await CreateOrderAsync(scenario.Manager, scenario.TenantId, BodyWithCharges(scenario));
        var read = await GetOrderAsync(scenario.Manager, scenario.TenantId, created.Id);

        foreach (var detail in new[] { created, read })
        {
            var totals = detail.Totals!;
            Assert.Equal((70_000m, 13_300m, 95_200m), (totals.Subtotal, totals.Tax, totals.Total));
            Assert.Equal((10_000m, 1_900m, false, 1_750m, 93_450m), (totals.FreightSubtotal, totals.FreightTax, totals.VatSurplus, totals.RetentionAmount, totals.NetTotal));
            Assert.Equal(new PurchaseOrderWithholdingDto("Retefuente", 2.5m, 70_000m, 1_750m), Assert.Single(totals.Withholdings!));
            Assert.Equal(new PurchaseOrderFreightDto(10_000m, 1_900m), detail.Freight);
            Assert.Equal(new PurchaseOrderWithholdingDto("Retefuente", 2.5m, 70_000m, 1_750m), Assert.Single(detail.Withholdings!));
            Assert.Equal(95_200m, detail.RequestedTotal);
        }

        Assert.Equal(1, await ScalarAsync<int>(Factory, $"SELECT count(*)::int AS \"Value\" FROM purchases.purchase_order_withholdings WHERE order_id = {created.Id}"));
    }

    [Fact]
    public async Task ARegularExternalOrderWithoutTheNewFieldsIsUnchanged()
    {
        using var scenario = await NewScenarioAsync(Factory);

        var created = await CreateOrderAsync(
            scenario.Manager, scenario.TenantId, OrderBody(scenario.SupplierId, (scenario.VariantA, 2m, 100m)));

        Assert.Equal(new PurchaseOrderTotalsDto(200m, 38m, 238m), created.Totals);
        Assert.Null(created.Freight);
        Assert.Null(created.Withholdings);
    }

    [Fact]
    public async Task UpdateReplacesTheWithholdingsTwiceAndThenClearsThem()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var order = await CreateOrderAsync(scenario.Manager, scenario.TenantId, BodyWithCharges(scenario));
        var url = OrderUrl(scenario.TenantId, order.Id);

        // Mismo número de retenciones y la misma posición: la clave (order_id, sequence) se reusa.
        var replaced = BodyWithCharges(scenario);
        replaced["freight"] = new { subtotal = 500m, tax = 0m };
        replaced["withholdings"] = new[]
        {
            new { name = "Rete ICA", ratePercent = 0.966m, @base = 70_000m, amount = 676.20m },
            new { name = "Retefuente", ratePercent = 2.5m, @base = 70_000m, amount = 1_750m },
        };
        var first = await WriteAsync(scenario.Manager, HttpMethod.Put, url, order.Version, replaced);
        await EnsureSuccessAsync(first);
        var firstDetail = (await first.Content.ReadFromJsonAsync<PurchaseOrderDetailDto>(Ct))!;
        replaced["withholdings"] = new[] { new { name = "Solo una", ratePercent = 1m, @base = 70_000m, amount = 700m } };
        var second = await WriteAsync(scenario.Manager, HttpMethod.Put, url, firstDetail.Version, replaced);
        await EnsureSuccessAsync(second);
        var secondDetail = (await second.Content.ReadFromJsonAsync<PurchaseOrderDetailDto>(Ct))!;

        Assert.Equal(["Rete ICA", "Retefuente"], firstDetail.Withholdings!.Select(withholding => withholding.Name).ToArray());
        Assert.Equal(new PurchaseOrderFreightDto(500m, 0m), firstDetail.Freight);
        Assert.Equal(676.20m + 1_750m, firstDetail.Totals!.RetentionAmount);
        Assert.Equal("Solo una", Assert.Single(secondDetail.Withholdings!).Name);
        Assert.Equal(1, await ScalarAsync<int>(Factory, $"SELECT count(*)::int AS \"Value\" FROM purchases.purchase_order_withholdings WHERE order_id = {order.Id}"));

        // Sin los campos el cuerpo es la orden entera: se borran el envío y las retenciones.
        var cleared = await WriteAsync(
            scenario.Manager, HttpMethod.Put, url, secondDetail.Version,
            OrderBody(scenario.SupplierId, (scenario.VariantA, 7m, 10_000m)));
        await EnsureSuccessAsync(cleared);
        var clearedDetail = (await cleared.Content.ReadFromJsonAsync<PurchaseOrderDetailDto>(Ct))!;
        var read = await GetOrderAsync(scenario.Manager, scenario.TenantId, order.Id);

        foreach (var detail in new[] { clearedDetail, read })
        {
            Assert.Equal(new PurchaseOrderTotalsDto(70_000m, 13_300m, 83_300m), detail.Totals);
            Assert.Null(detail.Freight);
            Assert.Null(detail.Withholdings);
        }

        Assert.Equal(0, await ScalarAsync<int>(Factory, $"SELECT count(*)::int AS \"Value\" FROM purchases.purchase_order_withholdings WHERE order_id = {order.Id}"));
    }

    [Fact]
    public async Task PreviewMatchesTheTotalsTheCreateStores()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var body = BodyWithCharges(scenario);

        var response = await scenario.Manager.PostAsJsonAsync($"{OrderUrl(scenario.TenantId)}/preview", body, Ct);
        await EnsureSuccessAsync(response);
        var preview = (await response.Content.ReadFromJsonAsync<PurchaseOrderPreviewDto>(Ct))!;
        var created = await CreateOrderAsync(scenario.Manager, scenario.TenantId, body);

        Assert.Equal(created.Totals!.Total, preview.Totals!.Total);
        Assert.Equal((created.Totals.RetentionAmount, created.Totals.NetTotal), (preview.Totals.RetentionAmount, preview.Totals.NetTotal));
        Assert.Equal(created.Totals.Withholdings, preview.Totals.Withholdings);
    }

    [Fact]
    public async Task AmountsThatAreNegativeOrDoNotFitFailWithTheErrorsMapAndSpendNoNumber()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var body = OrderBody(scenario.SupplierId, (scenario.VariantA, 1m, 10m));
        body["freight"] = new { subtotal = -1m, tax = 0.001m };
        body["withholdings"] = new[] { new { name = "", ratePercent = 100.5m, @base = 1m, amount = 1_000_000_000_000m } };

        var response = await scenario.Manager.PostAsJsonAsync(OrderUrl(scenario.TenantId), body, Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var keys = await ErrorKeysAsync(response);
        foreach (var expected in new[]
        {
            "freight.subtotal", "freight.tax", "withholdings[0].name", "withholdings[0].ratePercent", "withholdings[0].amount",
        })
        {
            Assert.Contains(expected, keys);
        }

        var order = await CreateOrderAsync(scenario.Manager, scenario.TenantId, OrderBody(scenario.SupplierId, (scenario.VariantA, 1m, 10m)));
        Assert.Equal("OC-0001", order.Number);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            Assert.Fail($"{(int)response.StatusCode}: {await BodyAsync(response)}");
        }
    }
}
