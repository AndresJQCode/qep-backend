using Modules.Wms.Domain.Inventory;
using static Modules.Wms.IntegrationTests.Outbound.OutboundPickingApiTests;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Outbound;

/// <summary>Spec T6 §5.9: lo que pasa con un <c>Pick</c> de un pedido de salida cuando el supervisor lo cancela (o una línea) y cuando el pedido se
/// cancela con mercancía en la mano. Contra el esquema migrado y el ledger real.</summary>
public sealed class OutboundPickCancellationApiTests
{
    // --- T6c 3.4: el supervisor cancela (D-16: suelta, no re-asigna) ---

    [Fact]
    public async Task CancellingAPickLineReleasesItsAllocationWithoutReallocating()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var first = await CreateBinAsync(f.Manager, f.WarehouseId, "A", "A-01-01");
        var second = await CreateVariantAsync(f.Factory, "V-CANCEL-2", null, [12]);
        await f.StockAsync(f.Bin, 3);
        await f.StockAsync(first.Id, 2, second);
        var order = await f.ReservedOrderAsync([f.Line(3), f.Line(2, second)]);
        var released = await f.ReleaseAsync(order.Id);
        await f.AllocateAsync(released.Id, released.Version);
        // Hay de dónde volver a apartar: si cancelar re-asignara, lo tomaría.
        var other = await CreateBinAsync(f.Manager, f.WarehouseId, "A", "A-01-03");
        await f.StockAsync(other.Id, 3);
        var pick = Assert.Single(await PicksAsync(f, released.Id));
        var task = await GetAsync(f.Manager, pick.Id);
        var line = task.Lines.Single(candidate => candidate.VariantId == f.Variant);

        var cancelled = await ActionAsync(f.Manager, pick.Id, $"lines/{line.Id}/cancel", new { reason = "no lo recojas", version = task.Version });

        Assert.Equal("Ready", cancelled.Status);
        Assert.Equal((0m, 0m), (await f.ReservedAtAsync(f.Bin), await f.ReservedAtAsync(other.Id)));
        Assert.Equal(2m, await f.ReservedAtAsync(first.Id, second));
        var dto = await f.GetAsync(released.Id);
        Assert.Equal(("Short", 3m), (dto.Status, dto.QuantityShort));
        Assert.Equal(1, await CountAuditEntriesAsync(f.Factory, "wms.outbound.allocated", released.Id.ToString()));
        Assert.Contains("Open:3", await f.ReservationsAsync(order.Id, located: false), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CancellingAPickReleasesWhatWasNotTaken()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (order, allocated, pick, picker) = await ClaimedPickAsync(f, quantity: 5, stock: 5);
        using var _p = picker;
        await OkAsync(await TakeRawAsync(picker, pick, 0, 2));
        await OkAsync(await DeliverRawAsync(picker, pick, f.Packing));
        var version = (await GetAsync(f.Manager, pick.Id)).Version;

        var cancelled = await ActionAsync(f.Manager, pick.Id, "cancel", new { reason = "el cliente recoge el resto", version });

        // DA-35: algo se hizo, así que cierra Done con la línea Short; lo que no se tomó (3) se soltó del bin.
        Assert.Equal(("Done", "Short"), (cancelled.Status, cancelled.Lines[0].LineStatus));
        Assert.Equal((0m, 2m), (await f.ReservedAtAsync(f.Bin), await f.ReservedAtAsync(f.Packing)));
        Assert.Equal(5m, await OnHandAsync(f.Database, f.Bin, f.Variant, StockStatus.Available) + 2m);
        var dto = await f.GetAsync(allocated.Id);
        Assert.Equal(("Short", 2m, 3m), (dto.Status, dto.QuantityAllocated, dto.QuantityShort));
        Assert.Contains("Open:3", await f.ReservationsAsync(order.Id, located: false), StringComparison.Ordinal);
        // Cerrar no crea otro Pick: no quedó nada descubierto.
        Assert.Single(await PicksAsync(f, allocated.Id));
    }
}
