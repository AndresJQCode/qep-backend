using System.Net;
using System.Net.Http.Json;
using Modules.Wms.Application;
using Modules.Wms.IntegrationTests.Inbound;
using static Modules.Wms.IntegrationTests.Tasks.PutawayTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Tasks;

/// <summary>T3b más T4b de punta a punta (spec T4b §11, R3): se recibe en un palet, se confirma la recepción, el servidor genera el <c>Putaway</c>
/// de placa, el operario lo reclama, escanea el bin sugerido y todo el contenido queda suelto y <c>Available</c> en el bin, con la placa cerrada.</summary>
public sealed class EndToEndHandlingUnitPutawayTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<decimal> OnHandAsync(ReceivingFixture f, Guid location, Guid variant, string status) =>
        ScalarAsync<decimal>(
            f.Database,
            "SELECT coalesce(sum(on_hand), 0) FROM wms.stock_balances WHERE location_id = @l AND variant_id = @v AND status = @s",
            ("l", location),
            ("v", variant),
            ("s", status));

    [Fact]
    public async Task ReceiveInAPalletConfirmPutawayAndTheStockIsAvailable()
    {
        await using var f = await ReceivingFixture.CreateAsync(receivingEnabled: false);
        var turnedOn = await f.Manager.PutAsJsonAsync($"{WmsUrl()}/settings/receiving", new { receivingEnabled = true, version = 0 }, Ct);
        Assert.Equal(HttpStatusCode.OK, turnedOn.StatusCode);
        var bin = (await CreateBinAsync(f.Manager, f.WarehouseId, "A", "A-01-02")).Id;
        var v1 = await f.VariantAsync("V-1");
        var v2 = await f.VariantAsync("V-2");
        var document = await f.OpenDocumentAsync(f.ConfirmedOrder(ReceivingFixture.Line(v1, 6), ReceivingFixture.Line(v2, 4)).Id);
        var receipt = await f.StartReceiptAsync(document.Id);
        var pallet = await f.OpenUnitAsync(receipt.Id);
        await f.CountAsync(receipt.Id, ReceivingFixture.CountBody(v1, 6, handlingUnitId: pallet.Id));
        await f.CountAsync(receipt.Id, ReceivingFixture.CountBody(v2, 4, handlingUnitId: pallet.Id));
        await f.ConfirmAsync(receipt.Id, receipt.Version);
        var dock = await f.DockAsync();

        var task = await NextAsync(f.Manager, f.WarehouseId);

        var line = Assert.Single(task.Lines);
        Assert.Equal(((Guid?)null, (Guid?)pallet.Id, "Receipt", (Guid?)receipt.Id), (line.VariantId, line.HandlingUnitId, task.SourceType, task.SourceId));
        Assert.Equal(bin, line.ToLocationId);
        var confirm = await ConfirmRawAsync(f.Manager, task, ConfirmBody(task, 1));

        Assert.True(confirm.IsSuccessStatusCode, await BodyAsync(confirm));
        Assert.Equal("Done", (await ReadAsync<TaskDto>(confirm)).Status);
        Assert.Equal((6m, 4m), (await OnHandAsync(f, bin, v1, "Available"), await OnHandAsync(f, bin, v2, "Available")));
        Assert.Equal((0m, 0m), (await OnHandAsync(f, dock, v1, "Received"), await OnHandAsync(f, dock, v2, "Received")));
        Assert.Equal(0L, await ScalarAsync<long>(
            f.Database, "SELECT count(*) FROM wms.stock_balances WHERE handling_unit_id = @u AND on_hand <> 0", ("u", pallet.Id)));
        Assert.Equal("Closed", await f.UnitStatusAsync(pallet.Id));
    }
}
