using System.Net;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.Outbound.OutboundPickingApiTests;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Outbound;

/// <summary>Spec serie R4 (§6.3 y §6.4) contra el esquema migrado: una variante por serie se asigna como una sin lote, la toma escanea las
/// series del bin, la mano sabe qué series lleva cada <c>Pick</c> y la entrega mueve exactamente esas.</summary>
public sealed class OutboundSerialPickingApiTests
{
    /// <summary>Una variante por serie con esas series sueltas y disponibles en el bin de picking.</summary>
    private static async Task SerialsInBinAsync(OutboundFixture f, params string[] serials)
    {
        await SetTrackingAsync(f.Manager, f.Variant, "Serial");
        foreach (var serial in serials)
        {
            await ReceiveSerialAsync(f.Factory, f.Setup, serial, f.Bin);
        }
    }

    private static Task<HttpResponseMessage> TakeSerialsAsync(HttpClient client, TaskDto task, params string[] serials) =>
        PostKeyedAsync(
            client,
            $"{TasksUrl()}/{task.Id}/lines/{task.Lines[0].Id}/take",
            new
            {
                leaseToken = task.LeaseToken,
                fromLocationId = task.Lines[0].FromLocationId,
                quantity = serials.Length,
                occurredAt = DateTimeOffset.UtcNow,
                deviceId = Device,
                serials,
            });

    private static Task<Guid> LocationOfAsync(OutboundFixture f, string serial) =>
        ScalarAsync<Guid>(f.Database, "SELECT current_location_id FROM wms.serial_units WHERE serial = @s", ("s", serial));

    [Fact]
    public async Task SerialVariantIsAllocatedFromLooseStock()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await SerialsInBinAsync(f, "S-1", "S-2");

        var (_, allocated) = await AllocatedAsync(f, quantity: 2, stock: 0);

        Assert.Equal(2m, await f.ReservedAtAsync(f.Bin));
        Assert.Equal(2m, allocated.Lines[0].QuantityAllocated);
    }

    [Fact]
    public async Task TakeMovesTheScannedSerialsToHandling()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await SerialsInBinAsync(f, "S-1", "S-2", "S-3");
        var (_, _, pick, picker) = await ClaimedPickAsync(f, quantity: 2, stock: 0);
        using var _p = picker;

        var withoutSerials = await TakeRawAsync(picker, pick, 0, 2);
        var taken = await OkAsync(await TakeSerialsAsync(picker, pick, "S-3", "S-1"));

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "wms.serial.required"), (withoutSerials.StatusCode, await CodeOfAsync(withoutSerials)));
        Assert.Equal(["S-1", "S-3"], taken.Lines[0].SerialsInHand);
        Assert.Equal((f.Handling, f.Handling, f.Bin), (await LocationOfAsync(f, "S-1"), await LocationOfAsync(f, "S-3"), await LocationOfAsync(f, "S-2")));
        Assert.Equal(2m, await f.ReservedAtAsync(f.Handling));
    }

    [Fact]
    public async Task DeliverMovesExactlyTheSerialsInHand()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await SerialsInBinAsync(f, "S-1", "S-2", "S-3");
        var (_, _, pick, picker) = await ClaimedPickAsync(f, quantity: 2, stock: 0);
        using var _p = picker;
        await OkAsync(await TakeSerialsAsync(picker, pick, "S-1"));
        await OkAsync(await TakeSerialsAsync(picker, pick, "S-3"));

        var delivered = await OkAsync(await DeliverRawAsync(picker, pick, f.Packing));

        Assert.Equal(("Done", 0m), (delivered.Status, delivered.QuantityInHand));
        Assert.Empty(delivered.Lines[0].SerialsInHand);
        Assert.Equal(
            (f.Packing, f.Packing, f.Bin),
            (await LocationOfAsync(f, "S-1"), await LocationOfAsync(f, "S-3"), await LocationOfAsync(f, "S-2")));
        Assert.Equal(
            2L,
            await ScalarAsync<long>(
                f.Database,
                "SELECT count(*) FROM wms.stock_movements WHERE to_location_id = @l AND quantity = 1 AND serial_unit_id IS NOT NULL",
                ("l", f.Packing)));
    }

    [Fact]
    public async Task TwoPicksInHandlingKeepTheirOwnSerials()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await SerialsInBinAsync(f, "S-1", "S-2");
        await AllocatedAsync(f, quantity: 1, stock: 0);
        await AllocatedAsync(f, quantity: 1, stock: 0);
        var (_, first) = await SeedPickerAsync(f);
        var (_, second) = await SeedPickerAsync(f, SecondOperatorSubject);
        using var _f = first;
        using var _s = second;
        var firstPick = await NextAsync(first, f.WarehouseId);
        var secondPick = await NextAsync(second, f.WarehouseId);
        Assert.NotEqual(firstPick.Id, secondPick.Id);

        var firstTaken = await OkAsync(await TakeSerialsAsync(first, firstPick, "S-2"));
        var secondTaken = await OkAsync(await TakeSerialsAsync(second, secondPick, "S-1"));
        await OkAsync(await DeliverRawAsync(first, firstPick, f.Packing));

        Assert.Equal(["S-2"], firstTaken.Lines[0].SerialsInHand);
        Assert.Equal(["S-1"], secondTaken.Lines[0].SerialsInHand);
        Assert.Equal((f.Packing, f.Handling), (await LocationOfAsync(f, "S-2"), await LocationOfAsync(f, "S-1")));
        Assert.Equal(["S-1"], (await GetAsync(second, secondPick.Id)).Lines[0].SerialsInHand);
    }

    [Fact]
    public async Task CancelledOrderDeliversSerialsToStorage()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await SerialsInBinAsync(f, "S-1", "S-2", "S-3");
        var (_, allocated, pick, picker) = await ClaimedPickAsync(f, quantity: 3, stock: 0);
        using var _p = picker;
        await OkAsync(await TakeSerialsAsync(picker, pick, "S-1", "S-2"));
        var cancel = await f.CancelRawAsync(allocated.Id, (await f.GetAsync(allocated.Id)).Version);
        Assert.True(cancel.IsSuccessStatusCode, await BodyAsync(cancel));

        var delivered = await OkAsync(await DeliverRawAsync(picker, pick, f.Bin));

        Assert.Equal(("Done", 0m), (delivered.Status, delivered.QuantityInHand));
        Assert.Equal((f.Bin, f.Bin, f.Bin), (await LocationOfAsync(f, "S-1"), await LocationOfAsync(f, "S-2"), await LocationOfAsync(f, "S-3")));
    }
}
