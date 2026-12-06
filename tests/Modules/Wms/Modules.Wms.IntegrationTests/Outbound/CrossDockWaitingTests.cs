using System.Net.Http.Json;
using System.Text.Json;
using static Modules.Wms.IntegrationTests.Outbound.CrossDockTaskTests;
using static Modules.Wms.IntegrationTests.Outbound.OutboundPickingApiTests;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Outbound;

/// <summary>Spec T8 §5.7 y §6.3: lo que la ficha y el tablero dicen de lo cruzado. Se lee el JSON: los nombres son el contrato.</summary>
public sealed class CrossDockWaitingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<JsonElement> JsonAsync(CrossDockFixture f, string path) =>
        f.Outbound.Manager.GetFromJsonAsync<JsonElement>($"{f.Outbound.Url}/{path}", Ct);

    private static async Task<List<JsonElement>> BoardAsync(CrossDockFixture f) =>
        [.. (await JsonAsync(f, $"tasks/summary?warehouseId={f.Outbound.WarehouseId}")).GetProperty("crossDockWaiting").EnumerateArray()];

    [Fact]
    public async Task TheOrderAllocationShowsKindCrossDock()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var (order, task, client) = await ClaimedAsync(f, 5m);
        using var _c = client;

        Assert.Equal("CrossDock", Assert.Single((await f.Outbound.GetAsync(order.Id)).Lines[0].Allocations).Kind);

        // El muelle es el de la bodega aunque le editen el rol.
        await ExecuteAsync(f.Outbound.Database, "UPDATE wms.locations SET role = 'Storage' WHERE id = @id", ("id", f.Outbound.Setup.Receiving));
        Assert.Equal("CrossDock", Assert.Single((await f.Outbound.GetAsync(order.Id)).Lines[0].Allocations).Kind);

        await OkAsync(await ConfirmRawAsync(client, task, 5m, f.Outbound.Packing));
        Assert.Equal("Picked", Assert.Single((await f.Outbound.GetAsync(order.Id)).Lines[0].Allocations).Kind);
    }

    [Fact]
    public async Task TheBoardListsCrossDockWaitingAfterTheThreshold()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        await f.Outbound.StockAsync(f.Outbound.Bin, 1m);
        var order = await f.ShortOrderAsync(8m);
        await f.ReceiveAsync(5m);
        var (_, client) = await SeedPickerAsync(f.Outbound);
        using var _c = client;
        var pick = await NextAsync(client, f.Outbound.WarehouseId);
        await OkAsync(await TakeRawAsync(client, pick, 0, 1));
        await OkAsync(await DeliverRawAsync(client, pick, f.Outbound.Packing));
        await OkAsync(await ConfirmRawAsync(client, await NextCrossDockAsync(f, client), 5m, f.Outbound.Packing));

        // Dentro del umbral (24 h) no espera.
        Assert.Empty(await BoardAsync(f));
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(f, $"outbound-orders/{order.Id}")).GetProperty("crossDockWaitingSince").ValueKind);

        await ExecuteAsync(f.Outbound.Database, "UPDATE wms.tasks SET completed_at = now() - interval '25 hours' WHERE type = 'CrossDock'");

        var waiting = Assert.Single(await BoardAsync(f));
        Assert.Equal(
            (order.Id, order.OrderNumber, "Short", 5m),
            (waiting.GetProperty("outboundOrderId").GetGuid(), waiting.GetProperty("orderNumber").GetString(),
             waiting.GetProperty("status").GetString(), waiting.GetProperty("quantity").GetDecimal()));
        var since = waiting.GetProperty("since").GetDateTimeOffset();
        Assert.Equal(since, (await JsonAsync(f, $"outbound-orders/{order.Id}")).GetProperty("crossDockWaitingSince").GetDateTimeOffset());
        Assert.Equal(
            since, (await JsonAsync(f, "outbound-orders")).GetProperty("items")[0].GetProperty("crossDockWaitingSince").GetDateTimeOffset());

        // El umbral es el de la bodega, y un pedido cancelado ya no espera.
        await ExecuteAsync(f.Outbound.Database, "UPDATE wms.warehouses SET cross_dock_max_wait_hours = 48");
        Assert.Empty(await BoardAsync(f));
        await ExecuteAsync(f.Outbound.Database, "UPDATE wms.warehouses SET cross_dock_max_wait_hours = 1");
        Assert.Single(await BoardAsync(f));
        Assert.True((await f.Outbound.CancelRawAsync(order.Id, (await f.Outbound.GetAsync(order.Id)).Version)).IsSuccessStatusCode);
        Assert.Empty(await BoardAsync(f));
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(f, $"outbound-orders/{order.Id}")).GetProperty("crossDockWaitingSince").ValueKind);
    }

    // Plan V-11: un CrossDock que cerró sin llevar nada a empaque no deja nada esperando.
    [Fact]
    public async Task ACrossDockThatMovedNothingDoesNotWait()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var (order, task, client) = await ClaimedAsync(f, 5m);
        using var _c = client;
        await OkAsync(await ShortRawAsync(client, task, 0m));
        Assert.Equal("Done", (await GetAsync(f.Outbound.Manager, task.Id)).Status);
        await ExecuteAsync(f.Outbound.Database, "UPDATE wms.tasks SET completed_at = now() - interval '25 hours' WHERE type = 'CrossDock'");

        Assert.Empty(await BoardAsync(f));
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(f, $"outbound-orders/{order.Id}")).GetProperty("crossDockWaitingSince").ValueKind);
    }

    // Riesgo T8 #6 y spec §5.7: lo cruzado que ya está en una caja abierta en la estación sigue esperando mientras el empaque no termina. La
    // cantidad sigue contando sólo lo suelto.
    [Fact]
    public async Task CrossDockedStockBoxedInAnUnfinishedPackStillWaits()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var (order, task, client) = await ClaimedAsync(f, 5m);
        using var _c = client;
        await OkAsync(await ConfirmRawAsync(client, task, 5m, f.Outbound.Packing));
        var (_, packer) = await OutboundPackingApiTests.SeedPackerAsync(f.Outbound);
        using var _k = packer;
        var (pack, box) = await OutboundPackingApiTests.OpenBoxAsync(packer, await NextAsync(packer, f.Outbound.WarehouseId), f.Outbound.Packing);
        await OkAsync(await OutboundPackingApiTests.PackRawAsync(packer, pack, 0, box, 5));
        Assert.Equal("Picked", (await f.Outbound.GetAsync(order.Id)).Status);

        await ExecuteAsync(f.Outbound.Database, "UPDATE wms.tasks SET completed_at = now() - interval '25 hours' WHERE type = 'CrossDock'");

        var waiting = Assert.Single(await BoardAsync(f));
        Assert.Equal((order.Id, 0m), (waiting.GetProperty("outboundOrderId").GetGuid(), waiting.GetProperty("quantity").GetDecimal()));
        Assert.Equal(
            waiting.GetProperty("since").GetDateTimeOffset(),
            (await JsonAsync(f, $"outbound-orders/{order.Id}")).GetProperty("crossDockWaitingSince").GetDateTimeOffset());
    }

    // Riesgo T8 #6: el empaque declaró faltante lo cruzado y lo soltó de la estación. El pedido sigue sin empacar, pero ya no hay nada cruzado
    // esperando: ni el tablero lo lista con cantidad 0 ni la ficha dice que espera.
    [Fact]
    public async Task CrossDockedStockThatNoLongerWaitsInTheStationIsNotListed()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var (order, task, client) = await ClaimedAsync(f, 5m);
        using var _c = client;
        await OkAsync(await ConfirmRawAsync(client, task, 5m, f.Outbound.Packing));
        var (_, packer) = await OutboundPackingApiTests.SeedPackerAsync(f.Outbound);
        using var _k = packer;
        var pack = await NextAsync(packer, f.Outbound.WarehouseId);
        Assert.Equal("Pack", pack.Type);
        await OkAsync(await ShortRawAsync(packer, pack, 0, 0m, "PackShort"));
        Assert.Equal("Short", (await f.Outbound.GetAsync(order.Id)).Status);

        await ExecuteAsync(f.Outbound.Database, "UPDATE wms.tasks SET completed_at = now() - interval '25 hours' WHERE type = 'CrossDock'");

        Assert.Empty(await BoardAsync(f));
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(f, $"outbound-orders/{order.Id}")).GetProperty("crossDockWaitingSince").ValueKind);
    }
}
