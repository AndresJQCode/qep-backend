using System.Net;
using static Modules.Wms.IntegrationTests.Outbound.OutboundPackingApiTests;
using static Modules.Wms.IntegrationTests.Outbound.OutboundPickingApiTests;
using static Modules.Wms.IntegrationTests.Outbound.OutboundStagingApiTests;
using static Modules.Wms.IntegrationTests.Outbound.OutboundWrongItemApiTests;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Outbound;

/// <summary>Spec T7 §5.11 (D-22) contra el esquema migrado y el ledger real: cancelar con mercancía en empaque o en el carril genera un <c>Putaway</c> de
/// devolución por saldo, desde la estación o el carril y con la placa de origen; confirmarlo rompe la placa (la que queda vacía se cierra).</summary>
public sealed class OutboundReturnsApiTests
{
    /// <summary>Los <c>Putaway</c> de devolución del pedido: origen, placa, estado y cantidad de su línea, en orden de cantidad.</summary>
    private static Task<string> ReturnsAsync(OutboundFixture f, Guid outboundId) =>
        ScalarAsync<string>(
            f.Database,
            """
            SELECT coalesce(string_agg(
                       l.from_location_id::text || '|' || coalesce(l.handling_unit_id::text, '-') || '|' || l.stock_status || '|'
                       || trim_scale(l.quantity_planned)::text || '|' || t.status,
                       ',' ORDER BY l.quantity_planned, l.handling_unit_id), '')
            FROM wms.tasks t JOIN wms.task_lines l ON l.task_id = t.id
            WHERE t.type = 'Putaway' AND t.source_type = 'OutboundOrder' AND t.source_id = @s
            """,
            ("s", outboundId));

    private static Task<string> UnitStatusAsync(OutboundFixture f, Guid unit) =>
        ScalarAsync<string>(f.Database, "SELECT status FROM wms.handling_units WHERE id = @u", ("u", unit));

    internal static async Task ConfirmReturnAsync(OutboundFixture f, Guid box)
    {
        var (_, storer) = await SeedPickerAsync(f, SecondOperatorSubject);
        using var _s = storer;
        var putaway = await NextAsync(storer, f.WarehouseId);
        Assert.Equal("Putaway", putaway.Type);
        var line = putaway.Lines[0];
        Assert.Equal(box, line.HandlingUnitId);
        var response = await PostKeyedAsync(
            storer,
            $"{TasksUrl()}/{putaway.Id}/lines/{line.Id}/confirm",
            new
            {
                leaseToken = putaway.LeaseToken,
                fromLocationId = line.FromLocationId,
                toLocationId = line.ToLocationId,
                quantity = line.QuantityPlanned,
                occurredAt = DateTimeOffset.UtcNow,
                deviceId = Device,
            });
        await OkAsync(response);
    }

