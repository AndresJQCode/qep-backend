using System.Net.Http.Json;
using Modules.Wms.Application;
using Npgsql;
using static Modules.Wms.IntegrationTests.Inbound.ReceivingFixture;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Inbound;

/// <summary>Spec T4b §5.2 (D-2): la placa que un hecho de recepción deja <b>lista</b> recibe un <c>Putaway</c> de placa (una línea sin variante,
/// cantidad 1) en la misma transacción; la que espera una novedad no, hasta que la última se resuelva.</summary>
public sealed class ReceiptConfirmHandlingUnitPutawayTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Setup(ReceivingFixture F, Guid Variant, InboundDocumentDto Document, ReceiptDto Receipt);

    private sealed record PlacaPutaway(Guid HandlingUnitId, string SourceType, Guid? SourceId, decimal Quantity, string Status);

    private static async Task<Setup> ArrangeAsync(string code, decimal expected = 10)
    {
        var f = await CreateAsync();
        return await DisposeOnFailureAsync(f.DisposeAsync, async () =>
        {
            var variant = await f.VariantAsync(code);
            var document = await f.OpenDocumentAsync(f.ConfirmedOrder(Line(variant, expected)).Id);
            return new Setup(f, variant, document, await f.StartReceiptAsync(document.Id));
        });
    }

    private static async Task<IReadOnlyList<PlacaPutaway>> PlacaPutawaysAsync(ReceivingFixture f)
    {
        await using var connection = new NpgsqlConnection(f.Database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            SELECT l.handling_unit_id, t.source_type, t.source_id, l.quantity_planned, l.stock_status
            FROM wms.tasks t JOIN wms.task_lines l ON l.task_id = t.id
            WHERE t.type = 'Putaway' AND l.variant_id IS NULL ORDER BY t.number
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<PlacaPutaway>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(new PlacaPutaway(
                reader.GetGuid(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetGuid(2), reader.GetDecimal(3), reader.GetString(4)));
        }

        return rows;
    }

    private static Task<string> LoosePutawayQuantitiesAsync(ReceivingFixture f) =>
        ScalarAsync<string>(
            f.Database,
            """
            SELECT coalesce(string_agg(trim_scale(l.quantity_planned)::text, ',' ORDER BY t.number), '')
            FROM wms.tasks t JOIN wms.task_lines l ON l.task_id = t.id WHERE t.type = 'Putaway' AND l.variant_id IS NOT NULL
            """);

    private static Task<Guid> IncidentOfAsync(ReceivingFixture f, Guid receiptId, string type) =>
        ScalarAsync<Guid>(f.Database, "SELECT id FROM wms.incidents WHERE receipt_id = @r AND type = @t", ("r", receiptId), ("t", type));

    private static async Task<HttpResponseMessage> ResolveRawAsync(
        ReceivingFixture f, Guid incidentId, string resolution, string? note = null, string? lotCode = null, HttpClient? client = null)
    {
        var incident = (await f.Manager.GetFromJsonAsync<IncidentDto>($"{f.Url}/incidents/{incidentId}", Ct))!;
        return await (client ?? f.Manager).PostAsJsonAsync(
            $"{f.Url}/incidents/{incidentId}/resolve", new { version = incident.Version, resolution, note, lotCode }, Ct);
    }

    /// <summary>10 esperados y 12 contados en el palet: 10 <c>Received</c> y 2 en cuarentena con su <c>OverReceipt</c> en el palet.</summary>
    private static async Task<(HandlingUnitDto Pallet, Guid Over)> MixedPalletAsync(Setup s)
    {
        var pallet = await s.F.OpenUnitAsync(s.Receipt.Id);
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 12, handlingUnitId: pallet.Id));
        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);
        return (pallet, await IncidentOfAsync(s.F, s.Receipt.Id, "OverReceipt"));
    }

    [Fact]
    public async Task ConfirmGeneratesOneTaskPerReadyPlaca()
    {
        var s = await ArrangeAsync("HUP-CONF-1");
        await using var _ = s.F;
        var pallet = await s.F.OpenUnitAsync(s.Receipt.Id);
        var box = await s.F.OpenUnitAsync(s.Receipt.Id, "Box");
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 4, handlingUnitId: pallet.Id));
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 3, handlingUnitId: box.Id));
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 3));

        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);

        var tasks = await PlacaPutawaysAsync(s.F);
        Assert.Equal(
            [(pallet.Id, "Receipt", (Guid?)s.Receipt.Id, 1m, "Received"), (box.Id, "Receipt", (Guid?)s.Receipt.Id, 1m, "Received")],
            tasks.Select(task => (task.HandlingUnitId, task.SourceType, task.SourceId, task.Quantity, task.Status)).OrderBy(row => row.HandlingUnitId == box.Id));
        // Lo suelto sigue con su Putaway por clave (T4).
        Assert.Equal("3", await LoosePutawayQuantitiesAsync(s.F));
    }

    [Fact]
    public async Task APlacaWithOverReceiptWaits()
    {
        var s = await ArrangeAsync("HUP-WAIT-1");
        await using var _ = s.F;

        var (pallet, _) = await MixedPalletAsync(s);

        Assert.Equal((10m, 2m), (await s.F.OnHandInUnitAsync(pallet.Id, "Received"), await s.F.OnHandInUnitAsync(pallet.Id, "Quarantine")));
        Assert.Empty(await PlacaPutawaysAsync(s.F));
    }

    [Fact]
    public async Task ResolvingTheLastIncidentGeneratesTheTask()
    {
        var s = await ArrangeAsync("HUP-RES-1");
        await using var _ = s.F;
        var (pallet, over) = await MixedPalletAsync(s);

        var response = await ResolveRawAsync(s.F, over, "AcceptIntoStock");

        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        var task = Assert.Single(await PlacaPutawaysAsync(s.F));
        Assert.Equal((pallet.Id, "Incident", (Guid?)over), (task.HandlingUnitId, task.SourceType, task.SourceId));
        Assert.Equal(12m, await s.F.OnHandInUnitAsync(pallet.Id, "Received"));
    }

    [Fact]
    public async Task ReturningTheSurplusOfAMixedPlacaGeneratesTheTask()
    {
        var s = await ArrangeAsync("HUP-RET-2");
        await using var _ = s.F;
        var (pallet, over) = await MixedPalletAsync(s);

        var response = await ResolveRawAsync(s.F, over, "ReturnToSupplier", note: "Se devuelve al transportador.");

        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        Assert.Equal(pallet.Id, Assert.Single(await PlacaPutawaysAsync(s.F)).HandlingUnitId);
        Assert.Equal((10m, 0m), (await s.F.OnHandInUnitAsync(pallet.Id, "Received"), await s.F.OnHandInUnitAsync(pallet.Id, "Quarantine")));
    }

    [Fact]
    public async Task ReturningEverythingClosesThePlacaWithoutTask()
    {
        var s = await ArrangeAsync("HUP-RET-1");
        await using var _ = s.F;
        var pallet = await s.F.OpenUnitAsync(s.Receipt.Id);
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 10));
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 3, handlingUnitId: pallet.Id));
        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);
        var over = await IncidentOfAsync(s.F, s.Receipt.Id, "OverReceipt");

        var response = await ResolveRawAsync(s.F, over, "ReturnToSupplier", note: "Se devuelve al transportador.");

        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        Assert.Equal("Closed", await s.F.UnitStatusAsync(pallet.Id));
        Assert.Empty(await PlacaPutawaysAsync(s.F));
    }

    [Fact]
    public async Task CompleteLotInAPlacaGeneratesItsTask()
    {
        var s = await ArrangeAsync("HUP-LOT-1");
        await using var _ = s.F;
        await s.F.SetTrackingAsync(s.Variant, "Lot");
        var pallet = await s.F.OpenUnitAsync(s.Receipt.Id);
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 2, lot: "L-1", handlingUnitId: pallet.Id));
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 3, lotUnknown: true, handlingUnitId: pallet.Id));
        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);
        // La LotMissing del palet lo hace esperar.
        Assert.Empty(await PlacaPutawaysAsync(s.F));
        var missing = await IncidentOfAsync(s.F, s.Receipt.Id, "LotMissing");
        var (other, _) = await s.F.SecondMemberAsync();
        using var __ = other;

        var response = await ResolveRawAsync(s.F, missing, "CompleteLot", lotCode: "L-9", client: other);

        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        var task = Assert.Single(await PlacaPutawaysAsync(s.F));
        Assert.Equal((pallet.Id, "Incident", (Guid?)missing), (task.HandlingUnitId, task.SourceType, task.SourceId));
        Assert.Equal(5m, await s.F.OnHandInUnitAsync(pallet.Id, "Received"));
    }

    /// <summary>§5.2: rechazar la última novedad de recepción abierta de una placa la reevalúa como resolverla; sin eso quedaba lista y sin tarea.</summary>
    [Fact]
    public async Task RejectingTheLastIncidentGeneratesTheTask()
    {
        var s = await ArrangeAsync("HUP-REJ-1");
        await using var _ = s.F;
        await s.F.SetTrackingAsync(s.Variant, "Lot");
        var pallet = await s.F.OpenUnitAsync(s.Receipt.Id);
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 2, lot: "L-1", handlingUnitId: pallet.Id));
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 3, lotUnknown: true, handlingUnitId: pallet.Id));
        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);
        Assert.Empty(await PlacaPutawaysAsync(s.F));
        var missing = await IncidentOfAsync(s.F, s.Receipt.Id, "LotMissing");
        var incident = (await s.F.Manager.GetFromJsonAsync<IncidentDto>($"{s.F.Url}/incidents/{missing}", Ct))!;

        var response = await s.F.Manager.PostAsJsonAsync(
            $"{s.F.Url}/incidents/{missing}/reject", new { version = incident.Version, note = "No era de esta orden." }, Ct);

        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        var task = Assert.Single(await PlacaPutawaysAsync(s.F));
        Assert.Equal((pallet.Id, "Incident", (Guid?)missing), (task.HandlingUnitId, task.SourceType, task.SourceId));
        Assert.Equal(2m, await s.F.OnHandInUnitAsync(pallet.Id, "Received"));
    }

    [Fact]
    public async Task RepeatingTheConfirmKeyDoesNotGenerateAgain()
    {
        var s = await ArrangeAsync("HUP-SK-1");
        await using var _ = s.F;
        var pallet = await s.F.OpenUnitAsync(s.Receipt.Id);
        await s.F.CountAsync(s.Receipt.Id, CountBody(s.Variant, 5, handlingUnitId: pallet.Id));

        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);
        await s.F.ConfirmAsync(s.Receipt.Id, s.Receipt.Version);

        Assert.Equal(pallet.Id, Assert.Single(await PlacaPutawaysAsync(s.F)).HandlingUnitId);
    }
}
