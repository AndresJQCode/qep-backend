using System.Net;
using System.Net.Http.Json;
using Modules.Wms.Application;
using static Modules.Purchases.IntegrationTests.PurchasesApiHarness;

namespace Modules.Purchases.IntegrationTests;

/// <summary>El interruptor del WMS visto desde Compras (spec WMS T4 §5.7 y T3a §5.6): encender la recepción por
/// <c>PUT /wms/settings/receiving</c> cierra el «Recibir» manual de la empresa en el acto, y apagarla lo devuelve.</summary>
public sealed class WmsReceivingSwitchApiTests(SharedPurchasesHost host) : IClassFixture<SharedPurchasesHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private QepApiFactory Factory => host.Factory;

    private static Task<HttpResponseMessage> PutReceivingAsync(HttpClient client, Guid tenantId, bool enabled, long version) =>
        client.PutAsJsonAsync($"/api/v1/tenants/{tenantId}/wms/settings/receiving", new { receivingEnabled = enabled, version }, Ct);

    [Fact]
    public async Task EnablingMakesPurchasesManualReceiveFail422()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var draft = await CreateOrderAsync(
            scenario.Manager, scenario.TenantId, OrderBody(scenario.SupplierId, (scenario.VariantA, 2m, 100m)));
        var sent = await TransitionAsync(scenario.Manager, scenario.TenantId, draft, "send");
        var confirmed = await ConfirmAsIsAsync(scenario.Manager, scenario.TenantId, sent);
        Assert.Contains("receive", confirmed.AllowedActions);
        using var wms = CreateClient(Factory, scenario.Tenant.SubjectId, scenario.TenantId, WmsPermissions.WarehouseManage);

        var turnedOn = await PutReceivingAsync(wms, scenario.TenantId, true, 0);

        Assert.Equal(HttpStatusCode.OK, turnedOn.StatusCode);
        var blocked = await WriteAsync(
            scenario.Manager, HttpMethod.Post, $"{OrderUrl(scenario.TenantId, confirmed.Id)}/receive", confirmed.Version);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, blocked.StatusCode);
        Assert.Equal("purchases.order.receive_by_wms", await CodeOfAsync(blocked));
        var read = await GetOrderAsync(scenario.Manager, scenario.TenantId, confirmed.Id);
        Assert.Equal(("Confirmed", confirmed.Version), (read.Status, read.Version));
        Assert.DoesNotContain("receive", read.AllowedActions);

        // Y apagarla (sin documentos abiertos) devuelve el «Recibir» manual.
        var turnedOff = await PutReceivingAsync(wms, scenario.TenantId, false, 1);
        Assert.Equal(HttpStatusCode.OK, turnedOff.StatusCode);
        var received = await TransitionAsync(scenario.Manager, scenario.TenantId, read, "receive");
        Assert.Equal("Received", received.Status);
    }
}