    [Fact]
    public async Task CancellingAPackedOrderCreatesPutawaysFromTheStationAndBreaksTheBoxes()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, allocated, packer, boxes) = await FinishedAsync(f, 2, 3);
        using var _p = packer;
        var current = await f.GetAsync(allocated.Id);
        Assert.Equal("Packed", current.Status);

        var cancelled = await f.CancelRawAsync(allocated.Id, current.Version);

        Assert.True(cancelled.IsSuccessStatusCode, await BodyAsync(cancelled));
        // Un Putaway por saldo, desde la estación y con su placa; la mercancía ya no está apartada.
        Assert.Equal(
            $"{f.Packing}|{boxes[0]}|Available|2|Ready,{f.Packing}|{boxes[1]}|Available|3|Ready",
            await ReturnsAsync(f, allocated.Id));
        Assert.Equal(0m, await f.TotalReservedAsync());
        // El alistamiento abierto se canceló por el sistema.
        Assert.Equal(
            "Cancelled",
            await ScalarAsync<string>(f.Database, "SELECT status FROM wms.tasks WHERE type = 'Stage' AND source_id = @s", ("s", allocated.Id)));

        // Confirmar la devolución rompe la placa: lo de adentro queda suelto en el bin y la placa vacía se cierra.
        await ConfirmReturnAsync(f, boxes[0]);
        Assert.Equal((0m, "Closed"), (await InUnitAsync(f, boxes[0]), await UnitStatusAsync(f, boxes[0])));
        Assert.Equal(2m, await ScalarAsync<decimal>(
            f.Database,
            "SELECT coalesce(sum(on_hand), 0) FROM wms.stock_balances WHERE handling_unit_id IS NULL AND location_id <> @p AND status = 'Available' AND on_hand > 0 AND location_id IN (SELECT id FROM wms.locations WHERE allows_storage)",
            ("p", f.Packing)));
        Assert.Equal("Active", await UnitStatusAsync(f, boxes[1]));
    }

    [Fact]
    public async Task CancellingAStagedOrderCreatesPutawaysFromTheLane()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var lane = await LaneAsync(f);
        var (_, allocated, packer, boxes) = await FinishedAsync(f, 5);
        using var _p = packer;
        var stage = await NextAsync(packer, f.WarehouseId);
        await OkAsync(await StageRawAsync(packer, stage, boxes[0], f.Packing, lane));
        var current = await f.GetAsync(allocated.Id);
        Assert.Equal("Staged", current.Status);

        var cancelled = await f.CancelRawAsync(allocated.Id, current.Version);

        Assert.True(cancelled.IsSuccessStatusCode, await BodyAsync(cancelled));
        Assert.Equal($"{lane}|{boxes[0]}|Available|5|Ready", await ReturnsAsync(f, allocated.Id));
        Assert.Equal(0m, await f.TotalReservedAsync());
        await ConfirmReturnAsync(f, boxes[0]);
        Assert.Equal("Closed", await UnitStatusAsync(f, boxes[0]));
    }

    // Lo que dejó abierto T7b: cancelar el Pack entero con algo empacado. Lo empacado no se queda en una placa sin dueño (sin Pack que la termine):
    // se suelta del pedido y vuelve por un Putaway de devolución que rompe la placa (D-22); lo suelto sigue asignado en la estación.
    [Fact]
    public async Task CancellingAPackWithPackedGoodsReturnsThemByPutaway()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, allocated, pack, packer) = await ClaimedPackAsync(f, 5);
        using var _p = packer;
        var (opened, box) = await OpenBoxAsync(packer, pack, f.Packing);
        var packed = await OkAsync(await PackRawAsync(packer, opened, 0, box, 3));
        var version = (await GetAsync(f.Manager, packed.Id)).Version;

        var response = await ActionRawAsync(f.Manager, pack.Id, "cancel", new { reason = "Se empaca de nuevo", version });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal($"{f.Packing}|{box}|Available|3|Ready", await ReturnsAsync(f, allocated.Id));
        // La placa queda sellada (Active): la devolución la vacía y se cierra sola. Lo que tenía ya no es del pedido.
        Assert.Equal(("Active", 3m, 0m), (await UnitStatusAsync(f, box), await InUnitAsync(f, box), await InUnitAsync(f, box, "reserved")));
        Assert.Equal((2m, 2m), (await LooseAtAsync(f, f.Packing), await LooseAtAsync(f, f.Packing, "reserved")));
        var outbound = await f.GetAsync(allocated.Id);
        Assert.Equal(("Short", 2m, 2m), (outbound.Status, outbound.Lines[0].QuantityPicked, outbound.Lines[0].QuantityAllocated));
        // Sin re-asignar (como la cancelación de un Pick, D-16) y sin otro Pack mientras el pedido no vuelva a Picked.
        Assert.Equal("Done", Assert.Single(await PacksAsync(f, allocated.Id)).Status);
        Assert.Equal(2m, await f.TotalReservedAsync());
    }

    [Fact]
    public async Task WrongItemAndOrderCancellationNeverDeadlock()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var variantB = await CreateVariantAsync(f.Factory, "V2", null, [12]);
        await f.StockAsync(f.Bin, 5, variantB);
        var (_, allocated, pack, packer) = await ClaimedPackAsync(f, 5);
        using var _p = packer;
        var version = (await f.GetAsync(allocated.Id)).Version;

        var wrong = WrongItemRawAsync(packer, pack, 0, variantB, 2);
        var cancel = f.CancelRawAsync(allocated.Id, version);
        var responses = await Task.WhenAll(wrong, cancel);

        // Los dos toman primero el candado del documento: uno espera al otro y ninguno termina en 500.
        Assert.All(responses, response => Assert.True((int)response.StatusCode < 500, response.StatusCode.ToString()));
        Assert.True(responses[1].IsSuccessStatusCode, await BodyAsync(responses[1]));
        Assert.Equal("Cancelled", (await f.GetAsync(allocated.Id)).Status);
        Assert.Equal(0m, await f.TotalReservedAsync());
        // Gane quien gane, nada del pedido queda apartado ni en una Exchange que traiga una asignación cerrada.
        Assert.Equal(
            0L,
            await ScalarAsync<long>(
                f.Database,
                """
                SELECT count(*) FROM wms.task_lines l JOIN wms.tasks t ON t.id = l.task_id
                WHERE t.type = 'Exchange' AND l.line_status = 'Open' AND l.reservation_id IS NOT NULL
                """));
    }
}
