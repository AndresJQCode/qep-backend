using System.Net;
using System.Net.Http.Json;
using Modules.Wms.Application;
using Modules.Wms.IntegrationTests.Inbound;
using static Modules.Wms.IntegrationTests.Tasks.PutawayTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Tasks;

/// <summary>T3a más T4 de punta a punta (spec T4 §9, corte 4): se enciende la recepción por la ruta, se cuenta y se confirma una
/// recepción, el servidor genera la tarea, el operario la reclama, escanea el bin sugerido y lo recibido pasa del muelle
/// (<c>Received</c>) al bin (<c>Available</c>). La clase completa corre una vez, al final del bloque.</summary>
public sealed class EndToEndPutawayTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<HttpResponseMessage> PutReceivingAsync(ReceivingFixture f, bool enabled, long version) =>
        f.Manager.PutAsJsonAsync($"{WmsUrl()}/settings/receiving", new { receivingEnabled = enabled, version }, Ct);

    private static Task<decimal> OnHandAsync(ReceivingFixture f, Guid location, Guid variant, string status) =>
        ScalarAsync<decimal>(
            f.Database,
            "SELECT coalesce(sum(on_hand), 0) FROM wms.stock_balances WHERE location_id = @l AND variant_id = @v AND status = @s",
            ("l", location),
            ("v", variant),
            ("s", status));

    // Enciende la recepción por la ruta, recibe 10 contra una orden y confirma: queda en el muelle como Received.
    private static async Task<(Guid Variant, Guid Bin, InboundDocumentDto Document, ReceiptDto Receipt)> ReceiveAsync(ReceivingFixture f)
    {
        var turnedOn = await PutReceivingAsync(f, true, 0);
        Assert.Equal(HttpStatusCode.OK, turnedOn.StatusCode);
        var bin = (await CreateBinAsync(f.Manager, f.WarehouseId, "A", "A-01-02")).Id;
        var variant = await f.VariantAsync("V-1");
        var document = await f.OpenDocumentAsync(f.ConfirmedOrder(ReceivingFixture.Line(variant, 10)).Id);
        var receipt = await f.StartReceiptAsync(document.Id);
        await f.CountAsync(receipt.Id, ReceivingFixture.CountBody(variant, 10));
        await f.ConfirmAsync(receipt.Id, receipt.Version);
        return (variant, bin, document, receipt);
    }

    [Fact]
    public async Task ReceiveConfirmPutawayAndTheStockIsAvailable()
    {
        await using var f = await ReceivingFixture.CreateAsync(receivingEnabled: false);
        var (variant, bin, _, receipt) = await ReceiveAsync(f);
        var dock = await f.DockAsync();
        Assert.Equal(10m, await OnHandAsync(f, dock, variant, "Received"));
        Assert.Equal(0m, await OnHandAsync(f, bin, variant, "Available"));

        var tasks = await f.Manager.GetAsync($"{TasksUrl()}?warehouseId={f.WarehouseId}&type=Putaway", Ct);
        var listed = await ReadAsync<TaskPageDto>(tasks);
        var generated = Assert.Single(listed.Items);
        Assert.Equal(("Putaway", "Ready"), (generated.Type, generated.Status));
        var detail = await GetAsync(f.Manager, generated.Id);
        Assert.Equal(("Receipt", receipt.Id), (detail.SourceType, detail.SourceId));

        // Siguiente tarea: el servidor sugiere el bin al reclamar y no pide motivo para escanearlo.
        var task = await NextAsync(f.Manager, f.WarehouseId);
        Assert.Equal(generated.Id, task.Id);
        Assert.Equal(bin, task.Lines[0].SuggestedLocations.Single().LocationId);
        var confirm = await ConfirmRawAsync(f.Manager, task, ConfirmBody(task, 10));

        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        Assert.Equal("Done", (await ReadAsync<TaskDto>(confirm)).Status);
        Assert.Equal(0m, await OnHandAsync(f, dock, variant, "Received"));
        Assert.Equal(10m, await OnHandAsync(f, bin, variant, "Available"));
        Assert.Equal(0m, await OnHandAsync(f, bin, variant, "Received"));
    }

    [Fact]
    public async Task TurningReceivingOffDoesNotBlockThePutawayAlreadyGenerated()
    {
        await using var f = await ReceivingFixture.CreateAsync(receivingEnabled: false);
        var (variant, bin, document, _) = await ReceiveAsync(f);
        var current = await f.GetDocumentAsync(document.Id);
        var close = await f.Manager.PostAsJsonAsync(
            $"{f.Url}/inbound-documents/{document.Id}/close", new { version = current.Version, acceptShortfall = false }, Ct);
        Assert.True(close.IsSuccessStatusCode, await BodyAsync(close));
        var turnedOff = await PutReceivingAsync(f, false, 1);
        Assert.Equal(HttpStatusCode.OK, turnedOff.StatusCode);

        // Con la recepción apagada la tarea se sigue reclamando, confirmando y cerrando: la compuerta es de las escrituras de recepción.
        var task = await NextAsync(f.Manager, f.WarehouseId);
        var confirm = await ConfirmRawAsync(f.Manager, task, ConfirmBody(task, 10));

        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        Assert.Equal(10m, await OnHandAsync(f, bin, variant, "Available"));
        // Y las escrituras de recepción sí quedan cerradas.
        var order = f.ConfirmedOrder(ReceivingFixture.Line(variant, 3));
        Assert.Equal("wms.inbound.receiving_disabled", await CodeOfAsync(await f.OpenRawAsync(order.Id)));
    }
}
