using System.Net;
using System.Net.Http.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.Outbound.OutboundPackingApiTests;
using static Modules.Wms.IntegrationTests.Outbound.OutboundPickingApiTests;
using static Modules.Wms.IntegrationTests.Outbound.OutboundStagingApiTests;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Outbound;

/// <summary>Spec T7 §5.2 y §5.8 contra el esquema migrado y el ledger real: el despacho (SK, <c>wms.shipment.dispatch</c>) es la única salida del
/// ledger de un pedido de salida, con documento <c>OutboundOrder</c>, consume las reservas y cierra las placas; el <c>prepared</c> que Quotations
/// publica con <c>WmsPacking</c> no mueve nada en el inventario básico.</summary>
public sealed class OutboundDispatchApiTests
{
    internal const string DispatcherSubject = "01900000-0000-7000-8000-000000000008";

    /// <summary>Quien despacha: lee documentos y tiene <c>wms.shipment.dispatch</c> (el administrador de las pruebas no lo trae).</summary>
    internal static Task<(Guid MemberId, HttpClient Client)> SeedDispatcherAsync(OutboundFixture f) =>
        SeedMemberAsync(f.Factory, DispatcherSubject, WmsPermissions.DocumentRead, WmsPermissions.ShipmentDispatch);

    internal static Task<HttpResponseMessage> DispatchRawAsync(
        OutboundFixture f, HttpClient client, Guid id, long version, IReadOnlyList<Guid> boxes, string? carrier = null, string? tracking = null) =>
        client.PostAsJsonAsync(
            $"{f.Url}/outbound-orders/{id}/dispatch",
            new { version, handlingUnitIds = boxes, carrierName = carrier, trackingNumber = tracking, occurredAt = DateTimeOffset.UtcNow, deviceId = Device },
            TestContext.Current.CancellationToken);

    private static async Task<OutboundOrderDto> ReadOrderAsync(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        return (await response.Content.ReadFromJsonAsync<OutboundOrderDto>(TestContext.Current.CancellationToken))!;
    }

    /// <summary>Lo empacado, alistado en un carril y listo para despachar.</summary>
    private static async Task<(WmsSourceOrder Order, OutboundOrderDto Outbound, IReadOnlyList<Guid> Boxes, Guid Lane)> StagedAsync(
        OutboundFixture f, params decimal[] quantities)
    {
        var lane = await LaneAsync(f);
        var (order, allocated, packer, boxes) = await FinishedAsync(f, quantities);
        using var _p = packer;
        var stage = await NextAsync(packer, f.WarehouseId);
        foreach (var box in boxes)
        {
            stage = await OkAsync(await StageRawAsync(packer, stage, box, f.Packing, lane));
        }

        var outbound = await f.GetAsync(allocated.Id);
        Assert.Equal("Staged", outbound.Status);
        return (order, outbound, boxes, lane);
    }

    private static Task<long> MovementsAsync(OutboundFixture f, string documentType, string reason = "Ship") =>
        ScalarAsync<long>(
            f.Database,
            "SELECT count(*) FROM wms.stock_movements WHERE document_type = @d AND reason = @r",
            ("d", documentType),
            ("r", reason));

    [Fact]
    public async Task APackedOrderIsPreparedWithWmsPackingAndTheBasicInventoryDoesNotTakeItOut()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (order, allocated, packer, _) = await FinishedAsync(f, 5);
        using var _p = packer;
        var onHand = await ScalarAsync<decimal>(f.Database, "SELECT coalesce(sum(on_hand), 0) FROM wms.stock_balances WHERE tenant_id = @t", ("t", OutboundFixture.Tenant));
        Assert.Equal(
            1L, await ScalarAsync<long>(f.Database, "SELECT count(*) FROM platform.outbox_messages WHERE event_name = 'wms.outbound.packed.v1'"));

        // Lo que Quotations publica al consumir wms.outbound.packed.v1 (WmsOrderPackedConsumerTests lo prueba de su lado).
        await f.ApplyEventAsync(
            "quotations.order.prepared.v1",
            order.Id,
            order.Version + 1,
            new Dictionary<string, object?> { ["origin"] = "WmsPacking", ["lines"] = OutboundFixture.EventLines(order) });

