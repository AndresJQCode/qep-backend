using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Outbound;

/// <summary>Liberar a mano un pedido a la bodega (spec T5 §6.1, §7): el pedido de salida, la fila del inventario básico, los 409 y 422 y la
/// bodega ajena.</summary>
public sealed class OutboundReleaseApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ReleasingAnOrderCreatesTheOutboundOrderAndHandsTheDocument()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var order = await f.ReservedOrderAsync([f.Line(5), f.Line(2)]);

        var response = await f.ReleaseRawAsync(order.Id);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var dto = (await response.Content.ReadFromJsonAsync<OutboundOrderDto>(Ct))!;
        Assert.Equal("Pending", dto.Status);
        Assert.Equal(order.Id, dto.OrderId);
        Assert.Equal(order.Number, dto.OrderNumber);
        Assert.Equal("Shopify", dto.Source);
        Assert.Equal("Supervisor", dto.ReleasedVia);
        Assert.Equal(f.WarehouseId, dto.WarehouseId);
        Assert.Equal([5m, 2m], dto.Lines.Select(line => line.QuantityRequested));
        Assert.All(dto.Lines, line => Assert.Equal("Pending", line.LineStatus));
        Assert.Equal(7m, dto.QuantityShort);
        Assert.Equal(["allocate", "cancel"], dto.AllowedActions);
        Assert.Equal("HandedToOutbound", await f.StateOfAsync(order.Id));
        Assert.Equal(1, await CountAuditEntriesAsync(f.Factory, "wms.outbound.released", dto.Id.ToString()));
    }

    [Fact]
    public async Task ReleasingTwiceIs409AndTheSameKeyReplays()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var order = await f.ReservedOrderAsync([f.Line(5)]);
        var first = await f.ReleaseRawAsync(order.Id, key: "0190aaaa-0000-7000-8000-000000000001");
        var created = (await first.Content.ReadFromJsonAsync<OutboundOrderDto>(Ct))!;

        var replay = await f.ReleaseRawAsync(order.Id, key: "0190aaaa-0000-7000-8000-000000000001");
        var again = await f.ReleaseRawAsync(order.Id, key: "0190aaaa-0000-7000-8000-000000000002");

        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(created.Id, (await replay.Content.ReadFromJsonAsync<OutboundOrderDto>(Ct))!.Id);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("wms.outbound.already_released", await CodeOfAsync(again));
        using var body = JsonDocument.Parse(await BodyAsync(again));
        Assert.Equal(created.Id, body.RootElement.GetProperty("outboundOrderId").GetGuid());
        Assert.Equal(1L, await ScalarAsync<long>(f.Database, "SELECT count(*) FROM wms.outbound_orders WHERE order_id = @o", ("o", order.Id)));
    }

    [Fact]
    public async Task ReleasingAnOrderTheInventoryAlreadyTookOutIs422()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var order = f.Orders.Add(
            OutboundFixture.Tenant,
            new WmsSourceOrder(
                Guid.CreateVersion7(), "PED-1", "Manual", WmsOrderStatus.Open, WmsOrderFulfillment.NotPrepared, 2, null, null,
                new DateOnly(2026, 11, 28), [new WmsOrderLine(Guid.CreateVersion7(), f.Variant, 3, true)]));
        await f.SeedStateAsync(order.Id, DocumentStockStatus.TakenOutByPrepare, 2);
        var unknown = f.Orders.Add(
            OutboundFixture.Tenant,
            new WmsSourceOrder(
                Guid.CreateVersion7(), "PED-2", "Manual", WmsOrderStatus.Open, WmsOrderFulfillment.NotPrepared, 1, null, null,
                new DateOnly(2026, 11, 28), [new WmsOrderLine(Guid.CreateVersion7(), f.Variant, 3, true)]));

        var tookOut = await f.ReleaseRawAsync(order.Id);
        var neverSeen = await f.ReleaseRawAsync(unknown.Id);

        Assert.Equal((HttpStatusCode)422, tookOut.StatusCode);
        Assert.Equal("wms.outbound.stock_state_invalid", await CodeOfAsync(tookOut));
        using var body = JsonDocument.Parse(await BodyAsync(tookOut));
        Assert.Equal("TakenOutByPrepare", body.RootElement.GetProperty("state").GetString());
        using var none = JsonDocument.Parse(await BodyAsync(neverSeen));
        Assert.Equal("None", none.RootElement.GetProperty("state").GetString());
        Assert.Equal(0L, await ScalarAsync<long>(f.Database, "SELECT count(*) FROM wms.outbound_orders"));
    }

    [Fact]
    public async Task ReleasingWithAPendingOrderChangeIs409()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var order = await f.ReservedOrderAsync([f.Line(5)], version: 1);
        // Quotations ya va por la versión 3 y el consumidor sólo aplicó la 1.
        f.Orders.Update(order.Id, current => current with { Version = 3 });

        var response = await f.ReleaseRawAsync(order.Id);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("wms.outbound.order_event_pending", await CodeOfAsync(response));
        Assert.Equal("Reserved", await f.StateOfAsync(order.Id));
    }

    [Fact]
    public async Task ReleasingAPreparedOrderIs422()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var order = await f.ReservedOrderAsync([f.Line(5)]);
        f.Orders.Update(order.Id, current => current with { Fulfillment = WmsOrderFulfillment.Prepared });

        var response = await f.ReleaseRawAsync(order.Id);

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal("wms.outbound.order_not_releasable", await CodeOfAsync(response));
        using var body = JsonDocument.Parse(await BodyAsync(response));
        Assert.Equal("Open", body.RootElement.GetProperty("status").GetString());
        Assert.Equal("Prepared", body.RootElement.GetProperty("fulfillmentStatus").GetString());
    }

    [Fact]
    public async Task AnUnknownOrderIs404()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var orderId = Guid.CreateVersion7();
        await f.SeedStateAsync(orderId, DocumentStockStatus.Reserved, 1);

        var response = await f.ReleaseRawAsync(orderId);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("wms.outbound.source_order_not_found", await CodeOfAsync(response));
    }

    [Fact]
    public async Task ServiceLinesNeverEnterTheOutboundOrder()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var mixed = await f.ReservedOrderAsync([f.Line(5), f.Line(1, physical: false)]);
        var onlyServices = await f.ReservedOrderAsync([f.Line(1, physical: false)]);

        var dto = await f.ReleaseAsync(mixed.Id);
        var rejected = await f.ReleaseRawAsync(onlyServices.Id);

        Assert.Single(dto.Lines);
        Assert.Equal(5m, dto.Lines[0].QuantityRequested);
        Assert.Equal((HttpStatusCode)422, rejected.StatusCode);
        Assert.Equal("wms.outbound.no_physical_lines", await CodeOfAsync(rejected));
        Assert.Equal("Reserved", await f.StateOfAsync(onlyServices.Id));
    }

    [Fact]
    public async Task ForeignWarehouseIs403()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var order = await f.ReservedOrderAsync([f.Line(5)]);

        var response = await f.ReleaseRawAsync(order.Id, warehouseId: Guid.CreateVersion7());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(response));
        Assert.Equal("Reserved", await f.StateOfAsync(order.Id));
    }

    [Fact]
    public async Task AnInactiveWarehouseIs422()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var order = await f.ReservedOrderAsync([f.Line(5)]);
        await ExecuteAsync(f.Database, "UPDATE wms.warehouses SET is_active = false WHERE id = @w", ("w", f.WarehouseId));

        var response = await f.ReleaseRawAsync(order.Id);

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal("wms.outbound.warehouse_invalid", await CodeOfAsync(response));
    }

    // Spec T5 §7: `warehouse_invalid` también es «sin ubicaciones de picking que asignar». Sólo al liberar: la regla `Auto` puede guardarse
    // antes de que existan las ubicaciones, y el spec no la frena.
    [Fact]
    public async Task AWarehouseWithoutActivePickingLocationsIs422()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var order = await f.ReservedOrderAsync([f.Line(5)]);
        await ExecuteAsync(f.Database, "UPDATE wms.locations SET allows_picking = false WHERE warehouse_id = @w", ("w", f.WarehouseId));

        var response = await f.ReleaseRawAsync(order.Id);

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal("wms.outbound.warehouse_invalid", await CodeOfAsync(response));
        Assert.Equal("Reserved", await f.StateOfAsync(order.Id));
    }

    [Fact]
    public async Task TheReleasableListSaysWhyAnOrderCannotBeReleased()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var reserved = await f.ReservedOrderAsync([f.Line(5)]);
        var unseen = f.Orders.Add(
            OutboundFixture.Tenant,
            new WmsSourceOrder(
                Guid.CreateVersion7(), "PED-X", "Store", WmsOrderStatus.Open, WmsOrderFulfillment.NotPrepared, 1, null, null,
                new DateOnly(2026, 11, 27), [new WmsOrderLine(Guid.CreateVersion7(), f.Variant, 1, true)]));

        var page = (await f.Manager.GetFromJsonAsync<ReleasableOrderPageDto>($"{f.Url}/outbound-orders/releasable", Ct))!;

        Assert.Equal(2, page.TotalCount);
        Assert.Equal("Reserved", page.Items.Single(item => item.OrderId == reserved.Id).StockState);
        Assert.Equal("None", page.Items.Single(item => item.OrderId == unseen.Id).StockState);
    }

    [Fact]
    public async Task ForeignTenantIs403InEveryOutboundRoute()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var order = await f.ReservedOrderAsync([f.Line(5)]);
        var released = await f.ReleaseAsync(order.Id);
        using var foreign = CreateClient(f.Factory, OtherSubjectId, OtherTenantId, AllPermissions);
        var own = f.Url;

        var responses = new List<HttpResponseMessage>
        {
            await foreign.GetAsync($"{own}/outbound-orders/releasable", Ct),
            await foreign.GetAsync($"{own}/outbound-orders", Ct),
            await foreign.GetAsync($"{own}/outbound-orders/{released.Id}", Ct),
            await f.ReleaseRawAsync(order.Id, client: foreign),
            await f.AllocateRawAsync(released.Id, released.Version, foreign),
            await f.CancelRawAsync(released.Id, released.Version, client: foreign),
        };

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode));
        Assert.Equal("Pending", (await f.GetAsync(released.Id)).Status);
    }
}
