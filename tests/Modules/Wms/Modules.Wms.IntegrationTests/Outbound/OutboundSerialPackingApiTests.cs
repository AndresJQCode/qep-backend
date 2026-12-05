using System.Net;
using System.Net.Http.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.Outbound.OutboundDispatchApiTests;
using static Modules.Wms.IntegrationTests.Outbound.OutboundPackingApiTests;
using static Modules.Wms.IntegrationTests.Outbound.OutboundPickingApiTests;
using static Modules.Wms.IntegrationTests.Outbound.OutboundStagingApiTests;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Outbound;

/// <summary>Spec serie R5 (§6.5 y §6.6) contra el esquema migrado: el empaque escanea las series de la estación y las deja con la placa, el
/// desempaque sólo saca series de esa placa, y el <c>Stage</c> y el despacho mueven la placa con sus series sin escanear (expansión del ledger).
/// La ficha del pedido despachado dice qué series salieron.</summary>
public sealed class OutboundSerialPackingApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Las series recogidas y entregadas en la estación, con el <c>Pack</c> del pedido reclamado por un empacador.</summary>
    private static async Task<(OutboundOrderDto Allocated, TaskDto Pack, HttpClient Packer)> SerialPackAsync(
        OutboundFixture f, params string[] serials)
    {
        await SetTrackingAsync(f.Manager, f.Variant, "Serial");
        foreach (var serial in serials)
        {
            await ReceiveSerialAsync(f.Factory, f.Setup, serial, f.Bin);
        }

        var (_, allocated, pick, picker) = await ClaimedPickAsync(f, serials.Length, stock: 0);
        using (picker)
        {
            await OkAsync(await PostKeyedAsync(
                picker,
                $"{TasksUrl()}/{pick.Id}/lines/{pick.Lines[0].Id}/take",
                new
                {
                    leaseToken = pick.LeaseToken,
                    fromLocationId = pick.Lines[0].FromLocationId,
                    quantity = serials.Length,
                    occurredAt = DateTimeOffset.UtcNow,
                    deviceId = Device,
                    serials,
                }));
            await OkAsync(await DeliverRawAsync(picker, pick, f.Packing));
        }

        var (_, packer) = await SeedPackerAsync(f);
        var pack = await NextAsync(packer, f.WarehouseId);
        Assert.Equal("Pack", pack.Type);
        return (allocated, pack, packer);
    }

    private static Task<HttpResponseMessage> PackSerialsAsync(HttpClient client, TaskDto task, Guid box, params string[] serials) =>
        PostKeyedAsync(
            client,
            $"{TasksUrl()}/{task.Id}/lines/{task.Lines[0].Id}/pack",
            new { leaseToken = task.LeaseToken, handlingUnitId = box, quantity = serials.Length, occurredAt = DateTimeOffset.UtcNow, deviceId = Device, serials });

    private static Task<HttpResponseMessage> UnpackSerialsAsync(HttpClient client, TaskDto task, Guid box, params string[] serials) =>
        PostKeyedAsync(
            client,
            $"{TasksUrl()}/{task.Id}/lines/{task.Lines[0].Id}/unpack",
            new { leaseToken = task.LeaseToken, handlingUnitId = box, quantity = serials.Length, occurredAt = DateTimeOffset.UtcNow, deviceId = Device, serials });

    private static Task<string> WhereIsAsync(OutboundFixture f, string serial) =>
        ScalarAsync<string>(
            f.Database,
            """
            SELECT l.role || '|' || coalesce(su.handling_unit_id::text, '-')
            FROM wms.serial_units su JOIN wms.locations l ON l.id = su.current_location_id WHERE su.serial = @s
            """,
            ("s", serial));

    /// <summary>Todo en una placa, cerrada, terminado y alistado en un carril.</summary>
    private static async Task<(OutboundOrderDto Allocated, Guid Box, Guid Lane)> StagedSerialsAsync(OutboundFixture f, params string[] serials)
    {
        var lane = await LaneAsync(f);
        var (allocated, pack, packer) = await SerialPackAsync(f, serials);
        using var _p = packer;
        var (opened, box) = await OpenBoxAsync(packer, pack, f.Packing);
        var packed = await OkAsync(await PackSerialsAsync(packer, opened, box, serials));
        var closed = await OkAsync(await CloseBoxRawAsync(packer, packed, box));
        await OkAsync(await FinishRawAsync(packer, closed));
        var stage = await NextAsync(packer, f.WarehouseId);
        Assert.Equal("Stage", stage.Type);
        await OkAsync(await StageRawAsync(packer, stage, box, f.Packing, lane));
        return (allocated, box, lane);
    }

    private static async Task<OutboundOrderDto> DispatchAsync(OutboundFixture f, OutboundOrderDto allocated, Guid box)
    {
        var (_, dispatcher) = await SeedDispatcherAsync(f);
        using var _d = dispatcher;
        var response = await DispatchRawAsync(f, dispatcher, allocated.Id, (await f.GetAsync(allocated.Id)).Version, [box]);
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        return (await response.Content.ReadFromJsonAsync<OutboundOrderDto>(Ct))!;
    }

    [Fact]
    public async Task PackPutsTheScannedSerialsInThePlaca()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, pack, packer) = await SerialPackAsync(f, "S-1", "S-2", "S-3");
        using var _p = packer;
        var (opened, box) = await OpenBoxAsync(packer, pack, f.Packing);

        var withoutSerials = await PackRawAsync(packer, opened, 0, box, 2);
        var packed = await OkAsync(await PackSerialsAsync(packer, opened, box, "S-2", "S-1"));

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "wms.serial.required"), (withoutSerials.StatusCode, await CodeOfAsync(withoutSerials)));
        Assert.Equal(["S-1", "S-2"], Assert.Single(packed.HandlingUnits!.Single(unit => unit.Id == box).Contents).Serials);
        Assert.Equal(
            ($"Packing|{box}", $"Packing|{box}", "Packing|-"),
            (await WhereIsAsync(f, "S-1"), await WhereIsAsync(f, "S-2"), await WhereIsAsync(f, "S-3")));
    }

    [Fact]
    public async Task UnpackRequiresSerialsFromThatPlaca()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, pack, packer) = await SerialPackAsync(f, "S-1", "S-2", "S-3");
        using var _p = packer;
        var (opened, box) = await OpenBoxAsync(packer, pack, f.Packing);
        var packed = await OkAsync(await PackSerialsAsync(packer, opened, box, "S-1", "S-2"));

        var loose = await UnpackSerialsAsync(packer, packed, box, "S-3");
        var unpacked = await OkAsync(await UnpackSerialsAsync(packer, packed, box, "S-1"));

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "wms.serial.not_at_location"), (loose.StatusCode, await CodeOfAsync(loose)));
        Assert.Equal(("Packing|-", $"Packing|{box}"), (await WhereIsAsync(f, "S-1"), await WhereIsAsync(f, "S-2")));
        Assert.Equal(["S-2"], Assert.Single(unpacked.HandlingUnits!.Single(unit => unit.Id == box).Contents).Serials);
    }

    [Fact]
    public async Task StageMovesThePlacaWithItsSerials()
    {
        await using var f = await OutboundFixture.CreateAsync();

        var (_, box, _) = await StagedSerialsAsync(f, "S-1", "S-2");

        Assert.Equal(($"Shipping|{box}", $"Shipping|{box}"), (await WhereIsAsync(f, "S-1"), await WhereIsAsync(f, "S-2")));
        Assert.Equal(
            2L,
            await ScalarAsync<long>(f.Database, "SELECT count(*) FROM wms.stock_movements WHERE reason = 'Stage' AND quantity = 1 AND serial_unit_id IS NOT NULL"));
    }

    [Fact]
    public async Task DispatchSendsEverySerialToCustomer()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (allocated, box, _) = await StagedSerialsAsync(f, "S-1", "S-2");

        await DispatchAsync(f, allocated, box);

        Assert.Equal(("Customer|-", "Customer|-"), (await WhereIsAsync(f, "S-1"), await WhereIsAsync(f, "S-2")));
    }

    [Fact]
    public async Task ShippedSerialsAppearOnTheOrder()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (allocated, box, _) = await StagedSerialsAsync(f, "S-2", "S-1");

        var dispatched = await DispatchAsync(f, allocated, box);

        Assert.Equal(["S-1", "S-2"], dispatched.Lines[0].ShippedSerials);
        Assert.Equal(["S-1", "S-2"], (await f.GetAsync(allocated.Id)).Lines[0].ShippedSerials);
        Assert.Empty((await f.GetAsync(allocated.Id)).HandlingUnits!.SelectMany(unit => unit.Contents));
    }

    /// <summary>Spec serie §6.6: cancelar un pedido alistado genera el <c>Putaway</c> de devolución de la placa desde el carril (T7 §5.11), y
    /// confirmarlo sin escanear lleva la placa entera con sus series al bin, sueltas (§5.4: la placa viaja con sus series).</summary>
    [Fact]
    public async Task CancelledOrderReturnsThePlacaWithItsSerials()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (allocated, box, _) = await StagedSerialsAsync(f, "S-1", "S-2");
        var cancelled = await f.CancelRawAsync(allocated.Id, (await f.GetAsync(allocated.Id)).Version);
        Assert.True(cancelled.IsSuccessStatusCode, await BodyAsync(cancelled));

        await OutboundReturnsApiTests.ConfirmReturnAsync(f, box);

        var (first, second) = (await WhereIsAsync(f, "S-1"), await WhereIsAsync(f, "S-2"));
        Assert.Equal((first, true), (second, first.EndsWith("|-", StringComparison.Ordinal)));
        Assert.Equal(
            2L,
            await ScalarAsync<long>(
                f.Database,
                """
                SELECT count(*) FROM wms.serial_units su JOIN wms.locations l ON l.id = su.current_location_id
                WHERE su.serial IN ('S-1', 'S-2') AND su.handling_unit_id IS NULL AND l.allows_storage AND l.role <> 'Shipping'
                """));
        Assert.Equal("Closed", await ScalarAsync<string>(f.Database, "SELECT status FROM wms.handling_units WHERE id = @u", ("u", box)));
    }
}
