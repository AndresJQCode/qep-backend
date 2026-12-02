using System.Net;
using System.Net.Http.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.Outbound.OutboundPackingApiTests;
using static Modules.Wms.IntegrationTests.Outbound.OutboundPickingApiTests;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Outbound;

/// <summary>Spec T7 §5.9 (O-4, D-12, D-13): el despacho parcial por empresa, apagado por defecto. Con él encendido, <c>accept-short</c> renuncia a lo
/// que falta y el pedido sigue con lo que tiene; apagado (D-12, owner 2026-12-02), un pedido corto espera stock: nada lo cancela solo.</summary>
public sealed class OutboundPartialDispatchApiTests
{
    private static Task<HttpResponseMessage> AcceptShortRawAsync(OutboundFixture f, Guid id, long version, string? note = "El cliente acepta lo que hay") =>
        f.Manager.PostAsJsonAsync($"{f.Url}/outbound-orders/{id}/accept-short", new { version, note }, TestContext.Current.CancellationToken);

    private static async Task<WmsSettingsDto> TurnOnAsync(OutboundFixture f)
    {
        var response = await f.Manager.PutAsJsonAsync(
            $"{f.Url}/settings/dispatch", new { partialDispatchEnabled = true, version = 0 }, TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        return (await response.Content.ReadFromJsonAsync<WmsSettingsDto>(TestContext.Current.CancellationToken))!;
    }

    /// <summary>Un pedido de 5 con 3 en el bin: asignado 3, corto 2; lo asignado recogido y entregado en empaque.</summary>
    private static async Task<OutboundOrderDto> ShortAndDeliveredAsync(OutboundFixture f)
    {
        var (_, allocated, pick, picker) = await ClaimedPickAsync(f, quantity: 5, stock: 3);
        using var _p = picker;
        await OkAsync(await TakeRawAsync(picker, pick, 0, 3));
        await OkAsync(await DeliverRawAsync(picker, pick, f.Packing));
        var outbound = await f.GetAsync(allocated.Id);
        Assert.Equal("Short", outbound.Status);
        return outbound;
    }

    [Fact]
    public async Task TheSettingsCarryPartialDispatchEvenWithoutARow()
    {
        await using var f = await OutboundFixture.CreateAsync();

        var empty = await f.Manager.GetFromJsonAsync<WmsSettingsDto>($"{f.Url}/settings", TestContext.Current.CancellationToken);
        var on = await TurnOnAsync(f);
        var read = await f.Manager.GetFromJsonAsync<WmsSettingsDto>($"{f.Url}/settings", TestContext.Current.CancellationToken);

        Assert.Equal((false, 0L), (empty!.PartialDispatchEnabled, empty.Version));
        Assert.Equal((true, 1L), (on.PartialDispatchEnabled, on.Version));
        Assert.Equal((true, 1L), (read!.PartialDispatchEnabled, read.Version));
        Assert.Equal(1, await CountAuditEntriesAsync(f.Factory, "wms.settings.updated", OutboundFixture.Tenant.ToString()));
    }

    [Fact]
    public async Task AcceptShortNeedsThePartialSetting()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var outbound = await ShortAndDeliveredAsync(f);

        var response = await AcceptShortRawAsync(f, outbound.Id, outbound.Version);

        Assert.Equal("wms.outbound.partial_dispatch_disabled", await CodeOfAsync(response));
        Assert.Equal("Short", (await f.GetAsync(outbound.Id)).Status);
    }

    // D-12 (owner, 2026-12-02): apagado, el pedido corto queda retenido y visible por su faltante; la salida es reponer o cancelar a mano.
    [Fact]
    public async Task AShortOrderWaitsForStockWhilePartialDispatchIsOff()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var outbound = await ShortAndDeliveredAsync(f);

        Assert.Equal(["allocate", "cancel"], outbound.AllowedActions);
        Assert.Equal(2m, outbound.QuantityShort);
        Assert.Empty(await PacksAsync(f, outbound.Id));
        var listed = await f.Manager.GetFromJsonAsync<OutboundOrderPageDto>(
            $"{f.Url}/outbound-orders?status=Short", TestContext.Current.CancellationToken);
        Assert.Contains(listed!.Items, item => item.Id == outbound.Id);

        await f.StockAsync(f.Bin, 2);
        var allocated = await f.AllocateAsync(outbound.Id, outbound.Version);

        Assert.NotEqual("Short", allocated.Status);
        Assert.NotEqual("Cancelled", allocated.Status);
        Assert.Equal(0m, allocated.QuantityShort);
    }

    [Fact]
    public async Task AcceptShortWaivesTheRestAndCreatesThePack()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await TurnOnAsync(f);
        var outbound = await ShortAndDeliveredAsync(f);
        Assert.Contains("acceptShort", outbound.AllowedActions);

        var response = await AcceptShortRawAsync(f, outbound.Id, outbound.Version);

        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        var accepted = (await response.Content.ReadFromJsonAsync<OutboundOrderDto>(TestContext.Current.CancellationToken))!;
        Assert.Equal(("Picked", 0m), (accepted.Status, accepted.QuantityShort));
        Assert.Equal(
            "2|t",
            await ScalarAsync<string>(
                f.Database,
                """
                SELECT trim_scale(l.quantity_waived)::text || '|' || o.partial::text::char(1)
                FROM wms.outbound_order_lines l JOIN wms.outbound_orders o ON o.id = l.outbound_order_id WHERE o.id = @o
                """,
                ("o", outbound.Id)));
        Assert.Equal(("Ready", 1), Assert.Single(await PacksAsync(f, outbound.Id)) is var pack ? (pack.Status, pack.Lines) : default);
        Assert.Equal(
            0L,
            await ScalarAsync<long>(
                f.Database,
                "SELECT count(*) FROM wms.reservations WHERE demand_id = @d AND location_id IS NULL AND status = 'Open'",
                ("d", accepted.OrderId)));
        Assert.Equal(1, await CountAuditEntriesAsync(f.Factory, "wms.outbound.short_accepted", outbound.Id.ToString()));
    }

    [Fact]
    public async Task AcceptShortWithStockInHandIs422()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await TurnOnAsync(f);
        var (_, allocated, pick, picker) = await ClaimedPickAsync(f, quantity: 5, stock: 3);
        using var _p = picker;
        await OkAsync(await TakeRawAsync(picker, pick, 0, 3));
        var outbound = await f.GetAsync(allocated.Id);
        Assert.Equal("Short", outbound.Status);

        var response = await AcceptShortRawAsync(f, outbound.Id, outbound.Version);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.task.stock_in_hand", await CodeOfAsync(response));
        Assert.Equal(3m, (await ProblemOfAsync(response)).GetProperty("quantityInHand").GetDecimal());
    }
}
