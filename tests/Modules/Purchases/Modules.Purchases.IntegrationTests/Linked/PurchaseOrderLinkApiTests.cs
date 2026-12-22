using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;
using Qep.Testing;
using static Modules.Purchases.IntegrationTests.PurchasesApiHarness;

namespace Modules.Purchases.IntegrationTests.Linked;

/// <summary>
/// Tarjeta 613, por HTTP y con los adaptadores reales de Catalog, WMS, Wholesale y Suppliers: una orden confirmada por el mayorista
/// dice qué líneas están por vincular, no se recibe mientras haya alguna (422, y sigue confirmada) y, al vincular la última, se
/// recibe. Los datos son los de seed del harness.
/// </summary>
public sealed class PurchaseOrderLinkApiTests(SharedPurchasesHost host) : IClassFixture<SharedPurchasesHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private QepApiFactory Factory => host.Factory;

    /// <summary>
    /// Una orden confirmada con dos líneas: la de ACE-1, que el comprador vinculó antes de confirmar (el producto nace al confirmar), y
    /// una de JAB-2 que agregó el mayorista y queda por vincular.
    /// </summary>
    private static async Task<PurchaseOrderDetailDto> ConfirmedWithAnUnlinkedLineAsync(LinkedPurchasesHarness.LinkedWorld world)
    {
        var buyerTenant = world.BuyerTenant.TenantId;
        await world.LinkNewProductAsync(world.VariantA, "Aceite de cocina", "ACE-1");
        var sent = await TransitionAsync(world.Buyer, buyerTenant, await world.CreateDraftAsync((world.VariantA, 2m)), "send");
        var wholesaleOrderId = await world.WholesaleOrderIdAsync(sent.Id);
        await world.EditWholesaleOrderAsync(wholesaleOrderId, (world.VariantA, 2m, null), (world.VariantB, 1m, null));
        await world.ApproveAsync(sent.Id);
        await world.ProcessEventsAsync();
        return await GetOrderAsync(world.Buyer, buyerTenant, sent.Id);
    }

    [Fact]
    public async Task TheDetailTellsWhichLinesAreUnlinked()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var confirmed = await ConfirmedWithAnUnlinkedLineAsync(world);

        using var request = new HttpRequestMessage(HttpMethod.Get, OrderUrl(world.BuyerTenant.TenantId, confirmed.Id));
        var response = await world.Buyer.SendAsync(request, Ct);
        await ApiEvidence.WriteAsync("PurchaseOrderLink_detalle_por_vincular_200.json", request, null, response);

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        var detail = (await response.Content.ReadFromJsonAsync<PurchaseOrderDetailDto>(Ct))!;
        Assert.Equal(("Confirmed", 1, "UnlinkedLines"), (detail.Status, detail.UnlinkedLineCount, detail.ReceiveBlockedReason));
        Assert.DoesNotContain("receive", detail.AllowedActions);
        var linked = detail.Lines.Single(line => line.Code == "ACE-1");
        var added = detail.Lines.Single(line => line.Code == "JAB-2");
        Assert.Equal(("ACE-1", "Aceite de cocina"), (linked.OwnProduct!.Code, linked.OwnProduct.Name));
        Assert.Equal(linked.VariantId, linked.OwnProduct.VariantId);
        Assert.Null(added.OwnProduct);
        // El null viaja explícito: la pantalla distingue «por vincular» de «campo que no existe».
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var addedJson = document.RootElement.GetProperty("lines").EnumerateArray().Single(line => line.GetProperty("code").GetString() == "JAB-2");
        Assert.Equal(JsonValueKind.Null, addedJson.GetProperty("ownProduct").ValueKind);
    }

    // CA-2: recibir con líneas por vincular responde 422, la orden sigue confirmada, en la misma versión y sin evento de recepción.
    [Fact]
    public async Task ReceivingWithUnlinkedLinesIs422AndTheOrderStaysConfirmed()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var confirmed = await ConfirmedWithAnUnlinkedLineAsync(world);

        using var request = WithIfMatch(
            new HttpRequestMessage(HttpMethod.Post, $"{OrderUrl(buyerTenant, confirmed.Id)}/receive"), confirmed.Version);
        var response = await world.Buyer.SendAsync(request, Ct);
        await ApiEvidence.WriteAsync("PurchaseOrderLink_recibir_sin_vincular_422.json", request, null, response);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(PurchasesErrorCodes.LinesUnlinked, await CodeOfAsync(response));
        var read = await GetOrderAsync(world.Buyer, buyerTenant, confirmed.Id);
        Assert.Equal(("Confirmed", confirmed.Version), (read.Status, read.Version));
        Assert.Equal(
            0,
            await ScalarAsync<int>(
                Factory,
                $"""
                SELECT count(*)::int AS "Value" FROM platform.outbox_messages
                WHERE event_name = 'purchases.order.received.v1' AND correlation_id = {confirmed.Id.ToString("D")}
                """));
    }
}