        Assert.Equal("HandedToOutbound", await f.StateOfAsync(order.Id));
        Assert.Equal(0L, await MovementsAsync(f, "Order"));
        Assert.Equal(
            onHand, await ScalarAsync<decimal>(f.Database, "SELECT coalesce(sum(on_hand), 0) FROM wms.stock_balances WHERE tenant_id = @t", ("t", OutboundFixture.Tenant)));
        Assert.Equal("Packed", (await f.GetAsync(allocated.Id)).Status);
    }

    // G3 (owner, 2026-12-02): la mercancía ya salió. Anular en Quotations un pedido despachado no puede trabar los eventos del pedido: se
    // ignora, queda en el log y el pedido de salida sigue Shipped. La devolución física es otro flujo.
    [Fact]
    public async Task ACancelledEventAfterDispatchIsIgnored()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, dispatcher) = await SeedDispatcherAsync(f);
        using var _d = dispatcher;
        var (order, outbound, boxes, _) = await StagedAsync(f, 5);
        var shipped = await ReadOrderAsync(await DispatchRawAsync(f, dispatcher, outbound.Id, outbound.Version, boxes));

        await f.ApplyEventAsync(
            "quotations.order.cancelled.v1", order.Id, order.Version + 1, new Dictionary<string, object?> { ["source"] = "Shopify" });

        var after = await f.GetAsync(outbound.Id);
        Assert.Equal(("Shipped", shipped.Version), (after.Status, after.Version));
        Assert.Equal(0, await CountAuditEntriesAsync(f.Factory, "wms.outbound.cancelled", outbound.Id.ToString()));
        Assert.Equal(1L, await MovementsAsync(f, "OutboundOrder"));
    }

    [Fact]
    public async Task DispatchIsTheOnlyLedgerExitOfAnOutboundOrder()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, dispatcher) = await SeedDispatcherAsync(f);
        using var _d = dispatcher;
        var (order, outbound, boxes, _) = await StagedAsync(f, 5);
        await f.ApplyEventAsync(
            "quotations.order.prepared.v1",
            order.Id,
            order.Version + 1,
            new Dictionary<string, object?> { ["origin"] = "WmsPacking", ["lines"] = OutboundFixture.EventLines(order) });

        var shipped = await ReadOrderAsync(await DispatchRawAsync(f, dispatcher, outbound.Id, outbound.Version, boxes));

        Assert.Equal("Shipped", shipped.Status);
        Assert.Equal(1L, await MovementsAsync(f, "OutboundOrder"));
        Assert.Equal(0L, await MovementsAsync(f, "Order"));
        Assert.Equal(
            1L,
            await ScalarAsync<long>(
                f.Database,
                """
                SELECT count(*) FROM wms.stock_movements m JOIN wms.locations l ON l.id = m.to_location_id
                WHERE l.role = 'Customer' AND m.document_type = 'OutboundOrder' AND m.document_id = @o AND trim_scale(m.quantity) = 5
                """,
                ("o", outbound.Id)));
        Assert.Equal("HandedToOutbound", await f.StateOfAsync(order.Id));
    }

    [Fact]
    public async Task DispatchConsumesTheReservationsAndClosesTheBoxes()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, dispatcher) = await SeedDispatcherAsync(f);
        using var _d = dispatcher;
        var (order, outbound, boxes, lane) = await StagedAsync(f, 2, 3);

        var shipped = await ReadOrderAsync(await DispatchRawAsync(f, dispatcher, outbound.Id, outbound.Version, boxes, " Servientrega ", "GUIA-77"));

        Assert.Equal(("Shipped", "Servientrega"), (shipped.Status, shipped.CarrierName));
        Assert.Equal("Consumed:2,Consumed:3", await ScalarAsync<string>(
            f.Database,
            "SELECT string_agg(status || ':' || trim_scale(quantity)::text, ',' ORDER BY quantity) FROM wms.reservations WHERE demand_id = @d AND location_id IS NOT NULL",
            ("d", order.Id)));
        Assert.Equal(2L, await ScalarAsync<long>(
            f.Database, "SELECT count(*) FROM wms.handling_units WHERE id = ANY(@u) AND status = 'Closed' AND closed_at IS NOT NULL", ("u", boxes.ToArray())));
        Assert.Equal(0m, await ScalarAsync<decimal>(
            f.Database, "SELECT coalesce(sum(on_hand) + sum(reserved), 0) FROM wms.stock_balances WHERE location_id = @l", ("l", lane)));
        Assert.Equal(
            "GUIA-77|t",
            await ScalarAsync<string>(
                f.Database, "SELECT tracking_number || '|' || (shipped_at IS NOT NULL AND shipped_by IS NOT NULL)::text::char(1) FROM wms.outbound_orders WHERE id = @o", ("o", outbound.Id)));
        var payload = await ScalarAsync<string>(
            f.Database, "SELECT payload::text FROM platform.outbox_messages WHERE event_name = 'wms.shipment.dispatched.v1'");
        using var json = System.Text.Json.JsonDocument.Parse(payload);
        var root = json.RootElement;
        Assert.Equal(
            (outbound.Id, order.Id, 2, "Servientrega", "GUIA-77", false),
            (root.GetProperty("outboundOrderId").GetGuid(), root.GetProperty("orderId").GetGuid(), root.GetProperty("handlingUnitCount").GetInt32(),
             root.GetProperty("carrierName").GetString(), root.GetProperty("trackingNumber").GetString(), root.GetProperty("partial").GetBoolean()));
        Assert.Equal(1, await CountAuditEntriesAsync(f.Factory, "wms.outbound.dispatched", outbound.Id.ToString()));
    }

    [Fact]
    public async Task DispatchWithMissingOrExtraBoxesIs422()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, dispatcher) = await SeedDispatcherAsync(f);
        using var _d = dispatcher;
        var (_, outbound, boxes, _) = await StagedAsync(f, 2, 3);
        var stranger = Guid.CreateVersion7();

        var missing = await DispatchRawAsync(f, dispatcher, outbound.Id, outbound.Version, [boxes[0]]);
        var extra = await DispatchRawAsync(f, dispatcher, outbound.Id, outbound.Version, [.. boxes, stranger]);

        Assert.Equal("wms.outbound.dispatch_mismatch", await CodeOfAsync(missing));
        Assert.Equal(boxes[1], (await ProblemOfAsync(missing)).GetProperty("missing").EnumerateArray().Single().GetGuid());
        Assert.Equal("wms.outbound.dispatch_mismatch", await CodeOfAsync(extra));
        Assert.Equal(stranger, (await ProblemOfAsync(extra)).GetProperty("extra").EnumerateArray().Single().GetGuid());
        Assert.Equal("Staged", (await f.GetAsync(outbound.Id)).Status);
        Assert.Equal(0L, await MovementsAsync(f, "OutboundOrder"));
    }

    [Fact]
    public async Task DispatchFromPackingCancelsTheOpenStage()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, dispatcher) = await SeedDispatcherAsync(f);
        using var _d = dispatcher;
        var (_, allocated, packer, boxes) = await FinishedAsync(f, 5);
        using var _p = packer;
        var outbound = await f.GetAsync(allocated.Id);
        Assert.Equal(["cancel", "dispatch"], outbound.AllowedActions);

        var shipped = await ReadOrderAsync(await DispatchRawAsync(f, dispatcher, outbound.Id, outbound.Version, boxes));

        Assert.Equal("Shipped", shipped.Status);
        Assert.Equal(
            "Cancelled", await ScalarAsync<string>(f.Database, "SELECT status FROM wms.tasks WHERE type = 'Stage' AND source_id = @o", ("o", outbound.Id)));
        Assert.Equal(
            "Cancelled", await ScalarAsync<string>(f.Database, "SELECT l.line_status FROM wms.task_lines l JOIN wms.tasks t ON t.id = l.task_id WHERE t.type = 'Stage'"));
        Assert.Equal(1L, await MovementsAsync(f, "OutboundOrder"));
        Assert.Equal(0L, await MovementsAsync(f, "Task", "Stage"));
    }

    [Fact]
    public async Task DispatchIsServerKeyedByVersion()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, dispatcher) = await SeedDispatcherAsync(f);
        using var _d = dispatcher;
        var (_, outbound, boxes, _) = await StagedAsync(f, 5);

        var stale = await DispatchRawAsync(f, dispatcher, outbound.Id, outbound.Version - 1, boxes);
        var first = await DispatchRawAsync(f, dispatcher, outbound.Id, outbound.Version, boxes);
        var again = await DispatchRawAsync(f, dispatcher, outbound.Id, outbound.Version, boxes);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (first.StatusCode, again.StatusCode));
        Assert.Equal((await ReadOrderAsync(first)).Version, (await ReadOrderAsync(again)).Version);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal(1L, await MovementsAsync(f, "OutboundOrder"));
    }

    [Fact]
    public async Task DispatchKeepsTheNegativeBrake()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, dispatcher) = await SeedDispatcherAsync(f);
        using var _d = dispatcher;
        var (_, outbound, boxes, _) = await StagedAsync(f, 5);

        await ReadOrderAsync(await DispatchRawAsync(f, dispatcher, outbound.Id, outbound.Version, boxes));

        // D-3: la salida lleva el documento OutboundOrder, que no es una salida por venta (IsSaleDebit sólo admite Order y PosSale): el ledger
        // la frena con DebitAsync como a cualquier movimiento. Con reserved <= on_hand (CK de stock_balances) y las reservas cuadradas, no hay
        // forma de armar un despacho que pase de lo que hay sin descuadrar la reserva: lo observable es el documento y ningún saldo físico negativo.
        Assert.Equal(
            "OutboundOrder",
            await ScalarAsync<string>(f.Database, "SELECT DISTINCT document_type FROM wms.stock_movements WHERE reason = 'Ship'"));
        Assert.Equal(0L, await ScalarAsync<long>(f.Database, "SELECT count(*) FROM wms.stock_balances WHERE on_hand < 0 AND NOT allows_negative"));
    }

    [Fact]
    public async Task DispatchWithoutThePermissionIs403()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, outbound, boxes, _) = await StagedAsync(f, 5);
        var (_, stranger) = await SeedMemberAsync(
            f.Factory, "01900000-0000-7000-8000-000000000009", WmsPermissions.DocumentRead, WmsPermissions.PackPerform, WmsPermissions.OutboundManage);
        using var _s = stranger;

        var response = await DispatchRawAsync(f, stranger, outbound.Id, outbound.Version, boxes);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // T7 §6.3 (contrato que T7a dejó para T7b): la ficha trae sus placas vivas, el despacho y si es parcial; el resumen, cuántas placas.
    [Fact]
    public async Task TheOrderShowsItsBoxesShippingAndPartial()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (dispatcherId, dispatcher) = await SeedDispatcherAsync(f);
        using var _d = dispatcher;
        var (_, outbound, boxes, lane) = await StagedAsync(f, 2, 3);

        Assert.Equal(boxes.Order(), outbound.HandlingUnits!.Select(unit => unit.Id).Order());
        Assert.All(outbound.HandlingUnits!, unit => Assert.Equal((lane, "Active"), (unit.LocationId, unit.Status)));
        Assert.Equal(5m, outbound.HandlingUnits!.Sum(unit => unit.Contents.Sum(content => content.Quantity)));
        Assert.False(outbound.Partial);
        Assert.Equal(0m, outbound.Lines[0].QuantityWaived);
        var listed = await f.Manager.GetFromJsonAsync<OutboundOrderPageDto>($"{f.Url}/outbound-orders", TestContext.Current.CancellationToken);
        var row = Assert.Single(listed!.Items, item => item.Id == outbound.Id);
        Assert.Equal((2, false, (DateTimeOffset?)null), (row.HandlingUnitCount, row.Partial, row.ShippedAt));

        var shipped = await ReadOrderAsync(await DispatchRawAsync(f, dispatcher, outbound.Id, outbound.Version, boxes, tracking: "GUIA-9"));

        Assert.Equal(("GUIA-9", (Guid?)dispatcherId), (shipped.TrackingNumber, shipped.ShippedBy));
        Assert.NotNull(shipped.ShippedAt);
        Assert.False(string.IsNullOrEmpty(shipped.ShippedByName));
        Assert.Empty(shipped.HandlingUnits!);
    }
}
