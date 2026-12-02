using System.Net.Http.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.Outbound.OutboundPackingApiTests;
using static Modules.Wms.IntegrationTests.Outbound.OutboundPickingApiTests;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Outbound;

/// <summary>Spec T7 §5.7 (D-24) contra el esquema migrado y el ledger real: <c>finish</c> deja un <c>Stage</c> con una línea por placa; confirmar
/// una línea mueve la placa entera, con sus reservas, a un carril <c>Shipping</c>; el pedido queda <c>Staged</c> cuando todas están en carril.</summary>
public sealed class OutboundStagingApiTests
{
    internal static async Task<Guid> LaneAsync(OutboundFixture f, string code = "MUE-01")
    {
        var locations = await ListLocationsAsync(f.Manager, f.WarehouseId);
        var response = await f.Manager.PostAsJsonAsync(
            $"{WmsUrl()}/warehouses/{f.WarehouseId}/locations",
            new LocationRequest(locations.Single(location => location.Code == "A").Id, code, "Bin", "Shipping", false, false, null, null, null, 0, null),
            TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        return (await response.Content.ReadFromJsonAsync<LocationDto>(TestContext.Current.CancellationToken))!.Id;
    }

    /// <summary>El pedido de <paramref name="quantities"/> repartido en una placa por cantidad, empacado y terminado.</summary>
    internal static async Task<(WmsSourceOrder Order, OutboundOrderDto Allocated, HttpClient Packer, IReadOnlyList<Guid> Boxes)> FinishedAsync(
        OutboundFixture f, params decimal[] quantities)
    {
        var (order, allocated, pack, packer) = await ClaimedPackAsync(f, quantities.Sum());
        var boxes = new List<Guid>();
        foreach (var quantity in quantities)
        {
            var (opened, box) = await OpenBoxAsync(packer, pack, f.Packing);
            var packed = await OkAsync(await PackRawAsync(packer, opened, 0, box, quantity));
            pack = await OkAsync(await CloseBoxRawAsync(packer, packed, box));
            boxes.Add(box);
        }

        await OkAsync(await FinishRawAsync(packer, pack));
        return (order, allocated, packer, boxes);
    }

    internal static Task<HttpResponseMessage> StageRawAsync(HttpClient client, TaskDto stage, Guid box, Guid from, Guid lane) =>
        PostKeyedAsync(
            client,
            $"{TasksUrl()}/{stage.Id}/lines/{stage.Lines.Single(line => line.HandlingUnitId == box).Id}/confirm",
            new { leaseToken = stage.LeaseToken, fromLocationId = from, toLocationId = lane, quantity = 1, occurredAt = DateTimeOffset.UtcNow, deviceId = Device });

    [Fact]
    public async Task StagingMovesTheWholeBoxToALane()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var lane = await LaneAsync(f);
        var (_, allocated, packer, boxes) = await FinishedAsync(f, 5);
        using var _p = packer;
        var box = Assert.Single(boxes);

        var stage = await NextAsync(packer, f.WarehouseId);

        Assert.Equal("Stage", stage.Type);
        var line = Assert.Single(stage.Lines);
        Assert.Equal((box, (Guid?)null, f.Packing, (Guid?)null, 1m), (line.HandlingUnitId!.Value, line.VariantId, line.FromLocationId, line.ToLocationId, line.QuantityPlanned));
        Assert.Equal(Modules.Wms.Domain.Inventory.HandlingUnit.CodeOf(box), line.HandlingUnitCode);

        var staged = await OkAsync(await StageRawAsync(packer, stage, box, f.Packing, lane));

        Assert.Equal("Done", staged.Status);
        Assert.Equal(lane, await ScalarAsync<Guid>(f.Database, "SELECT current_location_id FROM wms.handling_units WHERE id = @u", ("u", box)));
        Assert.Equal(
            (5m, 5m, 0m),
            (await ScalarAsync<decimal>(f.Database, "SELECT coalesce(sum(on_hand), 0) FROM wms.stock_balances WHERE handling_unit_id = @u AND location_id = @l", ("u", box), ("l", lane)),
             await ScalarAsync<decimal>(f.Database, "SELECT coalesce(sum(reserved), 0) FROM wms.stock_balances WHERE handling_unit_id = @u AND location_id = @l", ("u", box), ("l", lane)),
             await ScalarAsync<decimal>(f.Database, "SELECT coalesce(sum(on_hand), 0) FROM wms.stock_balances WHERE location_id = @l", ("l", f.Packing))));
        Assert.Equal(
            $"{lane}|{box}",
            await ScalarAsync<string>(
                f.Database,
                "SELECT location_id::text || '|' || handling_unit_id::text FROM wms.reservations WHERE demand_id = @o AND status = 'Open' AND location_id IS NOT NULL",
                ("o", allocated.OrderId)));
        Assert.Equal(1L, await ScalarAsync<long>(f.Database, "SELECT count(*) FROM wms.stock_movements WHERE reason = 'Stage'"));
        Assert.Equal("Staged", Assert.Single((await f.GetAsync(allocated.Id)).Lines[0].Allocations).Kind);
    }

    [Fact]
    public async Task StagingToANonShippingLocationIs422()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, _, packer, boxes) = await FinishedAsync(f, 5);
        using var _p = packer;
        var stage = await NextAsync(packer, f.WarehouseId);

        var response = await StageRawAsync(packer, stage, boxes[0], f.Packing, f.Bin);

        Assert.Equal("wms.task.location_invalid", await CodeOfAsync(response));
        Assert.Equal(
            f.Packing, await ScalarAsync<Guid>(f.Database, "SELECT current_location_id FROM wms.handling_units WHERE id = @u", ("u", boxes[0])));
    }

    [Fact]
    public async Task TheOrderIsStagedWhenEveryBoxIsInALane()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var lane = await LaneAsync(f);
        var other = await LaneAsync(f, "MUE-02");
        var (_, allocated, packer, boxes) = await FinishedAsync(f, 2, 3);
        using var _p = packer;
        var stage = await NextAsync(packer, f.WarehouseId);
        Assert.Equal(2, stage.Lines.Count);

        var half = await OkAsync(await StageRawAsync(packer, stage, boxes[0], f.Packing, lane));
        Assert.Equal("Packed", (await f.GetAsync(allocated.Id)).Status);
        await OkAsync(await StageRawAsync(packer, half, boxes[1], f.Packing, other));

        var outbound = await f.GetAsync(allocated.Id);
        Assert.Equal("Staged", outbound.Status);
        Assert.Equal(["cancel", "dispatch"], outbound.AllowedActions);
    }

    // T7 §5.7 (D-23): una placa que no aparece no es un faltante en T7.
    [Fact]
    public async Task ShortOnAStageIs422()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, _, packer, _) = await FinishedAsync(f, 5);
        using var _p = packer;
        var stage = await NextAsync(packer, f.WarehouseId);

        var response = await PostKeyedAsync(
            packer,
            $"{TasksUrl()}/{stage.Id}/lines/{stage.Lines[0].Id}/short",
            new { leaseToken = stage.LeaseToken, quantityFound = 0, incidentType = "ShortMove", occurredAt = DateTimeOffset.UtcNow, deviceId = Device });

        Assert.Equal("wms.task.invalid_transition", await CodeOfAsync(response));
    }
}
