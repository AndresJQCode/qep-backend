using System.Net.Http.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.Inbound.ReceivingFixture;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Inbound;

/// <summary>Spec T4b §6.3 (BFF): la placa dice si ya tiene su <c>Putaway</c> de placa abierto (<c>putawayTaskId</c>, <c>putawayTaskNumber</c>) o
/// cuántas novedades espera (<c>openIncidentCount</c>), para que la app que escanea la etiqueta sepa qué hacer sin listar tareas.</summary>
public sealed class HandlingUnitDtoTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ShowsTheOpenPutawayAndOpenIncidents()
    {
        await using var f = await CreateAsync();
        var variant = await f.VariantAsync("HUD-1");
        var document = await f.OpenDocumentAsync(f.ConfirmedOrder(Line(variant, 10)).Id);
        var receipt = await f.StartReceiptAsync(document.Id);
        var pallet = await f.OpenUnitAsync(receipt.Id);
        await f.CountAsync(receipt.Id, CountBody(variant, 12, handlingUnitId: pallet.Id));
        await f.ConfirmAsync(receipt.Id, receipt.Version);

        var waiting = (await f.Manager.GetFromJsonAsync<HandlingUnitDto>($"{f.Url}/handling-units/{pallet.Id}", Ct))!;

        Assert.Equal(((Guid?)null, (string?)null, 1), (waiting.PutawayTaskId, waiting.PutawayTaskNumber, waiting.OpenIncidentCount));

        var over = await ScalarAsync<Guid>(
            f.Database, "SELECT id FROM wms.incidents WHERE receipt_id = @r AND type = 'OverReceipt'", ("r", receipt.Id));
        var incident = (await f.Manager.GetFromJsonAsync<IncidentDto>($"{f.Url}/incidents/{over}", Ct))!;
        var resolved = await f.Manager.PostAsJsonAsync(
            $"{f.Url}/incidents/{over}/resolve", new { version = incident.Version, resolution = "AcceptIntoStock" }, Ct);
        Assert.True(resolved.IsSuccessStatusCode, await BodyAsync(resolved));
        var (taskId, number) = (
            await ScalarAsync<Guid>(f.Database, "SELECT task_id FROM wms.task_lines WHERE handling_unit_id = @u AND variant_id IS NULL", ("u", pallet.Id)),
            await ScalarAsync<string>(
                f.Database,
                "SELECT t.number FROM wms.tasks t JOIN wms.task_lines l ON l.task_id = t.id WHERE l.handling_unit_id = @u AND l.variant_id IS NULL",
                ("u", pallet.Id)));

        var ready = (await f.Manager.GetFromJsonAsync<HandlingUnitDto>($"{f.Url}/handling-units/{pallet.Id}", Ct))!;

        Assert.Equal(((Guid?)taskId, (string?)number, 0), (ready.PutawayTaskId, ready.PutawayTaskNumber, ready.OpenIncidentCount));
    }
}
